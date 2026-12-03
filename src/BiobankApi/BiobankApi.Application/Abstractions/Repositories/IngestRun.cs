using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;

namespace BiobankApi.Application.Abstractions.Repositories;

/// <summary>
/// One recorded ingest as <see cref="IIngestRunRepository"/> reads it back. A null
/// <see cref="FinishedAt"/> means it is still going or never finished; <see cref="Failure"/> says
/// why an ingest that finished could not run at all; <see cref="Extraction"/> is the extraction file
/// the engine ran and the gaps it left, null for an ingest through the XML reader.
/// </summary>
public sealed record IngestRun(
    string RunId,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string? Failure,
    int Ingested,
    int Failed,
    IReadOnlyList<ExportParseError> Errors,
    ExtractionReport? Extraction);
