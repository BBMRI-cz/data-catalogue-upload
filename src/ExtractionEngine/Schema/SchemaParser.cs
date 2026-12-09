using System.Text.Json;
using ErrorOr;

namespace ExtractionEngine.Schema;

/// <summary>
/// Reads a target schema file with <c>System.Text.Json</c>. No Frictionless package: we read a handful
/// of properties, and the file is ours. Anything else - a property or a type the engine does not read -
/// is a load error rather than something silently ignored, so a schema never promises what the engine
/// does not do. Every problem is reported with the path to where it sits, all of them at once.
/// </summary>
internal sealed class SchemaParser
{
    /// <summary>The profile every table declares as its <c>$schema</c>: Frictionless Table Schema v2.</summary>
    public const string TableSchemaV2 = "https://datapackage.org/profiles/2.0/tableschema.json";

    /// <summary>The Table Schema type names the engine decodes, and the type each one reads as.</summary>
    private static readonly Dictionary<string, FieldType> TypeNames = new(StringComparer.Ordinal)
    {
        ["string"] = FieldType.String,
        ["integer"] = FieldType.Integer,
        ["number"] = FieldType.Number,
        ["boolean"] = FieldType.Boolean,
        ["date"] = FieldType.Date,
        ["datetime"] = FieldType.DateTime,
        ["list"] = FieldType.List,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false };

    private readonly List<Error> _errors = [];

    private SchemaParser()
    {
    }

    public static ErrorOr<TargetSchema> Parse(string json)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException exception)
        {
            return Error.Validation(SchemaErrorCodes.InvalidJson, $"the schema is not valid JSON: {exception.Message}");
        }

        using (document)
        {
            var parser = new SchemaParser();
            var schema = parser.ReadSchema(document.RootElement);
            return parser._errors.Count > 0 || schema is null ? parser._errors : schema;
        }
    }

    private TargetSchema? ReadSchema(JsonElement root)
    {
        const string path = "the schema";
        if (root.ValueKind != JsonValueKind.Object)
        {
            Invalid(path, "is not a JSON object");
            return null;
        }

        OnlyKnown(root, path, "name", "version", "tables");
        var name = RequiredString(root, "name", path);

        int? version = null;
        if (root.TryGetProperty("version", out var number)
            && number.ValueKind == JsonValueKind.Number
            && number.TryGetInt32(out var whole)
            && whole > 0)
        {
            version = whole;
        }
        else
        {
            Invalid(path, "needs a 'version' that is a positive whole number");
        }

        var tables = ReadTables(root, path);
        return name is null || version is null ? null : new TargetSchema(name, version.Value, tables);
    }

    private List<SchemaTable> ReadTables(JsonElement root, string path)
    {
        if (!root.TryGetProperty("tables", out var tables) || tables.ValueKind != JsonValueKind.Object)
        {
            Invalid(path, "needs a 'tables' object, keyed by table name");
            return [];
        }

        // Keys are checked against the fields each table declares, valid or not, so one bad field
        // is reported once rather than again by every key that names it.
        var declared = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var table in tables.EnumerateObject())
        {
            declared[table.Name] = DeclaredFieldNames(table.Value);
        }

        if (declared.Count == 0)
        {
            Invalid(path, "has no tables");
        }

        var schemaTables = new List<SchemaTable>();
        foreach (var table in tables.EnumerateObject())
        {
            var schemaTable = ReadTable(table.Name, table.Value, $"tables.{table.Name}", declared);
            if (schemaTable is not null)
            {
                schemaTables.Add(schemaTable);
            }
        }

        return schemaTables;
    }

    private SchemaTable? ReadTable(
        string name,
        JsonElement table,
        string path,
        IReadOnlyDictionary<string, HashSet<string>> declared)
    {
        if (table.ValueKind != JsonValueKind.Object)
        {
            Invalid(path, "is not a JSON object");
            return null;
        }

        OnlyKnown(table, path, "$schema", "fields", "primaryKey", "foreignKeys");

        // The standard reads a table without $schema as v1, which has neither list nor categories.
        if (!table.TryGetProperty("$schema", out var profile))
        {
            Fail(SchemaErrorCodes.TableSchemaVersion, path, $"has no $schema, which the standard reads as Table Schema v1; declare \"{TableSchemaV2}\"");
        }
        else if (profile.ValueKind != JsonValueKind.String || profile.GetString() != TableSchemaV2)
        {
            Fail(SchemaErrorCodes.TableSchemaVersion, path, $"declares $schema {profile.GetRawText()}; only \"{TableSchemaV2}\" is supported");
        }

        var fields = ReadFields(table, path);
        var primaryKey = table.TryGetProperty("primaryKey", out var key)
            ? ReadKeyNames(key, $"{path}.primaryKey", declared[name], name)
            : [];
        var foreignKeys = table.TryGetProperty("foreignKeys", out var keys)
            ? ReadForeignKeys(keys, name, path, declared)
            : [];

        return new SchemaTable(name, fields, primaryKey, foreignKeys);
    }

    private List<SchemaField> ReadFields(JsonElement table, string path)
    {
        if (!table.TryGetProperty("fields", out var fields)
            || fields.ValueKind != JsonValueKind.Array
            || fields.GetArrayLength() == 0)
        {
            Invalid(path, "needs a non-empty 'fields' list");
            return [];
        }

        var schemaFields = new List<SchemaField>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        foreach (var field in fields.EnumerateArray())
        {
            var schemaField = ReadField(field, $"{path}.fields[{index++}]", seen);
            if (schemaField is not null)
            {
                schemaFields.Add(schemaField);
            }
        }

        return schemaFields;
    }

    private SchemaField? ReadField(JsonElement field, string path, HashSet<string> seen)
    {
        if (field.ValueKind != JsonValueKind.Object)
        {
            Invalid(path, "is not a JSON object");
            return null;
        }

        OnlyKnown(field, path, "name", "type", "itemType", "description", "constraints", "categories");

        var name = RequiredString(field, "name", path);
        if (name is not null && !seen.Add(name))
        {
            Invalid(path, $"repeats the name '{name}'");
        }

        var type = ReadType(field, path);
        FieldType? itemType = null;
        if (type is FieldType.List)
        {
            itemType = ReadItemType(field, path);
        }
        else if (field.TryGetProperty("itemType", out _))
        {
            Fail(SchemaErrorCodes.UnsupportedProperty, path, "has property 'itemType', which only a list takes");
        }

        string? description = null;
        if (field.TryGetProperty("description", out var text))
        {
            if (text.ValueKind == JsonValueKind.String)
            {
                description = text.GetString();
            }
            else
            {
                Invalid(path, "has a 'description' that is not a string");
            }
        }

        var required = ReadRequired(field, path);
        var categories = field.TryGetProperty("categories", out var values) ? ReadCategories(values, type, path) : [];

        if (name is null || type is null || (type is FieldType.List && itemType is null))
        {
            return null;
        }

        return new SchemaField(name, type.Value, itemType, description, required, categories);
    }

    private FieldType? ReadType(JsonElement field, string path)
    {
        if (!field.TryGetProperty("type", out var type))
        {
            Fail(SchemaErrorCodes.UnsupportedType, path, "has no type, which the standard reads as 'any'; it is not supported");
            return null;
        }

        var name = Spelling(type);
        if (TypeNames.TryGetValue(name, out var fieldType))
        {
            return fieldType;
        }

        Fail(
            SchemaErrorCodes.UnsupportedType,
            path,
            $"has type '{name}', which is not supported; use one of {string.Join(", ", TypeNames.Keys)}");
        return null;
    }

    private FieldType? ReadItemType(JsonElement field, string path)
    {
        // The standard reads a list without an itemType as a list of strings.
        if (!field.TryGetProperty("itemType", out var itemType))
        {
            return FieldType.String;
        }

        var name = Spelling(itemType);
        if (name == "string")
        {
            return FieldType.String;
        }

        Fail(SchemaErrorCodes.UnsupportedType, path, $"is a list of '{name}'; only a list of 'string' is supported");
        return null;
    }

    private bool ReadRequired(JsonElement field, string path)
    {
        if (!field.TryGetProperty("constraints", out var constraints))
        {
            return false;
        }

        if (constraints.ValueKind != JsonValueKind.Object)
        {
            Invalid(path, "has 'constraints' that are not a JSON object");
            return false;
        }

        OnlyKnown(constraints, $"{path}.constraints", "required");
        if (!constraints.TryGetProperty("required", out var required))
        {
            return false;
        }

        if (required.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
        {
            Invalid($"{path}.constraints", "has a 'required' that is neither true nor false");
            return false;
        }

        return required.GetBoolean();
    }

    // Only a string takes categories, and only as plain values: decoding accepts a listed value
    // regardless of case, which neither an integer nor a {value, label} pair would fit.
    private List<string> ReadCategories(JsonElement values, FieldType? type, string path)
    {
        if (type is not FieldType.String)
        {
            Fail(SchemaErrorCodes.UnsupportedProperty, path, "has property 'categories', which only a string takes");
            return [];
        }

        var categories = StringList(values);
        if (categories is null)
        {
            Fail(SchemaErrorCodes.UnsupportedProperty, path, "has 'categories' that are not a non-empty list of strings; no other form is supported");
            return [];
        }

        return categories;
    }

    private List<SchemaForeignKey> ReadForeignKeys(
        JsonElement keys,
        string table,
        string path,
        IReadOnlyDictionary<string, HashSet<string>> declared)
    {
        if (keys.ValueKind != JsonValueKind.Array)
        {
            Fail(SchemaErrorCodes.InvalidKey, path, "has 'foreignKeys' that are not a list");
            return [];
        }

        var foreignKeys = new List<SchemaForeignKey>();
        var index = 0;
        foreach (var key in keys.EnumerateArray())
        {
            var foreignKey = ReadForeignKey(key, table, $"{path}.foreignKeys[{index++}]", declared);
            if (foreignKey is not null)
            {
                foreignKeys.Add(foreignKey);
            }
        }

        return foreignKeys;
    }

    private SchemaForeignKey? ReadForeignKey(
        JsonElement key,
        string table,
        string path,
        IReadOnlyDictionary<string, HashSet<string>> declared)
    {
        if (key.ValueKind != JsonValueKind.Object
            || !key.TryGetProperty("fields", out var fields)
            || !key.TryGetProperty("reference", out var reference)
            || reference.ValueKind != JsonValueKind.Object)
        {
            Fail(SchemaErrorCodes.InvalidKey, path, "needs 'fields' and a 'reference' object");
            return null;
        }

        OnlyKnown(key, path, "fields", "reference");
        OnlyKnown(reference, $"{path}.reference", "resource", "fields");

        // The standard reads a reference without a resource as one to the same table.
        var referenced = table;
        if (reference.TryGetProperty("resource", out var resource))
        {
            if (resource.ValueKind != JsonValueKind.String)
            {
                Fail(SchemaErrorCodes.InvalidKey, $"{path}.reference", "has a 'resource' that is not a table name");
                return null;
            }

            referenced = resource.GetString()!;
        }

        if (!declared.TryGetValue(referenced, out var referencedFields))
        {
            Fail(SchemaErrorCodes.InvalidKey, $"{path}.reference", $"names table '{referenced}', which the schema does not have");
            return null;
        }

        if (!reference.TryGetProperty("fields", out var targets))
        {
            Fail(SchemaErrorCodes.InvalidKey, $"{path}.reference", "needs 'fields'");
            return null;
        }

        var local = ReadKeyNames(fields, $"{path}.fields", declared[table], table);
        var remote = ReadKeyNames(targets, $"{path}.reference.fields", referencedFields, referenced);
        if (local.Count != remote.Count)
        {
            Fail(SchemaErrorCodes.InvalidKey, path, $"pairs {local.Count} field(s) with {remote.Count} referenced field(s)");
            return null;
        }

        return local.Count == 0 ? null : new SchemaForeignKey(local, referenced, remote);
    }

    // Table Schema v2 writes a key's fields as one name or as a list of names.
    private List<string> ReadKeyNames(JsonElement names, string path, HashSet<string> fields, string table)
    {
        List<string>? keyNames = names.ValueKind == JsonValueKind.String ? [names.GetString()!] : StringList(names);
        if (keyNames is null)
        {
            Fail(SchemaErrorCodes.InvalidKey, path, "is neither a field name nor a non-empty list of field names");
            return [];
        }

        var unknown = keyNames.Where(name => !fields.Contains(name)).ToList();
        foreach (var name in unknown)
        {
            Fail(SchemaErrorCodes.InvalidKey, path, $"names '{name}', which is not a field of table '{table}'");
        }

        return unknown.Count == 0 ? keyNames : [];
    }

    private static HashSet<string> DeclaredFieldNames(JsonElement table)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        if (table.ValueKind == JsonValueKind.Object
            && table.TryGetProperty("fields", out var fields)
            && fields.ValueKind == JsonValueKind.Array)
        {
            foreach (var field in fields.EnumerateArray())
            {
                if (field.ValueKind == JsonValueKind.Object
                    && field.TryGetProperty("name", out var name)
                    && name.ValueKind == JsonValueKind.String)
                {
                    names.Add(name.GetString()!);
                }
            }
        }

        return names;
    }

    /// <summary>The strings of a non-empty list holding nothing else, or null for anything other than that.</summary>
    private static List<string>? StringList(JsonElement values) =>
        values.ValueKind == JsonValueKind.Array
        && values.GetArrayLength() > 0
        && values.EnumerateArray().All(value => value.ValueKind == JsonValueKind.String)
            ? [.. values.EnumerateArray().Select(value => value.GetString()!)]
            : null;

    /// <summary>A type name as the file spells it: the string itself, or the raw JSON of anything else.</summary>
    private static string Spelling(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString()! : value.GetRawText();

    private string? RequiredString(JsonElement element, string property, string path)
    {
        if (element.TryGetProperty(property, out var value)
            && value.ValueKind == JsonValueKind.String
            && value.GetString() is { Length: > 0 } text)
        {
            return text;
        }

        Invalid(path, $"needs a non-empty string '{property}'");
        return null;
    }

    private void OnlyKnown(JsonElement element, string path, params string[] known)
    {
        var unsupported = element.EnumerateObject().Where(property => !known.Contains(property.Name, StringComparer.Ordinal));
        foreach (var property in unsupported)
        {
            Fail(
                SchemaErrorCodes.UnsupportedProperty,
                path,
                $"has property '{property.Name}', which is not supported; use {string.Join(", ", known)}");
        }
    }

    private void Invalid(string path, string reason) => Fail(SchemaErrorCodes.Invalid, path, reason);

    private void Fail(string code, string path, string reason) =>
        _errors.Add(Error.Validation(code, $"{path} {reason}"));
}

/// <summary>The codes of a schema's load errors, which docs/extraction.md publishes.</summary>
internal static class SchemaErrorCodes
{
    public const string InvalidJson = "Schema.InvalidJson";
    public const string Invalid = "Schema.Invalid";
    public const string TableSchemaVersion = "Schema.TableSchemaVersion";
    public const string UnsupportedType = "Schema.UnsupportedType";
    public const string UnsupportedProperty = "Schema.UnsupportedProperty";
    public const string InvalidKey = "Schema.InvalidKey";
}
