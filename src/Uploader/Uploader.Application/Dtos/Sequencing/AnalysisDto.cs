namespace Uploader.Application.Dtos;

/// <summary>A run-sample's analysis; the source serves at most one per run-sample.</summary>
public sealed record AnalysisDto
{
    public string? PipelineName { get; init; }
    public string? ReferenceGenome { get; init; }

    /// <summary>Each kind of output the analysis produced, once, as the source names it (<c>bam_index</c>, …).</summary>
    public IReadOnlyList<string>? FileRoles { get; init; }

    public QualityMetricsDto? Quality { get; init; }
}
