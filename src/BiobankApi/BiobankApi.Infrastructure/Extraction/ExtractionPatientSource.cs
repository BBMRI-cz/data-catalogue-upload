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
/// <c>patient</c> record, with the samples and specimens read under it, is bound by
/// <see cref="PatientRecordBinder"/>. The extraction file is loaded once per ingest, through the file
/// port; one that cannot be had or used fails the ingest before any export is read, as a missing export
/// directory does.
/// </summary>
/// <remarks>
/// How a patient recurs across data files is the extraction file's <c>repeats</c> on <c>patient</c>,
/// which the engine reports: under <c>once</c> it has already refused a patient id read twice, so each
/// record is a whole patient; under <c>accumulate</c>, MMCI's, each record is one file's copy of a patient,
/// and the copies are folded as the XML reader folds them.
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

        var records = extracted.Value.Records.Where(record => record.Table == PatientRecordBinder.Table);
        var (patients, foldErrors) = extracted.Value.Repeats.GetValueOrDefault(PatientRecordBinder.Table) is RepeatStrategy.Accumulate
            ? Accumulate(records, errors)
            : (BindEach(records, errors), []);

        // In file order, as the XML reader reports them, whichever step failed; then any patient whose
        // files did not fold, as the XML reader reports one.
        return new ExportParseResult(
            patients,
            [.. errors.OrderBy(error => error.Reference, StringComparer.Ordinal), .. foldErrors],
            Report(extracted.Value));
    }

    /// <summary>
    /// <c>repeats: once</c>: each record is a whole patient, read from one data file, and the binder applies
    /// the consent rule to it.
    /// </summary>
    private List<PatientAggregate> BindEach(IEnumerable<ExtractedRecord> records, List<ExportParseError> errors)
    {
        var patients = new List<PatientAggregate>();
        foreach (var record in records)
        {
            var patient = PatientRecordBinder.Bind(record, RepeatStrategy.Once);
            if (patient.IsError)
            {
                errors.Add(FileError(record, patient.Errors));
            }
            else
            {
                patients.Add(patient.Value);
            }
        }

        return patients;
    }

    /// <summary>
    /// <c>repeats: accumulate</c>, as MMCI's weekly exports need: each record is the patient as one data
    /// file has it, bound as the XML reader binds a file, and a patient's files are folded by
    /// <see cref="PatientExportHistory"/>, unchanged - the header from the newest file, samples and
    /// specimens gathered across all of them, and nothing clinical kept when the newest withdraws consent.
    /// Patients come out in the order they were first seen; a file that fails to bind is reported against
    /// it and left out of the fold, so the patient keeps the header of their last file that bound.
    /// </summary>
    private (List<PatientAggregate> Patients, List<ExportParseError> FoldErrors) Accumulate(
        IEnumerable<ExtractedRecord> records,
        List<ExportParseError> errors)
    {
        var histories = new OrderedDictionary<string, PatientExportHistory>(StringComparer.Ordinal);
        foreach (var record in records)
        {
            var patient = PatientRecordBinder.Bind(record, RepeatStrategy.Accumulate);
            if (patient.IsError)
            {
                errors.Add(FileError(record, patient.Errors));
            }
            else if (histories.TryGetValue(patient.Value.Id.Value, out var history))
            {
                history.Add(patient.Value);
            }
            else
            {
                histories.Add(patient.Value.Id.Value, new PatientExportHistory(patient.Value));
            }
        }

        var patients = new List<PatientAggregate>(histories.Count);
        var foldErrors = new List<ExportParseError>();
        foreach (var (patientId, history) in histories)
        {
            // Every file already passed Create on its own, so a fold that fails is a bug in the fold; it is
            // still reported against the patient, as the XML reader reports it, rather than ending the ingest.
            var folded = history.Build();
            if (folded.IsError)
            {
                foldErrors.Add(new ExportParseError(Name, patientId, Reason(folded.Errors)));
            }
            else
            {
                patients.Add(folded.Value);
            }
        }

        return (patients, foldErrors);
    }

    private ExportParseError FileError(ExtractedRecord record, List<Error> errors) => new(Name, record.DataFile, Reason(errors));

    private static string Reason(List<Error> errors) => string.Join("; ", errors.Select(error => error.Description));

    private static ExtractionReport Report(ExtractionResult extracted) => new(
        extracted.FileHash,
        extracted.Source,
        new ExtractionGaps(
            extracted.Gaps.Undecided,
            [.. extracted.Gaps.FoundNothing.Select(gap => new ExtractionEmptyColumn(gap.Column, gap.Records, gap.Empty))]));
}
