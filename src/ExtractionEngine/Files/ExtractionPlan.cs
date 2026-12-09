using System.Text.RegularExpressions;
using System.Xml;
using ExtractionEngine.Schema;

namespace ExtractionEngine.Files;

/// <summary>An extraction file as the engine runs it: parsed, and tied to the target schema's tables and columns.</summary>
/// <param name="Source">The source the extraction file reads.</param>
/// <param name="FileKinds">The file kinds, each the data files one name glob finds, read by one reader.</param>
/// <param name="Tables">The top-level tables the file maps, each read from one file kind, with the tables read under them.</param>
/// <param name="Undecided">The target schema's columns, as <c>table.column</c>, that the file has no line for
/// and the engine does not fill: the gap list's <c>undecided</c>.</param>
internal sealed record ExtractionPlan(
    string Source,
    IReadOnlyList<FileKindPlan> FileKinds,
    IReadOnlyList<TablePlan> Tables,
    IReadOnlyList<string> Undecided);

/// <summary>One file kind: the data files its <c>name</c> glob matches, read by the <c>xml</c> reader.</summary>
/// <param name="Glob">Its <c>name</c>, a glob relative to the data directory.</param>
/// <param name="Directory">The glob's directory, relative to the data directory; empty for the data directory itself.</param>
/// <param name="FilePattern">The glob's file name, with <c>*</c> and <c>?</c> as its only wildcards.</param>
/// <param name="Namespaces">The prefixes the file kind's XPaths use.</param>
internal sealed record FileKindPlan(
    string Name,
    string Glob,
    string Directory,
    string FilePattern,
    XmlNamespaceManager Namespaces);

/// <summary>
/// A table: a record for each element <see cref="Select"/> matches - in each data file of
/// <see cref="FileKind"/> for a top-level table, and relative to each record of its parent table for a
/// child table, which is read from its parent's file kind.
/// </summary>
/// <param name="Columns">The <c>mapped</c> lines; every other column of the table is left empty.</param>
/// <param name="Join">How a child table is tied to its parent; null for a top-level table.</param>
/// <param name="ParentKeys">A child table's foreign keys to its parent table - whose columns the engine
/// fills from the parent record of a <see cref="JoinKind.Nested"/> child - empty for a top-level table.</param>
/// <param name="Children">The child tables under each of this table's records, nested or by key, in the order
/// the extraction file lists them.</param>
/// <param name="Repeats">How a top-level table's records recur across data files; null for a child table,
/// which is read under its parent's records.</param>
internal sealed record TablePlan(
    SchemaTable Table,
    FileKindPlan FileKind,
    string Select,
    IReadOnlyList<ColumnPlan> Columns,
    JoinKind? Join,
    IReadOnlyList<SchemaForeignKey> ParentKeys,
    IReadOnlyList<TablePlan> Children,
    RepeatStrategy? Repeats);

/// <summary>How a child table is tied to its parent: its <c>record.join</c>.</summary>
internal enum JoinKind
{
    /// <summary><c>nested</c>: read inside each parent record, with its parent keys filled from it.</summary>
    Nested,

    /// <summary><c>by_key</c>: read on its own, and attached to the parent record its foreign key names.</summary>
    ByKey,
}

/// <summary>A <c>mapped</c> line: where its column's value comes from and how the source spells it.</summary>
/// <param name="Select">An XPath relative to the record.</param>
/// <param name="NullValues">Placeholders that mean "no value".</param>
/// <param name="Match">The pattern that narrows the value, if any.</param>
internal sealed record ColumnPlan(
    SchemaField Field,
    string Select,
    IReadOnlyList<string> NullValues,
    Regex? Match);
