using ErrorOr;

namespace ExtractionEngine.Schema;

/// <summary>
/// A target schema: what an API stores, as it publishes it for extraction files - the tables and columns
/// an extraction must fill. Our thin wrapper <c>{name, version, tables}</c> around one standard
/// Frictionless Table Schema v2 per table.
/// </summary>
public sealed class TargetSchema
{
    internal TargetSchema(string name, int version, IReadOnlyList<SchemaTable> tables)
    {
        Name = name;
        Version = version;
        Tables = tables;
    }

    /// <summary>The schema's name, which an extraction file names as <c>name@version</c>.</summary>
    public string Name { get; }

    /// <summary>The schema's version; an extraction file written for another one is refused.</summary>
    public int Version { get; }

    /// <summary>The tables in the order the file lists them.</summary>
    public IReadOnlyList<SchemaTable> Tables { get; }

    /// <summary>Reads a schema file, or every reason it does not load.</summary>
    public static ErrorOr<TargetSchema> Parse(string json) => SchemaParser.Parse(json);
}

/// <summary>One table: a standard Table Schema, named by its key in the wrapper's <c>tables</c>.</summary>
/// <param name="PrimaryKey">The columns that identify a row; empty when the table has no primary key.</param>
public sealed record SchemaTable(
    string Name,
    IReadOnlyList<SchemaField> Fields,
    IReadOnlyList<string> PrimaryKey,
    IReadOnlyList<SchemaForeignKey> ForeignKeys);

/// <summary>One column of a table.</summary>
/// <param name="ItemType">A <see cref="FieldType.List"/>'s item type (always <see cref="FieldType.String"/>);
/// null for every other type.</param>
/// <param name="Categories">The only values a <see cref="FieldType.String"/> accepts; empty when any value goes.</param>
public sealed record SchemaField(
    string Name,
    FieldType Type,
    FieldType? ItemType,
    string? Description,
    bool Required,
    IReadOnlyList<string> Categories);

/// <summary>A foreign key: <see cref="Fields"/> of this table reference <see cref="ReferencedFields"/> of another.</summary>
public sealed record SchemaForeignKey(
    IReadOnlyList<string> Fields,
    string ReferencedTable,
    IReadOnlyList<string> ReferencedFields);

/// <summary>The Table Schema field types the engine decodes.</summary>
public enum FieldType
{
    String,
    Integer,

    /// <summary>A decimal number, whose fraction (if any) follows a decimal point, never a comma.</summary>
    Number,

    Boolean,
    Date,
    DateTime,

    /// <summary>A list of strings, filled from every node a selector matches - never a delimited string.</summary>
    List,
}
