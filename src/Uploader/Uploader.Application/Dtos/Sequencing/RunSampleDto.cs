namespace Uploader.Application.Dtos;

/// <summary>
/// One run-sample: one run of one sample, flattened. The run's own metadata (<see cref="RunDate"/>
/// through <see cref="LaneCount"/>) sits next to what belongs to this sample on that run — the library
/// it was prepared with and its analysis.
/// </summary>
public sealed record RunSampleDto
{
    public string? RunId { get; init; }
    public string? RunDate { get; init; }
    public string? Platform { get; init; }
    public string? InstrumentId { get; init; }
    public string? FlowcellId { get; init; }
    public string? SourceClass { get; init; }
    public string? ExperimentName { get; init; }
    public double? PercentageQ30 { get; init; }
    public long? ClusterCountPassingFilter { get; init; }
    public double? PercentageClustersPassingFilter { get; init; }
    public double? ClusterDensity { get; init; }
    public double? EstimatedYield { get; init; }
    public string? CompletionStatus { get; init; }
    public string? ErrorDescription { get; init; }
    public int? LaneCount { get; init; }

    /// <summary>The linked library; null when no library is linked.</summary>
    public LibraryDto? Library { get; init; }

    /// <summary>The run-sample's analysis; null when it has none.</summary>
    public AnalysisDto? Analysis { get; init; }
}
