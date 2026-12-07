namespace SequencingApi.Infrastructure.Persistence.Entities;

/// <summary>EF Core persistence row for the <c>quality_metrics</c> table.</summary>
/// <remarks>
/// Its own table rather than a column group on <c>analysis</c>: a 0..1 value object is a row that
/// exists or does not, so missing metrics are a missing row rather than a row of nulls. Keyed like
/// its analysis, which is what makes it one-to-one.
/// </remarks>
public class QualityMetricsEntity
{
    public string RunId { get; set; } = default!;
    public string PseudonymizedPredictiveNumber { get; set; } = default!;

    public double? MedianReadDepth { get; set; }
    public int? ObservedReadLength { get; set; }
}
