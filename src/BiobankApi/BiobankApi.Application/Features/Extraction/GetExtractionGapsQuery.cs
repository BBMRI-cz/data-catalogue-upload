using BiobankApi.Application.Abstractions.Repositories;
using ErrorOr;
using Mediator;

namespace BiobankApi.Application.Features.Extraction;

/// <summary>
/// The gap list of the latest finished ingest that ran the extraction engine, backing
/// <c>GET /admin/extraction/gaps</c>; not found before the first one.
/// </summary>
public sealed record GetExtractionGapsQuery : IQuery<ErrorOr<GetExtractionGapsQueryResult>>;

internal sealed class GetExtractionGapsQueryHandler
    : IQueryHandler<GetExtractionGapsQuery, ErrorOr<GetExtractionGapsQueryResult>>
{
    private readonly IIngestRunRepository _runs;

    public GetExtractionGapsQueryHandler(IIngestRunRepository runs) => _runs = runs;

    public async ValueTask<ErrorOr<GetExtractionGapsQueryResult>> Handle(
        GetExtractionGapsQuery query,
        CancellationToken cancellationToken)
    {
        var run = await _runs.GetLatestWithGapsAsync(cancellationToken);
        if (run?.FinishedAt is null || run.Extraction is null)
        {
            return Error.NotFound("ExtractionGaps.NotFound", "no ingest that ran the extraction engine has finished yet");
        }

        return new GetExtractionGapsQueryResult(run.RunId, run.FinishedAt.Value, run.Extraction);
    }
}
