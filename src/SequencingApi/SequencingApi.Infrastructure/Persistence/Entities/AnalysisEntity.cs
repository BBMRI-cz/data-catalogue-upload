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
    /// The names of the files the analysis folder holds, as read, relative to that folder
    /// (<c>Reports/p0001_Coverage_Curve_Report1.txt</c>), stored as a JSON column like
    /// <c>library.Genes</c>: a scalar list.
    /// </summary>
    public List<string> FileNames { get; set; } = [];

    /// <summary>
    /// Each role once, in the wire vocabulary (<c>bam_index</c>, …), computed by the analysis from
    /// <see cref="FileNames"/>; a JSON column like <c>library.Genes</c>.
    /// </summary>
    public List<string> FileRoles { get; set; } = [];

    /// <summary>How well the sequencing worked; null when the pipeline reported nothing.</summary>
    public QualityMetricsEntity? Quality { get; set; }
}
