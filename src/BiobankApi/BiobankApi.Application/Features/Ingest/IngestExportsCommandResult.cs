using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;

namespace BiobankApi.Application.Features.Ingest;

/// <summary>
/// The result of an <see cref="IngestExportsCommand"/>: how many patients were persisted, how many
/// records failed, and the per-failure details so invalid records are reported, not silently dropped.
/// </summary>
/// <param name="Extraction">The extraction file the engine ran and the gaps it left; null when the source ran no extraction file.</param>
public sealed record IngestExportsCommandResult(
    int Ingested,
    int Failed,
    IReadOnlyList<ExportParseError> Errors,
    ExtractionReport? Extraction);
