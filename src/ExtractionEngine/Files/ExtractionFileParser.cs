using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using System.Xml.XPath;
using ErrorOr;
using ExtractionEngine.Decoding;
using ExtractionEngine.Schema;

namespace ExtractionEngine.Files;

/// <summary>
/// Loads an extraction file into the <see cref="ExtractionPlan"/> the engine runs, checking it in two
/// stages once its <c>format_version</c> is the one this engine reads. First its shape, against the
/// extraction file's own JSON Schema (<see cref="ExtractionFileSchema"/>); a file of the wrong shape stops
/// there. Then what it says, against the API's target schema - its version, tables and columns that exist,
/// required columns mapped, a join on every child table and on no other, a nested child's parent keys left
/// to the engine, a by-key child's joined on a parent key that names one record, null values that fit their
/// column - against how a table's records are read, items or folders, and the lines each takes - and
/// against what the engine can run: a reader and an order it has, usable globs, XPaths and patterns that
/// compile. Each stage reports every problem at once, each with the path to where it
/// sits. Nothing here touches the disk.
/// </summary>
internal sealed class ExtractionFileParser
{
    /// <summary>The one version of the extraction file format this engine reads.</summary>
    public const int FormatVersion = 1;

    /// <summary>The only reader built so far.</summary>
    private const string XmlReader = "xml";

    /// <summary>The only file order: by file name, compared ordinally.</summary>
    private const string FileNameOrder = "file-name";

    private const string Mapped = "mapped";

    private const string Accumulate = "accumulate";

    private const string Nested = "nested";

    private const string ByKey = "by_key";

    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    // How long a `match` may run on one value; a pattern that backtracks past it fails that value.
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(1);

    private readonly TargetSchema _schema;
    private readonly List<Error> _errors = [];

    // Every column the file has a line for, mapped or no_source.
    private readonly HashSet<(string Table, string Column)> _lines = [];

    private ExtractionFileParser(TargetSchema schema) => _schema = schema;

    public static ErrorOr<ExtractionPlan> Parse(string json, TargetSchema schema)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, DocumentOptions);
        }
        catch (JsonException exception)
        {
            return Error.Validation(ExtractionErrorCodes.InvalidJson, $"the extraction file is not valid JSON: {exception.Message}");
        }

        using (document)
        {
            var otherVersion = OtherFormatVersion(document.RootElement);
            if (otherVersion is not null)
            {
                return otherVersion.Value;
            }

            var jsonSchemaErrors = ExtractionFileSchema.Check(document.RootElement);
            if (jsonSchemaErrors.Count > 0)
            {
                return jsonSchemaErrors;
            }

            var file = document.RootElement.Deserialize<FileDocument>(SerializerOptions)
                ?? throw new InvalidOperationException("The JSON Schema let through an extraction file that is not an object.");
            var parser = new ExtractionFileParser(schema);
            var plan = parser.ReadFile(file);
            return parser._errors.Count > 0 ? parser._errors : plan;
        }
    }

    // A file written in another version of the format may have another shape, so its version is checked
    // before its shape: which version this engine reads is what its writer needs to hear. A file without one
    // is left to the JSON Schema, which requires it.
    private static Error? OtherFormatVersion(JsonElement file) =>
        file.ValueKind == JsonValueKind.Object
        && file.TryGetProperty("format_version", out var version)
        && !(version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == FormatVersion)
            ? Error.Validation(
                ExtractionErrorCodes.FormatVersion,
                $"format_version is {(version.ValueKind == JsonValueKind.String ? $"'{version.GetString()}'" : version.GetRawText())}, but this engine reads format version {FormatVersion}")
            : null;

    private ExtractionPlan ReadFile(FileDocument file)
    {
        // A target schema change can invalidate an approved file, so a file written for another version is refused.
        var expected = $"{_schema.Name}@{_schema.Version}";
        if (file.Schema != expected)
        {
            _errors.Add(Error.Validation(ExtractionErrorCodes.SchemaVersion, $"schema names '{file.Schema}', but this API reads {expected}"));
        }

        var fileKinds = new Dictionary<string, FileKindPlan>(StringComparer.Ordinal);
        foreach (var (name, fileKind) in file.Files)
        {
            var plan = ReadFileKind(name, fileKind, $"files.{name}");
            if (plan is not null)
            {
                fileKinds.Add(name, plan);
            }
        }

        var tables = ReadTables(file.Tables, fileKinds);
        return new ExtractionPlan(file.Source, tables, Undecided());
    }

    // The target schema's columns with no line, in its order - minus a child table's key to its parent: a
    // nested child's is the engine's to fill from the parent record, a by-key child's has a mapped line or
    // the file does not load, and a table the file does not map leaves it to whichever join maps it.
    private List<string> Undecided() =>
    [
        .. _schema.Tables.SelectMany(table => table.Fields
            .Where(field => !IsParentKey(table, field.Name) && !_lines.Contains((table.Name, field.Name)))
            .Select(field => GapList.Column(table.Name, field.Name))),
    ];

    // A foreign key to another table makes a table that table's child: nested, read under its records with
    // the key's columns filled by the engine from the parent record; or by key, reading them itself.
    private static List<SchemaForeignKey> ParentKeys(SchemaTable table) =>
        [.. table.ForeignKeys.Where(key => key.ReferencedTable != table.Name)];

    private static bool IsParentKey(SchemaTable table, string column) =>
        ParentKeys(table).Any(key => key.Fields.Contains(column));

    private FileKindPlan? ReadFileKind(string name, FileKindDocument fileKind, string path)
    {
        if (fileKind.Reader != XmlReader)
        {
            Fail(ExtractionErrorCodes.Unsupported, path, $"names reader '{fileKind.Reader}'; the only reader is '{XmlReader}'");
        }

        if (fileKind.Order is not null && fileKind.Order != FileNameOrder)
        {
            Fail(ExtractionErrorCodes.Unsupported, path, $"names order '{fileKind.Order}'; the only order is '{FileNameOrder}'");
        }

        var namespaces = new XmlNamespaceManager(new NameTable());
        foreach (var (prefix, uri) in fileKind.Namespaces ?? [])
        {
            try
            {
                namespaces.AddNamespace(prefix, uri);
            }
            catch (ArgumentException exception)
            {
                // XML reserves the prefixes xml and xmlns, and their namespaces.
                Invalid($"{path}.namespaces.{prefix}", $"cannot be declared: {exception.Message}");
            }
        }

        if (fileKind.Reader != XmlReader)
        {
            return null;
        }

        var glob = fileKind.Name;
        var levels = glob.Split('/');
        var problem = GlobProblem(glob, levels)
            ?? (levels[..^1].Any(level => level.IndexOfAny(['*', '?']) >= 0) ? "may hold wildcards only in its file name" : null);
        if (problem is not null)
        {
            Invalid(path, $"has name '{glob}', which {problem}");
            return null;
        }

        return new FileKindPlan(name, new PathGlob(glob, levels), namespaces);
    }

    // What makes a glob unusable, whatever it finds: a glob is relative to a directory and read one level at
    // a time, so it is never absolute, never leaves its directory and never spans levels with `**`.
    private static string? GlobProblem(string glob, string[] levels) =>
        Path.IsPathRooted(glob) || glob.Contains('\\', StringComparison.Ordinal) ? "must be relative, with '/' between levels"
        : levels.Any(level => level is "" or "." or "..") ? "must not hold an empty, '.' or '..' level"
        : glob.Contains("**", StringComparison.Ordinal) ? "holds '**'; a glob is read one level at a time, and '*' stays within one name"
        : null;

    /// <summary>
    /// A glob of <c>file_names</c>, or of a folder record's <c>folders</c> - where <c>.</c>, the parent record's
    /// own folder, is allowed when <paramref name="nested"/>.
    /// </summary>
    private PathGlob? ReadGlob(string glob, string path, bool folders, bool nested)
    {
        if (glob == "." && folders)
        {
            if (nested)
            {
                return new PathGlob(glob, []);
            }

            Invalid(path, "is '.', the folder of the record a nested child is read under; only a nested child's folders take it");
            return null;
        }

        var levels = glob.Split('/');
        var problem = GlobProblem(glob, levels);
        if (problem is not null)
        {
            Invalid(path, $"is '{glob}', which {problem}");
            return null;
        }

        return new PathGlob(glob, levels);
    }

    private List<TablePlan> ReadTables(Dictionary<string, TableDocument> tables, IReadOnlyDictionary<string, FileKindPlan> fileKinds)
    {
        // Every table the file maps that the target schema has, with the table it is a child of.
        var mapped = new List<MappedTable>();
        foreach (var (name, table) in tables)
        {
            var tablePath = $"tables.{name}";
            var schemaTable = _schema.Tables.FirstOrDefault(candidate => candidate.Name == name);
            if (schemaTable is null)
            {
                Fail(ExtractionErrorCodes.UnknownTable, tablePath, $"names a table the target schema {_schema.Name} does not have");
                continue;
            }

            var parentKeys = ParentKeys(schemaTable);
            var parents = parentKeys.Select(key => key.ReferencedTable).Distinct(StringComparer.Ordinal).ToList();
            if (parents.Count > 1)
            {
                Fail(
                    ExtractionErrorCodes.Unsupported,
                    tablePath,
                    $"has foreign keys to {string.Join(" and ", parents)}; the engine reads a child table under one parent table");
                continue;
            }

            mapped.Add(new MappedTable(schemaTable, table, tablePath, parents.FirstOrDefault(), parentKeys));
        }

        var plans = new List<TablePlan>();
        var reached = new HashSet<string>(StringComparer.Ordinal);
        foreach (var table in mapped.Where(table => table.Parent is null))
        {
            var plan = ReadTable(table, fileKinds, null, null, null, mapped, reached);
            if (plan is not null)
            {
                plans.Add(plan);
            }
        }

        // A child table is read only with its parent's records, so one whose parent is never read is never read.
        // What it says about its join is checked all the same.
        foreach (var table in mapped.Where(table => !reached.Contains(table.Table.Name)))
        {
            ReadJoin(table);
            var tied = table.Document.Record.Join == ByKey ? "joins" : "is read under";
            Invalid(
                table.Path,
                tables.ContainsKey(table.Parent!)
                    ? $"{tied} its parent table '{table.Parent}', which is not read itself"
                    : $"{tied} its parent table '{table.Parent}', which the extraction file does not map");
        }

        return plans;
    }

    /// <summary>
    /// Reads one table and, under it, every table the file maps as its child. A top-level table and a
    /// by-key child are read on their own: items from the file kind their record names, or folders from the
    /// data directory. A nested child is read inside each record of its parent: items inside an item, read
    /// from <paramref name="parent"/>'s file kind, and folders inside a folder.
    /// </summary>
    /// <param name="parent">The table it is a child of; null for a top-level table.</param>
    /// <param name="parentRecords">Where the parent's records are; null for a top-level table, and for a child
    /// whose parent's records could not be read.</param>
    /// <param name="parentDepth">The fewest levels below the data directory a folder record of the parent
    /// sits; null when its records are not folders, or could not be read.</param>
    private TablePlan? ReadTable(
        MappedTable table,
        IReadOnlyDictionary<string, FileKindPlan> fileKinds,
        MappedTable? parent,
        RecordPlan? parentRecords,
        int? parentDepth,
        IReadOnlyList<MappedTable> mapped,
        HashSet<string> reached)
    {
        reached.Add(table.Table.Name);
        var path = table.Path;

        // A child that does not say how it joins is read as nested, so that what is under it is still checked.
        var join = ReadJoin(table);
        JoinKind? readAs = table.Parent is null ? null : join ?? JoinKind.Nested;
        RecordPlan? records = IsFolderRecord(table)
            ? ReadFolderRecords(table, readAs, parent)
            : ReadItemRecords(table, readAs, parent, parentRecords, fileKinds);

        // How deep its folders sit, for a line reading the name of the folder above one.
        var depth = records is FolderRecords folders
            ? (readAs is JoinKind.Nested ? parentDepth : 0) + folders.Globs.Min(glob => glob.Levels.Count)
            : null;

        if (join is JoinKind.ByKey)
        {
            CheckByKey(table, parent!);
        }

        // A child's records belong to its parent's, so the parent's repeats says how they recur.
        if (table.Parent is not null && table.Document.Repeats is not null)
        {
            Invalid($"{path}.repeats", "is declared on a child table; only a top-level table repeats, as a child table's records belong to its parent's");
        }

        // The columns of a child's foreign key to its parent. A nested child's are the engine's to fill from
        // the parent record, never a line's; a by-key child's must be mapped, as the key it is joined on. A
        // child that does not say how it joins has them neither refused nor required.
        var parentKeys = table.ParentKeys.SelectMany(key => key.Fields).ToHashSet(StringComparer.Ordinal);
        var engineFilled = join is JoinKind.Nested ? parentKeys : [];
        var joinKey = join is JoinKind.ByKey ? parentKeys : [];
        var columns = new List<ColumnPlan>();
        foreach (var (column, line) in table.Document.Columns)
        {
            _lines.Add((table.Table.Name, column));
            var plan = ReadLine(table, engineFilled, column, line, records, depth, fileKinds, $"{path}.columns.{column}");
            if (plan is not null)
            {
                columns.Add(plan);
            }
        }

        // A top-level table has no parent keys, and a child that does not say how it joins has them all exempt.
        CheckRequiredColumns(table.Table, join is null ? parentKeys : engineFilled, joinKey, table.Document.Columns, path);

        var children = new List<TablePlan>();
        foreach (var child in mapped.Where(child => child.Parent == table.Table.Name))
        {
            var plan = ReadTable(child, fileKinds, table, records, depth, mapped, reached);
            if (plan is not null)
            {
                children.Add(plan);
            }
        }

        // The JSON Schema holds `repeats` to its two values; the default is once.
        RepeatStrategy? repeats = table.Parent is not null ? null
            : table.Document.Repeats == Accumulate ? RepeatStrategy.Accumulate
            : RepeatStrategy.Once;
        return records is null
            ? null
            : new TablePlan(table.Table, records, columns, readAs, table.ParentKeys, IsOneToOne(table), children, repeats);
    }

    // The JSON Schema gives a record `folders` or a `select`, never both.
    private static bool IsFolderRecord(MappedTable table) => table.Document.Record.Folders is not null;

    // A child whose primary key is its foreign key to its parent has at most one record per parent record.
    private static bool IsOneToOne(MappedTable table) =>
        table.ParentKeys.Count > 0
        && table.Table.PrimaryKey.Count > 0
        && table.Table.PrimaryKey.ToHashSet(StringComparer.Ordinal).SetEquals(table.ParentKeys.SelectMany(key => key.Fields));

    /// <summary>
    /// A table's folder records: the folders its globs find, relative to the data directory for a table read
    /// on its own, and to each parent record's folder - which <c>.</c> names - for a nested child, whose parent
    /// must then be read from folders too.
    /// </summary>
    private FolderRecords? ReadFolderRecords(MappedTable table, JoinKind? readAs, MappedTable? parent)
    {
        if (readAs is JoinKind.Nested && !IsFolderRecord(parent!))
        {
            Invalid(
                $"{table.Path}.record.folders",
                $"names folders, but the {parent!.Table.Name} records it is read under are items, which hold no folder; a nested child of an item record is read inside it with a 'select'");
            return null;
        }

        var globs = table.Document.Record.Folders!
            .Select((glob, index) => ReadGlob(glob, $"{table.Path}.record.folders[{index}]", folders: true, nested: readAs is JoinKind.Nested))
            .ToList();
        return globs.Any(glob => glob is null) ? null : new FolderRecords([.. globs.OfType<PathGlob>()]);
    }

    /// <summary>
    /// A table's item records: what its <c>select</c> finds, in each data file of the file kind its record
    /// names for a table read on its own, and inside each parent record, from the parent's file kind, for a
    /// nested child, whose parent must then be read as items too.
    /// </summary>
    private ItemRecords? ReadItemRecords(
        MappedTable table,
        JoinKind? readAs,
        MappedTable? parent,
        RecordPlan? parentRecords,
        IReadOnlyDictionary<string, FileKindPlan> fileKinds)
    {
        var record = table.Document.Record;
        FileKindPlan? fileKind;
        if (readAs is JoinKind.Nested)
        {
            if (IsFolderRecord(parent!))
            {
                Invalid(
                    $"{table.Path}.record.select",
                    $"selects items, but the {parent!.Table.Name} records it is read under are folders, which have none to select; a nested child of a folder record is read from the folders inside it, with 'folders'");
                return null;
            }

            fileKind = (parentRecords as ItemRecords)?.FileKind;
            if (record.File is not null)
            {
                Invalid($"{table.Path}.record", $"names file '{record.File}'; a nested child is read from its parent's records, so its record names none");
            }
        }
        else
        {
            fileKind = OwnFileKind(table, fileKinds);
        }

        // The JSON Schema gives a record without folders a select.
        var select = record.Select ?? throw new InvalidOperationException("The JSON Schema let through a record with neither folders nor a select.");
        if (fileKind is null)
        {
            return null;
        }

        CheckSelector(select, fileKind, $"{table.Path}.record.select");
        return new ItemRecords(fileKind, select);
    }

    /// <summary>
    /// How a child table says it is tied to its parent, which it must; null for a child that does not say,
    /// and for a top-level table, which may not.
    /// </summary>
    private JoinKind? ReadJoin(MappedTable table)
    {
        // The JSON Schema holds `join` to its two values.
        var record = table.Document.Record;
        JoinKind? join = record.Join switch
        {
            null => null,
            Nested => JoinKind.Nested,
            _ => JoinKind.ByKey,
        };

        if (table.Parent is null)
        {
            if (join is not null)
            {
                Invalid(
                    $"{table.Path}.record.join",
                    $"is '{record.Join}', but {table.Table.Name} has no foreign key to another table, so it has no parent to join");
            }

            return null;
        }

        if (join is null)
        {
            Invalid(
                $"{table.Path}.record",
                $"needs a 'join': {table.Table.Name} has a foreign key to {table.Parent}, so it says how it is tied to it, 'nested' or 'by_key'");
        }

        return join;
    }

    /// <summary>The file kind a top-level table or a by-key child is read from on its own: the one its record names.</summary>
    private FileKindPlan? OwnFileKind(MappedTable table, IReadOnlyDictionary<string, FileKindPlan> fileKinds)
    {
        var file = table.Document.Record.File;
        if (file is null)
        {
            Invalid(
                $"{table.Path}.record",
                table.Parent is null
                    ? "needs a 'file': a top-level table is read from one of the extraction file's file kinds"
                    : "needs a 'file': a by_key child is read on its own, from one of the extraction file's file kinds");
            return null;
        }

        if (!fileKinds.TryGetValue(file, out var fileKind))
        {
            Invalid($"{table.Path}.record", $"names file '{file}', which the extraction file's files do not declare (or declare wrongly)");
        }

        return fileKind;
    }

    // A by-key child is attached to the one parent record its key names, so that key must name one record:
    // the parent is a top-level table that repeats once, and the child's foreign key references its primary
    // key. Which column points where is the target schema's foreign key, never the extraction file's.
    private void CheckByKey(MappedTable table, MappedTable parent)
    {
        var path = $"{table.Path}.record.join";
        var name = parent.Table.Name;
        var primaryKey = parent.Table.PrimaryKey;
        if (parent.Parent is not null)
        {
            Fail(ExtractionErrorCodes.Unsupported, path, $"is 'by_key', but {name} is a child table itself; a by_key child joins a top-level table");
        }

        if (parent.Document.Repeats == Accumulate)
        {
            Invalid(path, $"is 'by_key', but {name} repeats accumulate, so a key may name several of its records; a by_key child joins a table that repeats once");
        }

        if (primaryKey.Count == 0)
        {
            Invalid(path, $"is 'by_key', but {name} has no primary key for it to join on");
        }
        else if (table.ParentKeys.Count > 1)
        {
            Fail(
                ExtractionErrorCodes.Unsupported,
                path,
                $"is 'by_key', but {table.Table.Name} has {table.ParentKeys.Count} foreign keys to {name}; a by_key child is joined on one");
        }
        else if (!table.ParentKeys[0].ReferencedFields.Order(StringComparer.Ordinal).SequenceEqual(primaryKey.Order(StringComparer.Ordinal), StringComparer.Ordinal))
        {
            Fail(
                ExtractionErrorCodes.Unsupported,
                path,
                $"is 'by_key', but {table.Table.Name}'s foreign key references {string.Join(", ", table.ParentKeys[0].ReferencedFields)} of {name}, not its primary key ({string.Join(", ", primaryKey)})");
        }
    }

    // A column the target schema requires cannot be left empty, so the file must say where its value is:
    // neither leaving it undecided nor declaring that the source has none will do. A nested child's parent
    // key is required too, but the engine fills it. A by-key child's join key is required whatever the
    // target schema says, since without it the child is attached to no parent.
    private void CheckRequiredColumns(
        SchemaTable table,
        IReadOnlySet<string> exempt,
        IReadOnlySet<string> joinKey,
        Dictionary<string, LineDocument> lines,
        string path)
    {
        foreach (var field in table.Fields.Where(field => (field.Required && !exempt.Contains(field.Name)) || joinKey.Contains(field.Name)))
        {
            var decision = lines.GetValueOrDefault(field.Name)?.Decision;
            if (decision != Mapped)
            {
                var has = decision is null ? "it has none" : $"it has decision '{decision}'";
                var why = field.Required ? "is required by the target schema" : $"is the key {table.Name} is joined to its parent on";
                Fail(
                    ExtractionErrorCodes.RequiredColumnNotMapped,
                    $"{path}.columns.{field.Name}",
                    $"{why}, so it needs a mapped line; {has}");
            }
        }
    }

    /// <summary>One line: nothing for a <c>no_source</c> one, and for a <c>mapped</c> one where it finds its value and its hints.</summary>
    /// <param name="records">Where the table's records are; null when they could not be read.</param>
    /// <param name="depth">The fewest levels below the data directory a folder record of the table sits; null
    /// when its records are not folders, or could not be read.</param>
    private ColumnPlan? ReadLine(
        MappedTable table,
        IReadOnlySet<string> engineFilled,
        string column,
        LineDocument line,
        RecordPlan? records,
        int? depth,
        IReadOnlyDictionary<string, FileKindPlan> fileKinds,
        string path)
    {
        var field = table.Table.Fields.FirstOrDefault(candidate => candidate.Name == column);
        if (field is null)
        {
            Fail(ExtractionErrorCodes.UnknownColumn, path, $"names a column table '{table.Table.Name}' does not have");
            return null;
        }

        // Which record a nested child belongs to is never left to a selector - nor to a no_source line.
        if (engineFilled.Contains(column))
        {
            Fail(ExtractionErrorCodes.EngineFilledColumn, path, $"is filled by the engine from the {table.Parent} record it is read under; leave it out");
            return null;
        }

        if (line.Decision != Mapped)
        {
            return null;
        }

        var source = IsFolderRecord(table)
            ? ReadFolderLine(table, field, line, depth, fileKinds, path)
            : ReadItemLine(table, line, records as ItemRecords, path);

        Regex? match = null;
        if (line.Match is not null)
        {
            try
            {
                match = new Regex(line.Match, RegexOptions.CultureInvariant, MatchTimeout);
            }
            catch (ArgumentException exception)
            {
                Fail(ExtractionErrorCodes.InvalidMatch, $"{path}.match", $"is not a regular expression: {exception.Message}");
                return null;
            }
        }

        if (source is null)
        {
            return null;
        }

        var plan = new ColumnPlan(field, source, line.NullValues ?? [], match);
        CheckNullValues(plan, path);
        return plan;
    }

    /// <summary>
    /// Where a line of an item record finds its value: a <c>select</c> relative to the item. An item has no
    /// folder, and reading a second file inside one would be a join, so nothing else will do.
    /// </summary>
    /// <param name="items">The table's item records; null when they could not be read.</param>
    private SelectInItem? ReadItemLine(MappedTable table, LineDocument line, ItemRecords? items, string path)
    {
        (string Property, string Reason)? refused =
            line.File is not null ? ("file", $"names file '{line.File}', but {table.Table.Name}'s records are items, and reading a second file inside one would be a join")
            : line.FolderName is not null ? ("folder_name", $"reads a folder's name, but {table.Table.Name}'s records are items, which have no folder")
            : line.FileNames is not null ? ("file_names", $"lists a folder's files, but {table.Table.Name}'s records are items, which have no folder")
            : null;
        if (refused is var (property, reason))
        {
            Invalid($"{path}.{property}", reason);
            return null;
        }

        // The JSON Schema gives a mapped line a way to find its value; the one left is a select.
        var select = line.Select ?? throw new InvalidOperationException("The JSON Schema let through a mapped line that finds its value nowhere.");
        if (items is not null)
        {
            CheckSelector(select, items.FileKind, $"{path}.select");
        }

        return new SelectInItem(select);
    }

    /// <summary>
    /// Where a line of a folder record finds its value: its folder's name, a file inside it, or the names of
    /// the files it holds. A folder has no item to select in.
    /// </summary>
    private ValueSource? ReadFolderLine(
        MappedTable table,
        SchemaField field,
        LineDocument line,
        int? depth,
        IReadOnlyDictionary<string, FileKindPlan> fileKinds,
        string path)
    {
        // The JSON Schema lets a line find its value one way, but for a select with a file.
        if (line.FolderName is { } level)
        {
            // The data directory is the host's, so its own name - or any above it - is never the source's.
            if (depth <= level)
            {
                Invalid(
                    $"{path}.folder_name",
                    $"is {level}, but some {table.Table.Name} folders sit {depth} level(s) below the data directory, so the folder {level} above them is not inside it");
            }

            return new FolderName(level);
        }

        if (line.FileNames is { } names)
        {
            // A list of file names in one value would be a pick among them.
            if (field.Type is not FieldType.List)
            {
                Invalid($"{path}.file_names", $"lists file names, which only a list column holds, but {field.Name} is a {field.Type.ToString().ToLowerInvariant()}");
            }

            var globs = names.Select((glob, index) => ReadGlob(glob, $"{path}.file_names[{index}]", folders: false, nested: false)).ToList();
            return globs.Any(glob => glob is null) || field.Type is not FieldType.List ? null : new FileNames([.. globs.OfType<PathGlob>()]);
        }

        if (line.File is null)
        {
            Invalid(
                $"{path}.select",
                $"selects in a {table.Table.Name} record, but its records are folders, which have nothing to select in; a line of a folder record reads a file inside it with 'file', its name with 'folder_name', or its files with 'file_names'");
            return null;
        }

        if (!fileKinds.TryGetValue(line.File, out var fileKind))
        {
            Invalid(path, $"names file '{line.File}', which the extraction file's files do not declare (or declare wrongly)");
            return null;
        }

        if (line.Select is null)
        {
            Invalid(path, $"reads file '{line.File}' with the xml reader, which needs a 'select'");
            return null;
        }

        CheckSelector(line.Select, fileKind, $"{path}.select");
        return new SelectInFile(fileKind, line.Select);
    }

    // A null value is a placeholder for "no value", so it must not be something the line would otherwise
    // read as a value - that would empty a real value, which no extraction file may do. Only a type that
    // tells a value from a placeholder can be held to it: any text is a value of a plain string or a list
    // item, so their null values are the reviewer's call.
    private void CheckNullValues(ColumnPlan column, string path)
    {
        if (column.Field.Type is FieldType.List || column.Field is { Type: FieldType.String, Categories.Count: 0 })
        {
            return;
        }

        var withoutNullValues = column with { NullValues = [] };
        foreach (var nullValue in column.NullValues)
        {
            var read = ValueDecoder.Decode(withoutNullValues, [nullValue]);
            if (!read.IsError && read.Value is not null)
            {
                Fail(
                    ExtractionErrorCodes.HintDoesNotFit,
                    $"{path}.null_values",
                    $"holds '{nullValue}', which the line would otherwise read as a value of the column; a null value must be a placeholder the column cannot hold");
            }
        }
    }

    // An XPath is checked by evaluating it against an empty element: that compiles it and resolves its
    // prefixes against the file kind's namespaces, without reading any data.
    private void CheckSelector(string xpath, FileKindPlan fileKind, string path)
    {
        try
        {
            new XElement("probe").XPathEvaluate(xpath, fileKind.Namespaces);
        }
        catch (XPathException exception)
        {
            Fail(ExtractionErrorCodes.InvalidSelector, path, $"is not an XPath the xml reader can run: {exception.Message}");
        }
    }

    private void Invalid(string path, string reason) => Fail(ExtractionErrorCodes.Invalid, path, reason);

    private void Fail(string code, string path, string reason) =>
        _errors.Add(Error.Validation(code, $"{path} {reason}"));

    // The file as JSON, once its JSON Schema has held it to its shape: what the schema requires is never
    // null. `format_version` has been read already, and `about` is not read: it is for reviewers.
    private sealed record FileDocument(
        string Source,
        string Schema,
        Dictionary<string, FileKindDocument> Files,
        Dictionary<string, TableDocument> Tables);

    private sealed record FileKindDocument(string Reader, string Name, string? Order, Dictionary<string, string>? Namespaces);

    private sealed record TableDocument(RecordDocument Record, string? Repeats, Dictionary<string, LineDocument> Columns);

    private sealed record RecordDocument(string? Join, string? File, string? Select, List<string>? Folders);

    private sealed record LineDocument(
        string Decision,
        string? Select,
        string? File,
        int? FolderName,
        List<string>? FileNames,
        List<string>? NullValues,
        string? Match);

    /// <summary>A table the file maps, before it is read.</summary>
    /// <param name="Parent">The table it is a child of, named by its foreign keys; null for a top-level table.</param>
    /// <param name="ParentKeys">Its foreign keys to <paramref name="Parent"/>.</param>
    private sealed record MappedTable(
        SchemaTable Table,
        TableDocument Document,
        string Path,
        string? Parent,
        IReadOnlyList<SchemaForeignKey> ParentKeys);
}
