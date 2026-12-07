namespace SequencingApi.Application.Abstractions.Repositories;

/// <summary>
/// One pseudonymized predictive number with its run-samples, one for every run it was sequenced in,
/// as <see cref="ISequencingReader"/> projects it.
/// </summary>
/// <param name="PseudonymizedPredictiveNumber">The sample folder's name; never the real number.</param>
/// <param name="RunSamples">One entry per run-sample, ordered by run id.</param>
public sealed record SequencedSample(
    string PseudonymizedPredictiveNumber,
    IReadOnlyList<SequencedRunSample> RunSamples);

/// <summary>
/// One run-sample: its run's metadata flattened beside its own library and analysis, since a
/// run-sample belongs to exactly one run.
/// </summary>
/// <param name="Library">The linked library; null when no library is linked, or the linked one is not stored.</param>
/// <param name="Analysis">The run-sample's analysis; null when it has none.</param>
public sealed record SequencedRunSample(
    string RunId,
    DateOnly? RunDate,
    string? Platform,
    string? InstrumentId,
    string? FlowcellId,
    int? LaneCount,
    string? SourceClass,
    string? ExperimentName,
    double? PercentageQ30,
    long? ClusterCountPassingFilter,
    double? PercentageClustersPassingFilter,
    double? ClusterDensity,
    double? EstimatedYield,
    string? CompletionStatus,
    string? ErrorDescription,
    SequencedLibrary? Library,
    SequencedAnalysis? Analysis);

/// <summary>The preparation fields and genes of a run-sample's library.</summary>
public sealed record SequencedLibrary(
    int? InputAmount,
    string? LibraryPrepKit,
    bool? PcrFree,
    string? TargetEnrichmentKit,
    bool? UmiPresent,
    int? IntendedInsertSize,
    int? IntendedReadLength,
    IReadOnlyList<string> Genes);

/// <summary>An analysis, with its file roles in the wire vocabulary (<c>bam_index</c>, <c>vcf_filtered</c>, …).</summary>
/// <param name="Quality">The pipeline's quality metrics; null when it reported none.</param>
public sealed record SequencedAnalysis(
    string PipelineName,
    string? ReferenceGenome,
    IReadOnlyList<string> FileRoles,
    SequencedQuality? Quality);

/// <summary>Pipeline-computed quality metrics.</summary>
public sealed record SequencedQuality(double? MedianReadDepth, int? ObservedReadLength);
