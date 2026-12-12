using ErrorOr;
using ExtractionEngine.Decoding;
using ExtractionEngine.Files;
using ExtractionEngine.Joins;
using ExtractionEngine.Keys;
using ExtractionEngine.Reading;
using ExtractionEngine.Repeats;
using ExtractionEngine.Schema;

namespace ExtractionEngine;

/// <summary>
/// The engine's one entry point: reads a source's data files the way an extraction file says, against
/// the target schema an API publishes, and hands back plain records for the API to bind into its own
/// aggregates.
/// </summary>
public static class Extractor
{
    /// <summary>
    /// Runs <paramref name="file"/> over the data files under <paramref name="dataDirectory"/>.
    /// </summary>
    /// <returns>
    /// The records and the per-record errors; or an error when the extraction cannot run at all - the
    /// extraction file cannot be used, a file kind's directory is missing, no data file matches a file kind
    /// a table reads its items from, or no folder matches a glob of a table read on its own from folders - a
    /// top-level table or a by-key child. Every one is found before anything is read, so such an error means
    /// nothing was read.
    /// </returns>
    public static ErrorOr<ExtractionResult> Extract(
        ExtractionFile file,
        TargetSchema schema,
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(dataDirectory);

        var plan = ExtractionFileParser.Parse(file.Text, schema);
        if (plan.IsError)
        {
            return plan.Errors;
        }

        var located = Find(plan.Value.Tables, dataDirectory);
        if (located.IsError)
        {
            return located.Errors;
        }

        var places = located.Value;
        var records = new List<ExtractedRecord>();
        var errors = new List<RecordError>();
        var coverage = new Dictionary<string, ColumnCoverage>(StringComparer.Ordinal);
        foreach (var table in plan.Value.Tables)
        {
            var byKey = ReadByKeyChildren(table, places, dataDirectory, coverage, cancellationToken);
            var reads = new List<TopLevelRead>();
            foreach (var (place, read) in ReadOnItsOwn(table, places, dataDirectory, cancellationToken))
            {
                reads.Add(read.IsError
                    ? new TopLevelRead(place, null, null, new RecordError(place, null, read.FirstError.Description))
                    : Assemble(place, read.Value, coverage, byKey));
            }

            foreach (var read in table.Repeats is RepeatStrategy.Accumulate ? reads : OnceCheck.Apply(table.Table, reads))
            {
                if (read.Record is not null)
                {
                    records.Add(read.Record);
                }
                else
                {
                    errors.Add(read.Error!);
                }
            }

            errors.AddRange(byKey.Errors());
        }

        // Every table read, top-level or child, in the target schema's order.
        var tablesRead = WithChildren(plan.Value.Tables).ToDictionary(table => table.Table.Name, StringComparer.Ordinal);
        var foundNothing = schema.Tables
            .Where(table => tablesRead.ContainsKey(table.Name))
            .SelectMany(table => FoundNothing(tablesRead[table.Name], coverage));
        return new ExtractionResult(
            plan.Value.Source,
            file.Sha256,
            records,
            errors,
            new GapList(plan.Value.Undecided, [.. foundNothing]),
            plan.Value.Tables.ToDictionary(table => table.Table.Name, table => table.Repeats ?? RepeatStrategy.Once, StringComparer.Ordinal));
    }

    /// <summary>
    /// What each table read on its own - a top-level table, or a by-key child - reads its records from: the
    /// data files of its file kind, or the folders its globs find in the data directory. An error when one is
    /// not there: a missing directory, a file kind no data file matches, or a glob no folder matches - the
    /// extraction would otherwise look like a successful read of nothing.
    /// </summary>
    private static ErrorOr<Places> Find(IEnumerable<TablePlan> tables, string dataDirectory)
    {
        var places = new Places();
        foreach (var table in WithChildren(tables).Where(table => table.Join is not JoinKind.Nested))
        {
            switch (table.Records)
            {
                case ItemRecords items when !places.DataFiles.ContainsKey(items.FileKind):
                    var dataFiles = DataFiles.Find(dataDirectory, items.FileKind);
                    if (dataFiles.IsError)
                    {
                        return dataFiles.Errors;
                    }

                    places.DataFiles.Add(items.FileKind, dataFiles.Value);
                    break;

                case FolderRecords folders:
                    var path = $"tables.{table.Table.Name}.record.folders";
                    if (!Directory.Exists(dataDirectory))
                    {
                        return Error.Failure(ExtractionErrorCodes.DirectoryMissing, $"{path}: directory not found: {dataDirectory}");
                    }

                    // Each glob is a shape the source's folders take, so one that finds none is as wrong as the lot.
                    var byGlob = folders.Globs.Select(glob => (Glob: glob, Paths: FolderTree.Folders(dataDirectory, glob).ToList())).ToList();
                    if (byGlob.FirstOrDefault(glob => glob.Paths.Count == 0) is { Glob: { } empty })
                    {
                        return Error.Failure(ExtractionErrorCodes.NoFolders, $"{path}: no folder matches '{empty.Text}' in {dataDirectory}");
                    }

                    places.Folders.Add(table, FolderTree.Named(dataDirectory, byGlob.SelectMany(glob => glob.Paths)));
                    break;
            }
        }

        return places;
    }

    /// <summary>
    /// Each record a table read on its own holds, with where it was read - its data file or its folder,
    /// relative to the data directory - or, for a data file that does not parse, the error it fails with.
    /// </summary>
    private static IEnumerable<(string Place, ErrorOr<RawRecord> Read)> ReadOnItsOwn(
        TablePlan table,
        Places places,
        string dataDirectory,
        CancellationToken cancellationToken)
    {
        if (table.Records is FolderRecords)
        {
            foreach (var folder in places.Folders[table])
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return (folder.Name, FolderRecordReader.Read(dataDirectory, folder, table));
            }

            yield break;
        }

        foreach (var dataFile in places.DataFiles[((ItemRecords)table.Records).FileKind])
        {
            cancellationToken.ThrowIfCancellationRequested();

            var read = XmlRecordReader.Read(dataFile.Path, table);
            if (read.IsError)
            {
                yield return (dataFile.Name, read.Errors);
                continue;
            }

            foreach (var raw in read.Value)
            {
                yield return (dataFile.Name, raw);
            }
        }
    }

    /// <summary>
    /// Reads and decodes every by-key child of a top-level table - each on its own, from its own data
    /// files or folders, with what is nested under it - before the table's own records, which they are
    /// attached under.
    /// </summary>
    private static ByKeyChildren ReadByKeyChildren(
        TablePlan table,
        Places places,
        string dataDirectory,
        Dictionary<string, ColumnCoverage> coverage,
        CancellationToken cancellationToken)
    {
        var children = new ByKeyChildren(table);
        foreach (var child in table.Children.Where(child => child.Join is JoinKind.ByKey))
        {
            foreach (var (place, read) in ReadOnItsOwn(child, places, dataDirectory, cancellationToken))
            {
                if (read.IsError)
                {
                    children.AddUnreadable(new RecordError(place, null, read.FirstError.Description));
                    continue;
                }

                var failures = new List<Failure>();
                var record = Decode(place, read.Value, parentValues: null, failures, coverage, byKey: null);
                if (record is not null)
                {
                    children.Add(child, place, record, failures);
                }
            }
        }

        return children;
    }

    private static IEnumerable<TablePlan> WithChildren(IEnumerable<TablePlan> tables) =>
        tables.SelectMany(table => WithChildren(table.Children).Prepend(table));

    /// <summary>
    /// The table's mapped lines, in the target schema's order, that no record it read found a value for:
    /// every one of those records left them empty. A child table's records are all those read under any of
    /// its parents. None when it read no records.
    /// </summary>
    private static IEnumerable<EmptyColumn> FoundNothing(TablePlan table, Dictionary<string, ColumnCoverage> coverage) =>
        !coverage.TryGetValue(table.Table.Name, out var tableCoverage)
            ? []
            : table.Table.Fields
                .Where(field => !tableCoverage.Found.Contains(field.Name) && table.Columns.Any(column => column.Field.Name == field.Name))
                .Select(field => new EmptyColumn(GapList.Column(table.Table.Name, field.Name), tableCoverage.Records, Empty: tableCoverage.Records));

    /// <summary>
    /// Decodes a top-level record and every record under it - read under it, or attached by key. A value
    /// that does not decode fails the whole top-level record: it is reported once, naming every column
    /// that failed, and none of its values - nor any of the records under it - is returned. Its key is kept
    /// either way, so a copy that failed still counts as a copy (<see cref="OnceCheck"/>).
    /// </summary>
    private static TopLevelRead Assemble(string place, RawRecord raw, Dictionary<string, ColumnCoverage> coverage, ByKeyChildren byKey)
    {
        var failures = new List<Failure>();
        var record = Decode(place, raw, parentValues: null, failures, coverage, byKey)
            ?? throw new InvalidOperationException("A top-level record was taken for a one-to-one child.");
        var key = Key(raw.Table.Table, record.Values, failures);

        return failures.Count == 0
            ? new TopLevelRead(place, key, record, null)
            : new TopLevelRead(place, key, null, Failure.ToError(place, failures));
    }

    /// <summary>
    /// A top-level record's primary key values; null when the table has none, or a column of it is empty or
    /// failed to decode (a top-level record's failures name its columns bare).
    /// </summary>
    private static IReadOnlyList<object>? Key(SchemaTable table, IReadOnlyDictionary<string, object?> values, List<Failure> failures)
    {
        if (table.PrimaryKey.Count == 0 || table.PrimaryKey.Any(column => failures.Any(failure => failure.Column == column)))
        {
            return null;
        }

        return RecordKey.Of(table.PrimaryKey.Select(column => values[column]));
    }

    /// <summary>
    /// Decodes every mapped column of one record, fills a nested record's parent keys from
    /// <paramref name="parentValues"/> - the values of the record it was read under - then decodes the
    /// records read under it, and attaches its by-key children from <paramref name="byKey"/>, table by
    /// table in the order the extraction file lists them. Each value that fails is added to
    /// <paramref name="failures"/>. Each record it returns counts in its table's coverage, with every column it
    /// found a value for - a value that does not decode too, since the source had something there.
    /// </summary>
    /// <param name="place">Where the record was read - its data file, or its folder - or, for a nested
    /// record, where the record it was read under was.</param>
    /// <param name="byKey">A top-level record's by-key children; null for any other record, which has none.</param>
    /// <returns>The record; or null for a one-to-one child that found nothing, nor has any record under it
    /// that did, which is no record at all and is not counted.</returns>
    private static ExtractedRecord? Decode(
        string place,
        RawRecord raw,
        IReadOnlyDictionary<string, object?>? parentValues,
        List<Failure> failures,
        Dictionary<string, ColumnCoverage> coverage,
        ByKeyChildren? byKey)
    {
        var table = raw.Table;
        var found = new HashSet<string>(StringComparer.Ordinal);
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in table.Table.Fields)
        {
            values[field.Name] = field.Type is FieldType.List ? Array.Empty<string>() : null;
        }

        foreach (var column in table.Columns)
        {
            var decoded = ValueDecoder.Decode(column, raw.Values[column.Field.Name]);
            if (decoded.IsError)
            {
                // A child record's column is named with its table, so it is never taken for the top-level record's.
                var name = table.Join is null ? column.Field.Name : $"{table.Table.Name}.{column.Field.Name}";
                failures.Add(new Failure(name, decoded.FirstError.Description));
                found.Add(column.Field.Name);
            }
            else
            {
                values[column.Field.Name] = decoded.Value;
                if (!IsEmpty(decoded.Value))
                {
                    found.Add(column.Field.Name);
                }
            }
        }

        if (table.Join is JoinKind.Nested)
        {
            FillParentKeys(values, table.ParentKeys, parentValues!);
        }

        var children = new List<ExtractedRecord>();
        foreach (var child in table.Children)
        {
            children.AddRange(child.Join is JoinKind.ByKey
                ? (byKey ?? throw new InvalidOperationException("The load checks let through a by-key child of a table that is not top-level."))
                    .Attach(child, values, failures)
                : raw.Children.Where(read => ReferenceEquals(read.Table, child))
                    .Select(read => Decode(place, read, values, failures, coverage, byKey: null))
                    .OfType<ExtractedRecord>());
        }

        // The keys the engine filled are the parent's, so a one-to-one child that found nothing of its own -
        // a value that does not decode counts as found - holds nothing: absence stays an absent record. A
        // one-to-many child is a record whatever it found.
        if (table.OneToOne && found.Count == 0 && children.Count == 0)
        {
            return null;
        }

        if (!coverage.TryGetValue(table.Table.Name, out var tableCoverage))
        {
            tableCoverage = new ColumnCoverage();
            coverage.Add(table.Table.Name, tableCoverage);
        }

        tableCoverage.Records++;
        tableCoverage.Found.UnionWith(found);
        return new ExtractedRecord(table.Table.Name, raw.Folder?.Name ?? place, values, children);
    }

    private static bool IsEmpty(object? value) => value switch
    {
        null => true,
        IReadOnlyList<string> list => list.Count == 0,
        _ => false,
    };

    /// <summary>
    /// Fills a child record's parent keys with the values they reference in the record it was read under.
    /// </summary>
    private static void FillParentKeys(
        Dictionary<string, object?> values,
        IReadOnlyList<SchemaForeignKey> parentKeys,
        IReadOnlyDictionary<string, object?> parentValues)
    {
        foreach (var key in parentKeys)
        {
            for (var i = 0; i < key.Fields.Count; i++)
            {
                values[key.Fields[i]] = parentValues[key.ReferencedFields[i]];
            }
        }
    }

    /// <summary>
    /// Where the tables read on their own read their records from: the data files of each file kind a table
    /// reads items from, and the folders of each table read from folders.
    /// </summary>
    private sealed class Places
    {
        public Dictionary<FileKindPlan, IReadOnlyList<DataFile>> DataFiles { get; } = new(ReferenceEqualityComparer.Instance);

        public Dictionary<TablePlan, List<Folder>> Folders { get; } = new(ReferenceEqualityComparer.Instance);
    }

    /// <summary>What one table's records found: how many it read, and which mapped columns any of them had a value for.</summary>
    private sealed class ColumnCoverage
    {
        public int Records { get; set; }

        public HashSet<string> Found { get; } = new(StringComparer.Ordinal);
    }
}
