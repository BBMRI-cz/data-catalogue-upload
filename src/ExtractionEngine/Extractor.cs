using ErrorOr;
using ExtractionEngine.Decoding;
using ExtractionEngine.Files;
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
    /// extraction file cannot be used, an input's directory is missing, or no data file matches an input.
    /// Every input is found before any data file is read, so such an error means nothing was read.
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

        var dataFiles = new Dictionary<InputPlan, IReadOnlyList<DataFile>>();
        foreach (var input in plan.Value.Inputs)
        {
            var found = DataFiles.Find(dataDirectory, input);
            if (found.IsError)
            {
                return found.Errors;
            }

            dataFiles[input] = found.Value;
        }

        var records = new List<ExtractedRecord>();
        var errors = new List<RecordError>();
        var coverage = new Dictionary<string, ColumnCoverage>(StringComparer.Ordinal);
        foreach (var table in plan.Value.Tables)
        {
            var reads = new List<TopLevelRead>();
            foreach (var dataFile in dataFiles[table.Input])
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = XmlRecordReader.Read(dataFile.Path, table);
                if (read.IsError)
                {
                    reads.Add(new TopLevelRead(dataFile.Name, null, null, new RecordError(dataFile.Name, null, read.FirstError.Description)));
                    continue;
                }

                reads.AddRange(read.Value.Select(raw => Assemble(dataFile, raw, coverage)));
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
    /// Decodes a top-level record and every record read under it. A value that does not decode fails the
    /// whole top-level record: it is reported once, naming every column that failed, and none of its
    /// values - nor any of the records under it - is returned. Its key is kept either way, so a copy that
    /// failed still counts as a copy (<see cref="OnceCheck"/>).
    /// </summary>
    private static TopLevelRead Assemble(DataFile dataFile, RawRecord raw, Dictionary<string, ColumnCoverage> coverage)
    {
        var failures = new List<(string Column, string Reason)>();
        var record = Decode(dataFile, raw, null, failures, coverage);
        var key = Key(raw.Table.Table, record.Values, failures);

        return failures switch
        {
            [] => new TopLevelRead(dataFile.Name, key, record, null),
            [var (column, reason)] => new TopLevelRead(dataFile.Name, key, null, new RecordError(dataFile.Name, column, reason)),
            _ => new TopLevelRead(
                dataFile.Name,
                key,
                null,
                new RecordError(dataFile.Name, null, string.Join("; ", failures.Select(failure => $"{failure.Column}: {failure.Reason}")))),
        };
    }

    /// <summary>
    /// A top-level record's primary key values; null when the table has none, or a column of it is empty or
    /// failed to decode (a top-level record's failures name its columns bare).
    /// </summary>
    private static List<object>? Key(SchemaTable table, IReadOnlyDictionary<string, object?> values, List<(string Column, string Reason)> failures)
    {
        if (table.PrimaryKey.Count == 0 || table.PrimaryKey.Any(column => failures.Any(failure => failure.Column == column)))
        {
            return null;
        }

        var key = table.PrimaryKey.Select(column => values[column]).ToList();
        return key.Any(IsEmpty) ? null : [.. key.OfType<object>()];
    }

    /// <summary>
    /// Decodes every mapped column of one record, fills its parent keys from
    /// <paramref name="parentValues"/> - the values of the record it was read under, null for a top-level
    /// record - then decodes the records read under it; each value that fails is added to
    /// <paramref name="failures"/>. Each record counts in its table's coverage, with every column it found a
    /// value for - a value that does not decode too, since the source had something there.
    /// </summary>
    private static ExtractedRecord Decode(
        DataFile dataFile,
        RawRecord raw,
        IReadOnlyDictionary<string, object?>? parentValues,
        List<(string Column, string Reason)> failures,
        Dictionary<string, ColumnCoverage> coverage)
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
                var name = parentValues is null ? column.Field.Name : $"{table.Table.Name}.{column.Field.Name}";
                failures.Add((name, decoded.FirstError.Description));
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

        if (parentValues is not null)
        {
            FillParentKeys(values, table.ParentKeys, parentValues);
        }

        var children = raw.Children.Select(child => Decode(dataFile, child, values, failures, coverage)).ToList();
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
