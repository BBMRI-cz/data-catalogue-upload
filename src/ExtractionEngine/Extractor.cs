using ErrorOr;
using ExtractionEngine.Decoding;
using ExtractionEngine.Files;
using ExtractionEngine.Reading;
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
        var tallies = new Dictionary<string, ColumnTally>(StringComparer.Ordinal);
        foreach (var table in plan.Value.Tables)
        {
            foreach (var dataFile in dataFiles[table.Input])
            {
                cancellationToken.ThrowIfCancellationRequested();

                var read = XmlRecordReader.Read(dataFile.Path, table);
                if (read.IsError)
                {
                    errors.Add(new RecordError(dataFile.Name, null, read.FirstError.Description));
                    continue;
                }

                foreach (var raw in read.Value)
                {
                    var record = Assemble(dataFile, raw, errors, tallies);
                    if (record is not null)
                    {
                        records.Add(record);
                    }
                }
            }
        }

        // Every table read, top-level or child, in the target schema's order.
        var tablesRead = WithChildren(plan.Value.Tables).ToDictionary(table => table.Table.Name, StringComparer.Ordinal);
        var foundNothing = schema.Tables
            .Where(table => tablesRead.ContainsKey(table.Name))
            .SelectMany(table => FoundNothing(tablesRead[table.Name], tallies));
        return new ExtractionResult(plan.Value.Source, file.Sha256, records, errors, new GapList(plan.Value.Undecided, [.. foundNothing]));
    }

    private static IEnumerable<TablePlan> WithChildren(IEnumerable<TablePlan> tables) =>
        tables.SelectMany(table => WithChildren(table.Children).Prepend(table));

    /// <summary>
    /// The table's mapped lines, in the target schema's order, that no record it read found a value for:
    /// every one of those records left them empty. A child table's records are all those read under any of
    /// its parents. None when it read no records.
    /// </summary>
    private static IEnumerable<EmptyColumn> FoundNothing(TablePlan table, Dictionary<string, ColumnTally> tallies) =>
        !tallies.TryGetValue(table.Table.Name, out var tally)
            ? []
            : table.Table.Fields
                .Where(field => !tally.Found.Contains(field.Name) && table.Columns.Any(column => column.Field.Name == field.Name))
                .Select(field => new EmptyColumn(GapList.Column(table.Table.Name, field.Name), tally.Records, Empty: tally.Records));

    /// <summary>
    /// Decodes a top-level record and every record read under it. A value that does not decode fails the
    /// whole top-level record: it is reported once, naming every column that failed, and none of its
    /// values - nor any of the records under it - is returned.
    /// </summary>
    private static ExtractedRecord? Assemble(DataFile dataFile, RawRecord raw, List<RecordError> errors, Dictionary<string, ColumnTally> tallies)
    {
        var failures = new List<(string Column, string Reason)>();
        var record = Decode(dataFile, raw, null, failures, tallies);

        switch (failures)
        {
            case []:
                return record;
            case [var (column, reason)]:
                errors.Add(new RecordError(dataFile.Name, column, reason));
                return null;
            default:
                errors.Add(new RecordError(dataFile.Name, null, string.Join("; ", failures.Select(failure => $"{failure.Column}: {failure.Reason}"))));
                return null;
        }
    }

    /// <summary>
    /// Decodes every mapped column of one record, fills its parent keys from
    /// <paramref name="parentValues"/> - the values of the record it was read under, null for a top-level
    /// record - then decodes the records read under it; each value that fails is added to
    /// <paramref name="failures"/>. Each record counts in its table's tally, with every column it found a
    /// value for - a value that does not decode too, since the source had something there.
    /// </summary>
    private static ExtractedRecord Decode(
        DataFile dataFile,
        RawRecord raw,
        IReadOnlyDictionary<string, object?>? parentValues,
        List<(string Column, string Reason)> failures,
        Dictionary<string, ColumnTally> tallies)
    {
        var table = raw.Table;
        if (!tallies.TryGetValue(table.Table.Name, out var tally))
        {
            tally = new ColumnTally();
            tallies.Add(table.Table.Name, tally);
        }

        tally.Records++;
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
                tally.Found.Add(column.Field.Name);
            }
            else
            {
                values[column.Field.Name] = decoded.Value;
                if (!IsEmpty(decoded.Value))
                {
                    tally.Found.Add(column.Field.Name);
                }
            }
        }

        if (parentValues is not null)
        {
            FillParentKeys(values, table.ParentKeys, parentValues);
        }

        var children = raw.Children.Select(child => Decode(dataFile, child, values, failures, tallies)).ToList();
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
    private sealed class ColumnTally
    {
        public int Records { get; set; }

        public HashSet<string> Found { get; } = new(StringComparer.Ordinal);
    }
}
