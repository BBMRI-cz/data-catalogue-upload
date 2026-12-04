using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Domain.Patients;

namespace BiobankApi.Application.Abstractions.Export;

/// <summary>
/// The outcome of parsing one export source: the patients that validated successfully and the
/// records that failed. Invalid records are reported here, never silently dropped.
/// </summary>
/// <param name="Extraction">The extraction file the engine ran and the gaps it left; null when the source ran no extraction file.</param>
public sealed record ExportParseResult(
    IReadOnlyList<PatientAggregate> Patients,
    IReadOnlyList<ExportParseError> Errors,
    ExtractionReport? Extraction);
