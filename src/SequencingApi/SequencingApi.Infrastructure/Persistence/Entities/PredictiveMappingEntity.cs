namespace SequencingApi.Infrastructure.Persistence.Entities;

/// <summary>
/// EF Core persistence row for the <c>predictive_mapping</c> table: one entry of the pseudonymizer's
/// mapping, as read.
/// </summary>
public class PredictiveMappingEntity
{
    public string PseudonymizedPredictiveNumber { get; set; } = default!;

    public string PredictiveNumber { get; set; } = default!;

    /// <summary>Derived from <see cref="PredictiveNumber"/> on save; stored only so the lookup can use an index.</summary>
    public string? NormalizedPredictiveNumber { get; set; }
}
