using BiobankApi.Application.Abstractions.Extraction;

namespace BiobankApi.Application.Features.Extraction;

/// <summary>
/// The result of a <see cref="GetExtractionGapsQuery"/>: the ingest that recorded the gap list, when it
/// finished, and the extraction file it ran with the gaps that file left.
/// </summary>
public sealed record GetExtractionGapsQueryResult(string RunId, DateTimeOffset FinishedAt, ExtractionReport Extraction);
