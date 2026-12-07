using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Infrastructure.Persistence.Entities;

namespace SequencingApi.Infrastructure.Mapping;

/// <summary>Maps a <see cref="PredictiveMappingAggregate"/> onto its EF persistence row.</summary>
internal static class PredictiveMappingMapper
{
    public static PredictiveMappingEntity ToEntity(PredictiveMappingAggregate mapping) => new()
    {
        PseudonymizedPredictiveNumber = mapping.PseudonymizedPredictiveNumber.Value,
        PredictiveNumber = mapping.PredictiveNumber,
        NormalizedPredictiveNumber = mapping.NormalizedPredictiveNumber,
    };
}
