using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Features.Extraction;
using BiobankApi.Web.Endpoints;

namespace BiobankApi.Web.Mapping;

/// <summary>Projects the latest gap list onto the <c>GET /admin/extraction/gaps</c> response contract.</summary>
internal static class ExtractionGapsResponseMapper
{
    public static ExtractionGapsResponse ToResponse(GetExtractionGapsQueryResult latest) => new(
        latest.RunId,
        latest.FinishedAt,
        latest.Extraction.Source,
        latest.Extraction.FileHash,
        latest.Extraction.Gaps.Undecided,
        [.. latest.Extraction.Gaps.FoundNothing.Select(ToResponse)]);

    private static EmptyColumnResponse ToResponse(ExtractionEmptyColumn column) =>
        new(column.Column, column.Records, column.Empty);
}
