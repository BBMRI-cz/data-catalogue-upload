using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Domain.Patients;
using ErrorOr;
using ExtractionEngine;
using ExtractionEngine.Schema;

namespace BiobankApi.Infrastructure.Extraction;

/// <summary>
/// The engine-backed export source (<c>BIOBANK_SOURCE=extraction</c>): the extraction engine reads the
/// exports the way the extraction file says, against biobank_api's target schema, and each
/// <c>patient</c> record is bound by <see cref="PatientRecordBinder"/>. The extraction file is loaded
/// once per ingest, through the file port; one that cannot be had or used fails the ingest before any
/// export is read, as a missing export directory does.
/// </summary>
/// <remarks>
/// It reads the patient header so far. Samples and specimens, and a patient recurring across weekly
/// files, are not read yet: each record is one patient, as the export it came from has it.
/// </remarks>
internal sealed class ExtractionPatientSource : IPatientExportSource
{
    private readonly IExtractionFileProvider _extractionFile;
    private readonly TargetSchema _schema;
    private readonly string _exportPath;

    public ExtractionPatientSource(IExtractionFileProvider extractionFile, TargetSchema schema, string exportPath)
    {
        _extractionFile = extractionFile;
        _schema = schema;
        _exportPath = exportPath;
    }

    public string Name => $"extraction:{_exportPath}";

    public ErrorOr<ExportParseResult> ParsePatients()
    {
        var file = _extractionFile.Load();
        if (file.IsError)
        {
            return file.Errors;
        }

        var extracted = Extractor.Extract(file.Value, _schema, _exportPath, CancellationToken.None);
        if (extracted.IsError)
        {
            return extracted.Errors;
        }

        var errors = extracted.Value.Errors
            .Select(error => new ExportParseError(Name, error.DataFile, error.Column is null ? error.Reason : $"{error.Column}: {error.Reason}"))
            .ToList();

        var patients = new List<PatientAggregate>();
        foreach (var record in extracted.Value.Records.Where(record => record.Table == PatientRecordBinder.Table))
        {
            var patient = PatientRecordBinder.Bind(record);
            if (patient.IsError)
            {
                errors.Add(new ExportParseError(Name, record.DataFile, string.Join("; ", patient.Errors.Select(error => error.Description))));
            }
            else
            {
                patients.Add(patient.Value);
            }
        }

        // In file order, as the XML reader reports them, whichever step failed.
        return new ExportParseResult(
            patients,
            [.. errors.OrderBy(error => error.Reference, StringComparer.Ordinal)],
            Report(extracted.Value));
    }

    private static ExtractionReport Report(ExtractionResult extracted) => new(
        extracted.FileHash,
        extracted.Source,
        new ExtractionGaps(
            extracted.Gaps.Undecided,
            [.. extracted.Gaps.FoundNothing.Select(gap => new ExtractionEmptyColumn(gap.Column, gap.Records, gap.Empty))]));
}
