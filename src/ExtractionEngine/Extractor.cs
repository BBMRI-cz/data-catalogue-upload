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
                    var record = Assemble(table, dataFile, raw, errors);
                    if (record is not null)
                    {
                        records.Add(record);
                    }
                }
            }
        }

        return new ExtractionResult(plan.Value.Source, file.Sha256, records, errors);
    }

    /// <summary>
    /// Decodes every mapped column of one record. A value that does not decode fails the whole record:
    /// it is reported once, naming every column that failed, and none of its values is returned.
    /// </summary>
    private static ExtractedRecord? Assemble(TablePlan table, DataFile dataFile, RawRecord raw, List<RecordError> errors)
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
            }
            else
            {
                values[column.Field.Name] = decoded.Value;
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
}
