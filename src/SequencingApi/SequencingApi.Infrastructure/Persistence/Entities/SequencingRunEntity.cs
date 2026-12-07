namespace SequencingApi.Infrastructure.Persistence.Entities;

/// <summary>EF Core persistence row for the <c>sequencing_run</c> table (the run aggregate root).</summary>
public class SequencingRunEntity
{
    public string RunId { get; set; } = default!;

    public DateOnly? RunDate { get; set; }
    public string? Platform { get; set; }
    public string? InstrumentId { get; set; }
    public string? FlowcellId { get; set; }
    public int? LaneCount { get; set; }
    public string? SourceClass { get; set; }
    public string? ExperimentName { get; set; }
    public double? PercentageQ30 { get; set; }
    public long? ClusterCountPassingFilter { get; set; }
    public double? PercentageClustersPassingFilter { get; set; }
    public double? ClusterDensity { get; set; }
    public double? EstimatedYield { get; set; }
    public string? CompletionStatus { get; set; }
    public string? ErrorDescription { get; set; }

    /// <summary>The samples this run sequenced; deleted with it.</summary>
    public List<RunSampleEntity> RunSamples { get; set; } = [];
}
