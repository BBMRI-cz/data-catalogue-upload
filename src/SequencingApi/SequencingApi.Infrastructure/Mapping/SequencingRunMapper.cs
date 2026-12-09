using System.Text.Json;
using SequencingApi.Domain;
using SequencingApi.Domain.Runs;
using SequencingApi.Infrastructure.Persistence.Entities;

namespace SequencingApi.Infrastructure.Mapping;

/// <summary>
/// Maps a <see cref="SequencingRunAggregate"/> onto its EF persistence rows - the run, its
/// run-samples, and each run-sample's analysis and quality metrics.
/// </summary>
/// <remarks>
/// One direction only: nothing reads a run back as an aggregate, because <c>GET /sequencing</c> is a
/// projection across aggregates (<c>SqlSequencingReader</c>). The 0..1 analysis and quality metrics
/// each own a table keyed like their run-sample, so absence maps to an absent row.
/// </remarks>
internal static class SequencingRunMapper
{
    public static SequencingRunEntity ToEntity(SequencingRunAggregate run) => new()
    {
        RunId = run.Id.Value,
        RunDate = run.RunDate,
        Platform = run.Platform,
        InstrumentId = run.InstrumentId,
        FlowcellId = run.FlowcellId,
        LaneCount = run.LaneCount,
        SourceClass = run.SourceClass,
        ExperimentName = run.ExperimentName,
        PercentageQ30 = run.PercentageQ30,
        ClusterCountPassingFilter = run.ClusterCountPassingFilter,
        PercentageClustersPassingFilter = run.PercentageClustersPassingFilter,
        ClusterDensity = run.ClusterDensity,
        EstimatedYield = run.EstimatedYield,
        CompletionStatus = run.CompletionStatus,
        ErrorDescription = run.ErrorDescription,
        RunSamples = [.. run.RunSamples.Select(runSample => ToEntity(runSample, run.Id.Value))],
    };

    private static RunSampleEntity ToEntity(RunSample runSample, string runId)
    {
        var pseudonym = runSample.PseudonymizedPredictiveNumber.Value;

        return new RunSampleEntity
        {
            RunId = runId,
            PseudonymizedPredictiveNumber = pseudonym,
            LibraryClue = runSample.LibraryClue,

            // Unwrapped explicitly rather than with `runSample.LibraryId?.Value`: there LibraryId is a
            // Nullable<LibraryId> wrapping a record struct that also has a `Value`, so the two `Value`s
            // read as the same thing and are not.
            LibraryId = runSample.LibraryId is { } libraryId ? libraryId.Value : null,
            Analysis = runSample.Analysis is { } analysis ? ToEntity(analysis, runId, pseudonym) : null,
        };
    }

    private static AnalysisEntity ToEntity(Analysis analysis, string runId, string pseudonym) => new()
    {
        RunId = runId,
        PseudonymizedPredictiveNumber = pseudonym,
        PipelineName = analysis.PipelineName,
        ReferenceGenome = analysis.ReferenceGenome,
        FileNames = [.. analysis.FileNames],
        FileRoles = [.. analysis.FileRoles.Select(Wire)],
        Quality = analysis.Quality is { } quality
            ? new QualityMetricsEntity
            {
                RunId = runId,
                PseudonymizedPredictiveNumber = pseudonym,
                MedianReadDepth = quality.MedianReadDepth,
                ObservedReadLength = quality.ObservedReadLength,
            }
            : null,
    };

    /// <summary>
    /// A role in the wire vocabulary - <c>BamIndex</c> as <c>bam_index</c> - so it is stored as the API
    /// serves it and an extraction file can write it the same way.
    /// </summary>
    private static string Wire(FileRole role) => JsonNamingPolicy.SnakeCaseLower.ConvertName(role.ToString());
}
