using Uploader.Application.Abstractions;
using Uploader.Application.Features.Ontology;
using Uploader.Host.Endpoints;

namespace Uploader.Host.Mapping;

/// <summary>Projects the unmapped list onto the <c>GET /admin/ontology/unmapped</c> response contract.</summary>
internal static class UnmappedValuesResponseMapper
{
    public static IReadOnlyList<UnmappedValueResponse> ToResponse(GetUnmappedValuesQueryResult result) =>
        [.. result.Values.Select(ToResponse)];

    private static UnmappedValueResponse ToResponse(UnmappedListEntry entry) => new(
        entry.Key.Field.ToString(),
        entry.Key.Value,
        new UnmappedContextResponse(entry.Key.Context.SampleType),
        new UnmappedHintsResponse(entry.Hints.Label),
        entry.Count,
        entry.FirstSeenAt);
}
