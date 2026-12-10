using System.Globalization;
using System.Text.Json;
using ErrorOr;
using Json.Pointer;
using Json.Schema;

namespace Uploader.Infrastructure.MappingFiles;

/// <summary>
/// The mapping file's JSON Schema, <c>mapping-file.schema.json</c>, embedded in this assembly: the
/// shape of the file - which fields it may hold entries for, which of them key on a sample type, what an
/// entry says - with no unknown property anywhere. It is the first check a file passes, so the checks
/// after it can rely on the shape.
/// <para>
/// The extraction engine checks its own file the same way; the uploader keeps a copy of the idea rather
/// than share the engine, which only an API's Infrastructure may reference.
/// </para>
/// </summary>
internal static class MappingFileSchema
{
    /// <summary>The embedded file's logical name (see the project file).</summary>
    public const string ResourceName = "mapping-file.schema.json";

    // Kept whole, beside the schema built from it: a failure's reason quotes the keyword that failed -
    // an enum's values, a required property - which the evaluation results do not carry.
    private static readonly JsonDocument SchemaDocument = LoadDocument();
    private static readonly JsonSchema Schema = JsonSchema.Build(SchemaDocument.RootElement);

    // Only the keywords that fail say why: an applicator (properties, $ref, then) failing because one of
    // them did would repeat the same problem one level up. Messages are English whatever the host's culture.
    private static readonly EvaluationOptions Options = new()
    {
        OutputFormat = OutputFormat.List,
        IncludeApplicatorErrors = false,
        Culture = CultureInfo.InvariantCulture,
    };

    /// <summary>The schema itself, as embedded - for the test that pins it to the fields the code looks up.</summary>
    public static JsonElement Document => SchemaDocument.RootElement;

    /// <summary>
    /// Every way <paramref name="file"/> does not fit the JSON Schema, each naming the path to where it
    /// sits and what is wrong there; none when it fits.
    /// </summary>
    public static List<Error> Check(JsonElement file)
    {
        var results = Schema.Evaluate(file, Options);
        if (results.IsValid)
        {
            return [];
        }

        var errors = new List<Error>();
        foreach (var detail in results.Details ?? [])
        {
            var evaluationPath = Segments(detail.EvaluationPath);

            // A failing `if` only means its `then` does not apply: that is not a problem with the file.
            if (detail.Errors is null || evaluationPath.Contains("if"))
            {
                continue;
            }

            var location = Segments(detail.InstanceLocation);
            var value = Locate(file, location);
            var subschema = Subschema(evaluationPath);
            var what = location.Count == 0
                ? "the mapping file does not fit its JSON Schema"
                : $"{MappingFilePath.Of(location)} does not fit the mapping file's JSON Schema";
            foreach (var (keyword, message) in detail.Errors)
            {
                errors.Add(Error.Validation(
                    MappingFileErrorCodes.Invalid,
                    $"{what}: {Reason(keyword, message, value, subschema, evaluationPath, location)}"));
            }
        }

        return errors;
    }

    // Why a keyword failed, said with the value that failed it. A keyword not named here keeps the
    // library's own message.
    private static string Reason(
        string keyword,
        string message,
        JsonElement value,
        JsonElement subschema,
        IReadOnlyList<string> evaluationPath,
        IReadOnlyList<string> location)
    {
        switch (keyword)
        {
            case "enum" when Has(subschema, "enum", out var allowed):
                return $"{Show(value)} is not one of {string.Join(", ", allowed.EnumerateArray().Select(Show))}";

            // Only a value of an entry has a pattern that is not the source's.
            case "pattern" when location is [.., "values", _]:
                return $"{Show(value)} has whitespace around it, and a served value is trimmed before it is compared";

            case "pattern" when Has(subschema, "pattern", out var pattern):
                return $"{Show(value)} does not match {pattern.GetString()}";

            case "required" when Has(subschema, "required", out var required) && value.ValueKind == JsonValueKind.Object:
                var missing = required.EnumerateArray().Select(name => name.GetString()!).Where(name => !value.TryGetProperty(name, out _));
                return $"it needs {string.Join(", ", missing.Select(name => $"'{name}'"))}";

            case "type" when Has(subschema, "type", out var type):
                return $"{Show(value)} is not {(type.GetString() is "array" or "object" ? "an" : "a")} {type.GetString()}";

            case "minLength" or "minItems":
                return "it is empty";

            // A false schema: a property the file may not have. Under a `then`, a term on a no_term entry,
            // which says the values have none; a field the uploader does not look up; a sample type on a
            // field that does not key on one; or a property the format does not have at all.
            case "":
                return evaluationPath.Contains("then") ? "only a term entry takes it"
                    : location is ["fields", _] ? "the uploader does not look this field up, so it takes no entries"
                    : location is [.., "sample_type"] ? "only the four material-code fields key on a sample type"
                    : "the format has no such property here";

            default:
                return message;
        }
    }

    private static bool Has(JsonElement subschema, string keyword, out JsonElement value)
    {
        value = default;
        return subschema.ValueKind == JsonValueKind.Object && subschema.TryGetProperty(keyword, out value);
    }

    /// <summary>A failing value as a message quotes it: a string in single quotes, anything else as its JSON.</summary>
    private static string Show(JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? $"'{value.GetString()}'" : value.GetRawText();

    /// <summary>The value at an instance location, or an undefined element when there is none.</summary>
    private static JsonElement Locate(JsonElement file, IReadOnlyList<string> segments)
    {
        var value = file;
        foreach (var segment in segments)
        {
            value = value.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var index)
                ? index < value.GetArrayLength() ? value[index] : default
                : value.ValueKind == JsonValueKind.Object && value.TryGetProperty(segment, out var child) ? child : default;
        }

        return value;
    }

    /// <summary>
    /// The subschema an evaluation path ends at, following each <c>$ref</c> it passes through - all of them
    /// local - or an undefined element when the path leads nowhere.
    /// </summary>
    private static JsonElement Subschema(IReadOnlyList<string> evaluationPath)
    {
        var root = SchemaDocument.RootElement;
        var subschema = root;
        for (var index = 0; index < evaluationPath.Count; index++)
        {
            var segment = evaluationPath[index];

            // JsonSchema.Net writes an `items` failure's path with `items` twice (.../values/items/items).
            if (segment == "items" && index > 0 && evaluationPath[index - 1] == "items")
            {
                continue;
            }

            subschema = segment == "$ref" && Has(subschema, "$ref", out var reference) ? Resolve(root, reference.GetString()!)
                : subschema.ValueKind == JsonValueKind.Array && int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out var item) && item < subschema.GetArrayLength() ? subschema[item]
                : Has(subschema, segment, out var child) ? child
                : default;
        }

        return subschema;
    }

    // A local reference, "#/$defs/entry", as the schema element it names.
    private static JsonElement Resolve(JsonElement root, string reference)
    {
        var target = root;
        foreach (var segment in Segments(JsonPointer.Parse(reference.TrimStart('#'))))
        {
            target = Has(target, segment, out var child) ? child : default;
        }

        return target;
    }

    private static List<string> Segments(JsonPointer pointer) =>
        [.. Enumerable.Range(0, pointer.SegmentCount).Select(index => pointer.GetSegment(index).ToString())];

    private static JsonDocument LoadDocument()
    {
        using var stream = typeof(MappingFileSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The mapping file's JSON Schema '{ResourceName}' is not embedded.");
        return JsonDocument.Parse(stream);
    }
}
