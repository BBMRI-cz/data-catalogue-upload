using ErrorOr;
using SequencingApi.Domain.Common;

namespace SequencingApi.Domain.Runs;

/// <summary>
/// One sequencing run — a single flowcell processed by a single instrument, carrying the metadata
/// that applies to every sample multiplexed onto it, and owning those samples as
/// <see cref="RunSamples"/>.
/// </summary>
/// <remarks>
/// The aggregate root because the source is organised the same way: MMCI's run tree hangs every
/// sample folder under the run it was sequenced in, so the stored model has the shape of what it is
/// read from. A sample sequenced in several runs is a run-sample in each, carrying the same
/// pseudonymized predictive number.
/// </remarks>
public sealed class SequencingRunAggregate : AggregateRoot<SequencingRunId>
{
    // Private, so Create is the only way to make one: nothing reads one back from storage, because
    // the readers project rows straight into the Application's read models.
    private SequencingRunAggregate()
    {
    }

    /// <summary>
    /// The individual machine. A biobank runs more than one instrument of the same model, and the
    /// serial's prefix is what tells the models apart.
    /// </summary>
    public string? InstrumentId { get; init; }

    /// <summary>
    /// Sequencing platform, e.g. the vendor ecosystem. Left an opaque string: a closed enum would
    /// have a single member today and would have to change for every new vendor.
    /// </summary>
    public string? Platform { get; init; }

    /// <summary>
    /// How the source classifies this run within its own tree. Opaque on purpose — encoding one
    /// biobank's folder vocabulary as a domain enum is exactly what keeps a model site-specific.
    /// </summary>
    public string? SourceClass { get; init; }

    /// <summary>The date the run was performed. Date only — the sources record no time of day.</summary>
    public DateOnly? RunDate { get; init; }

    public string? FlowcellId { get; init; }

    /// <summary>Lanes on the flowcell, as the instrument states them.</summary>
    public int? LaneCount { get; init; }

    /// <summary>
    /// The operator-entered experiment name. Cleaned of stray whitespace and nothing more — the
    /// corpus holds a dozen-plus mutually inconsistent spellings, and deciding which library a given
    /// spelling means is source-specific matching that belongs in the ingestion adapter.
    /// </summary>
    public string? ExperimentName { get; init; }

    /// <summary>
    /// Share of bases the instrument called with high confidence across the whole run, 0-100.
    /// </summary>
    public double? PercentageQ30 { get; init; }

    /// <summary>
    /// Clusters that passed the instrument's chastity filter, as an absolute count.
    /// </summary>
    /// <remarks>
    /// Separate from <see cref="PercentageClustersPassingFilter"/> on purpose: the two instrument
    /// families state this differently — one a count, the other a share — and they are not
    /// interconvertible without the raw cluster total. Folding them into one field would put a
    /// count and a percentage in the same column, which is a number nobody can safely read.
    /// </remarks>
    public long? ClusterCountPassingFilter { get; init; }

    /// <summary>Share of clusters that passed the chastity filter, 0-100.</summary>
    public double? PercentageClustersPassingFilter { get; init; }

    /// <summary>Cluster density on the flowcell, in thousands per mm².</summary>
    public double? ClusterDensity { get; init; }

    /// <summary>Bases the run was estimated to yield, in gigabases.</summary>
    public double? EstimatedYield { get; init; }

    /// <summary>
    /// How the control software says the run ended. Opaque text: the vocabulary is the vendor's, and
    /// what counts as a clean finish is not something this model should decide.
    /// </summary>
    public string? CompletionStatus { get; init; }

    /// <summary>The error the control software reported, or null when it reported none.</summary>
    public string? ErrorDescription { get; init; }

    /// <summary>
    /// The samples this run sequenced, at most one per pseudonymized predictive number. Empty is
    /// legal: a run can be known without any sample folder having been found in it.
    /// </summary>
    public IReadOnlyList<RunSample> RunSamples { get; init; } = [];

    public static ErrorOr<SequencingRunAggregate> Create(
        string runId,
        string? instrumentId = null,
        string? platform = null,
        string? sourceClass = null,
        DateOnly? runDate = null,
        string? flowcellId = null,
        int? laneCount = null,
        string? experimentName = null,
        double? percentageQ30 = null,
        long? clusterCountPassingFilter = null,
        double? percentageClustersPassingFilter = null,
        double? clusterDensity = null,
        double? estimatedYield = null,
        string? completionStatus = null,
        string? errorDescription = null,
        IReadOnlyList<RunSample>? runSamples = null)
    {
        if (Normalize.RunId(runId) is not { } cleanRunId)
        {
            return Error.Validation("SequencingRun.RunId", "run_id must not be empty");
        }

        if (laneCount is < 1)
        {
            return Error.Validation("SequencingRun.LaneCount", $"lane_count must be positive, got {laneCount}");
        }

        if (percentageQ30 is { } q30 && q30 is < 0 or > 100)
        {
            return Error.Validation("SequencingRun.PercentageQ30", $"percentage_q30 must be 0-100, got {q30}");
        }

        if (clusterCountPassingFilter is < 0)
        {
            return Error.Validation(
                "SequencingRun.ClusterCountPassingFilter",
                $"cluster_count_passing_filter must not be negative, got {clusterCountPassingFilter}");
        }

        if (percentageClustersPassingFilter is { } clustersPf && clustersPf is < 0 or > 100)
        {
            return Error.Validation(
                "SequencingRun.PercentageClustersPassingFilter",
                $"percentage_clusters_passing_filter must be 0-100, got {clustersPf}");
        }

        if (clusterDensity is < 0)
        {
            return Error.Validation(
                "SequencingRun.ClusterDensity",
                $"cluster_density must not be negative, got {clusterDensity}");
        }

        if (estimatedYield is < 0)
        {
            return Error.Validation(
                "SequencingRun.EstimatedYield",
                $"estimated_yield must not be negative, got {estimatedYield}");
        }

        var resolvedRunSamples = runSamples ?? [];

        // A run-sample is the sample folder a run holds, keyed within the run by the folder's name, so
        // the same pseudonym twice would be one folder stored twice.
        var seen = new HashSet<PseudonymizedPredictiveNumber>();
        if (resolvedRunSamples.FirstOrDefault(runSample => !seen.Add(runSample.Id)) is { } duplicate)
        {
            return Error.Validation(
                "SequencingRun.RunSamples",
                $"duplicate pseudonymized_predictive_number in run {cleanRunId}: {duplicate.Id}");
        }

        return new SequencingRunAggregate
        {
            Id = new SequencingRunId(cleanRunId),
            InstrumentId = Normalize.Upper(instrumentId),
            Platform = Normalize.Collapse(platform),
            SourceClass = Normalize.Lower(sourceClass),
            RunDate = runDate,
            FlowcellId = Normalize.Upper(flowcellId),
            LaneCount = laneCount,
            ExperimentName = Normalize.Collapse(experimentName),
            PercentageQ30 = percentageQ30,
            ClusterCountPassingFilter = clusterCountPassingFilter,
            PercentageClustersPassingFilter = percentageClustersPassingFilter,
            ClusterDensity = clusterDensity,
            EstimatedYield = estimatedYield,
            CompletionStatus = Normalize.Collapse(completionStatus),
            ErrorDescription = Normalize.Collapse(errorDescription),
            RunSamples = resolvedRunSamples,
        };
    }
}
