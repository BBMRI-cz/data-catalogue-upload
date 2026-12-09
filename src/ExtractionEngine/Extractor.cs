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
    /// extraction file cannot be used, a file kind's directory is missing, or no data file matches a file
    /// kind. Every file kind is found before any data file is read, so such an error means nothing was read.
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

        var dataFiles = new Dictionary<FileKindPlan, IReadOnlyList<DataFile>>();
        foreach (var fileKind in plan.Value.FileKinds)
        {
            var found = DataFiles.Find(dataDirectory, fileKind);
            if (found.IsError)
            {
                return found.Errors;
            }

            dataFiles[fileKind] = found.Value;
        }

        var records = new List<ExtractedRecord>();
        var errors = new List<RecordError>();
        var coverage = new Dictionary<string, ColumnCoverage>(StringComparer.Ordinal);
        foreach (var table in plan.Value.Tables)
        {
            var byKey = ReadByKeyChildren(table, dataFiles, coverage, cancellationToken);
            var reads = new List<TopLevelRead>();
            foreach (var dataFile in dataFiles[table.FileKind])
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = XmlRecordReader.Read(dataFile.Path, table);
                if (read.IsError)
                {
                    reads.Add(new TopLevelRead(dataFile.Name, null, null, new RecordError(dataFile.Name, null, read.FirstError.Description)));
                    continue;
                }

                reads.AddRange(read.Value.Select(raw => Assemble(dataFile, raw, coverage, byKey)));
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
    /// Reads and decodes every by-key child of a top-level table - each on its own, from its own data
    /// files, with what is nested under it - before the table's own records, which they are attached under.
    /// </summary>
    private static ByKeyChildren ReadByKeyChildren(
        TablePlan table,
        Dictionary<FileKindPlan, IReadOnlyList<DataFile>> dataFiles,
        Dictionary<string, ColumnCoverage> coverage,
        CancellationToken cancellationToken)
    {
        var children = new ByKeyChildren(table);
        foreach (var child in table.Children.Where(child => child.Join is JoinKind.ByKey))
        {
            foreach (var dataFile in dataFiles[child.FileKind])
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = XmlRecordReader.Read(dataFile.Path, child);
                if (read.IsError)
                {
                    children.AddUnreadable(new RecordError(dataFile.Name, null, read.FirstError.Description));
                    continue;
                }

                foreach (var raw in read.Value)
                {
                    var failures = new List<Failure>();
                    var record = Decode(dataFile, raw, parentValues: null, failures, coverage, byKey: null);
                    children.Add(child, dataFile, record, failures);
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
    private static TopLevelRead Assemble(DataFile dataFile, RawRecord raw, Dictionary<string, ColumnCoverage> coverage, ByKeyChildren byKey)
    {
        var failures = new List<Failure>();
        var record = Decode(dataFile, raw, parentValues: null, failures, coverage, byKey);
        var key = Key(raw.Table.Table, record.Values, failures);

        return failures.Count == 0
            ? new TopLevelRead(dataFile.Name, key, record, null)
            : new TopLevelRead(dataFile.Name, key, null, Failure.ToError(dataFile.Name, failures));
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
    /// <paramref name="failures"/>. Each record counts in its table's coverage, with every column it found a
    /// value for - a value that does not decode too, since the source had something there.
    /// </summary>
    /// <param name="byKey">A top-level record's by-key children; null for any other record, which has none.</param>
    private static ExtractedRecord Decode(
        DataFile dataFile,
        RawRecord raw,
        IReadOnlyDictionary<string, object?>? parentValues,
        List<Failure> failures,
        Dictionary<string, ColumnCoverage> coverage,
        ByKeyChildren? byKey)
    {
        var table = raw.Table;
        if (!coverage.TryGetValue(table.Table.Name, out var tableCoverage))
        {
            tableCoverage = new ColumnCoverage();
            coverage.Add(table.Table.Name, tableCoverage);
        }

        tableCoverage.Records++;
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
                tableCoverage.Found.Add(column.Field.Name);
            }
            else
            {
                values[column.Field.Name] = decoded.Value;
                if (!IsEmpty(decoded.Value))
                {
                    tableCoverage.Found.Add(column.Field.Name);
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
                : raw.Children.Where(read => ReferenceEquals(read.Table, child)).Select(read => Decode(dataFile, read, values, failures, coverage, byKey: null)));
        }

        return new ExtractedRecord(table.Table.Name, dataFile.Name, values, children);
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

    /// <summary>What one table's records found: how many it read, and which mapped columns any of them had a value for.</summary>
    private sealed class ColumnCoverage
    {
        public int Records { get; set; }

        public HashSet<string> Found { get; } = new(StringComparer.Ordinal);
    }
}
