namespace SequencingApi.Infrastructure.Persistence.Entities;

/// <summary>
/// EF Core persistence row for the <c>analysis</c> table, keyed like its run-sample: a run-sample has
/// at most one analysis.
/// </summary>
public class AnalysisEntity
{
    public string RunId { get; set; } = default!;
    public string PseudonymizedPredictiveNumber { get; set; } = default!;

    public string PipelineName { get; set; } = default!;
    public string? ReferenceGenome { get; set; }

    /// <summary>
    /// Each role once, in the wire vocabulary (<c>bam_index</c>, …), stored as a JSON column like
    /// <c>library.Genes</c>: a scalar list.
    /// </summary>
    public List<string> FileRoles { get; set; } = [];

    /// <summary>How well the sequencing worked; null when the pipeline reported nothing.</summary>
    public QualityMetricsEntity? Quality { get; set; }
}
