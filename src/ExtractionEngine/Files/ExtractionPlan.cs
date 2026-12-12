using System.Text.RegularExpressions;
using System.Xml;
using ExtractionEngine.Schema;

namespace ExtractionEngine.Files;

/// <summary>An extraction file as the engine runs it: parsed, and tied to the target schema's tables and columns.</summary>
/// <param name="Source">The source the extraction file reads.</param>
/// <param name="Tables">The top-level tables the file maps, each with the tables read under it.</param>
/// <param name="Undecided">The target schema's columns, as <c>table.column</c>, that the file has no line for
/// and the engine does not fill: the gap list's <c>undecided</c>.</param>
internal sealed record ExtractionPlan(
    string Source,
    IReadOnlyList<TablePlan> Tables,
    IReadOnlyList<string> Undecided);

/// <summary>One file kind: the files its <c>name</c> glob matches, read by the <c>xml</c> reader.</summary>
/// <param name="Glob">Its <c>name</c>, relative to the data directory - or, read inside a folder record, to the
/// record's folder - with wildcards in its file name only.</param>
/// <param name="Namespaces">The prefixes the file kind's XPaths use.</param>
internal sealed record FileKindPlan(
    string Name,
    PathGlob Glob,
    XmlNamespaceManager Namespaces);

/// <summary>
/// A glob of path levels, relative to a directory: each level one folder's or file's name, matched ignoring
/// case, in which <c>*</c> matches any characters and <c>?</c> one. A glob with no levels - <c>.</c> - is the
/// directory itself.
/// </summary>
/// <param name="Text">The glob as the extraction file writes it.</param>
internal sealed record PathGlob(string Text, IReadOnlyList<string> Levels);

/// <summary>
/// A table: its records, where they are, and its lines. A top-level table and a by-key child are read on
/// their own - items from the data files of a file kind, folders from the data directory - and a nested
/// child under each record of its parent: items inside an item, folders inside a folder.
/// </summary>
/// <param name="Records">Where the table's records are.</param>
/// <param name="Columns">The <c>mapped</c> lines; every other column of the table is left empty.</param>
/// <param name="Join">How a child table is tied to its parent; null for a top-level table.</param>
/// <param name="ParentKeys">A child table's foreign keys to its parent table - whose columns the engine
/// fills from the parent record of a <see cref="JoinKind.Nested"/> child - empty for a top-level table.</param>
/// <param name="OneToOne">A child whose primary key is its foreign key to its parent, so a parent record has
/// at most one of it: a record of it that found nothing is no record.</param>
/// <param name="Children">The child tables under each of this table's records, nested or by key, in the order
/// the extraction file lists them.</param>
/// <param name="Repeats">How a top-level table's records recur; null for a child table, which is read under
/// its parent's records.</param>
internal sealed record TablePlan(
    SchemaTable Table,
    RecordPlan Records,
    IReadOnlyList<ColumnPlan> Columns,
    JoinKind? Join,
    IReadOnlyList<SchemaForeignKey> ParentKeys,
    bool OneToOne,
    IReadOnlyList<TablePlan> Children,
    RepeatStrategy? Repeats);

/// <summary>Where a table's records are: its <c>record</c>.</summary>
internal abstract record RecordPlan;

/// <summary>
/// Item records: each element <see cref="Select"/> matches - in each data file of <see cref="FileKind"/>
/// for a table read on its own, and relative to each parent record for a nested child, which is read from
/// its parent's file kind.
/// </summary>
internal sealed record ItemRecords(FileKindPlan FileKind, string Select) : RecordPlan;

/// <summary>
/// Folder records: each folder whose path fits one of <see cref="Globs"/> - relative to the data directory
/// for a table read on its own, and to each parent record's folder for a nested child.
/// </summary>
internal sealed record FolderRecords(IReadOnlyList<PathGlob> Globs) : RecordPlan;

/// <summary>How a child table is tied to its parent: its <c>record.join</c>.</summary>
internal enum JoinKind
{
    /// <summary><c>nested</c>: read inside each parent record, with its parent keys filled from it.</summary>
    Nested,

    /// <summary><c>by_key</c>: read on its own, and attached to the parent record its foreign key names.</summary>
    ByKey,
}

/// <summary>A <c>mapped</c> line: where its column's value comes from and how the source spells it.</summary>
/// <param name="Source">Where the value is.</param>
/// <param name="NullValues">Placeholders that mean "no value".</param>
/// <param name="Match">The pattern that narrows the value, if any.</param>
internal sealed record ColumnPlan(
    SchemaField Field,
    ValueSource Source,
    IReadOnlyList<string> NullValues,
    Regex? Match);

/// <summary>Where a line finds its value in a record.</summary>
internal abstract record ValueSource;

/// <summary><c>select</c> in an item record: an XPath relative to the record.</summary>
internal sealed record SelectInItem(string Select) : ValueSource;

/// <summary><c>file</c> and <c>select</c> in a folder record: an XPath in the one file of the kind in the record's folder.</summary>
internal sealed record SelectInFile(FileKindPlan FileKind, string Select) : ValueSource;

/// <summary><c>folder_name</c> in a folder record: the name of its folder (0) or of the folder above it (1).</summary>
internal sealed record FolderName(int Level) : ValueSource;

/// <summary><c>file_names</c> in a folder record: the files the globs match in its folder, by their paths relative to it.</summary>
internal sealed record FileNames(IReadOnlyList<PathGlob> Globs) : ValueSource;
