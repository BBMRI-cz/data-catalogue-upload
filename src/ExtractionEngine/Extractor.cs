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
        var foundNothing = new List<EmptyColumn>();
        foreach (var table in plan.Value.Tables)
        {
            var tableRecords = 0;
            var found = new HashSet<string>(StringComparer.Ordinal);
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
                    tableRecords++;
                    var record = Assemble(table, dataFile, raw, errors, found);
                    if (record is not null)
                    {
                        records.Add(record);
                    }
                }
            }

            foundNothing.AddRange(FoundNothing(table, tableRecords, found));
        }

        return new ExtractionResult(plan.Value.Source, file.Sha256, records, errors, new GapList(plan.Value.Undecided, foundNothing));
    }

    /// <summary>
    /// The table's mapped lines, in the target schema's order, that are not in <paramref name="found"/>:
    /// every record the table read left them empty. None when it read no records.
    /// </summary>
    private static IEnumerable<EmptyColumn> FoundNothing(TablePlan table, int records, HashSet<string> found) =>
        records == 0
            ? []
            : table.Table.Fields
                .Where(field => !found.Contains(field.Name) && table.Columns.Any(column => column.Field.Name == field.Name))
                .Select(field => new EmptyColumn(GapList.Column(table.Table.Name, field.Name), records, Empty: records));

    /// <summary>
    /// Decodes every mapped column of one record, adding to <paramref name="found"/> each column it found a
    /// value for. A value that does not decode fails the whole record: it is reported once, naming every
    /// column that failed, and none of its values is returned - but the source had a value there, so the
    /// column counts as found.
    /// </summary>
    private static ExtractedRecord? Assemble(
        TablePlan table,
        DataFile dataFile,
        RawRecord raw,
        List<RecordError> errors,
        HashSet<string> found)
    {
        var values = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var field in table.Table.Fields)
        {
            values[field.Name] = field.Type is FieldType.List ? Array.Empty<string>() : null;
        }

        var failures = new List<(string Column, string Reason)>();
        foreach (var column in table.Columns)
        {
            var decoded = ValueDecoder.Decode(column, raw.Values[column.Field.Name]);
            if (decoded.IsError)
            {
                failures.Add((column.Field.Name, decoded.FirstError.Description));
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

        switch (failures)
        {
            case []:
                return new ExtractedRecord(table.Table.Name, dataFile.Name, values, []);
            case [var (column, reason)]:
                errors.Add(new RecordError(dataFile.Name, column, reason));
                return null;
            default:
                errors.Add(new RecordError(dataFile.Name, null, string.Join("; ", failures.Select(failure => $"{failure.Column}: {failure.Reason}"))));
                return null;
        }
    }

    private static bool IsEmpty(object? value) => value switch
    {
        null => true,
        IReadOnlyList<string> list => list.Count == 0,
        _ => false,
    };
}
