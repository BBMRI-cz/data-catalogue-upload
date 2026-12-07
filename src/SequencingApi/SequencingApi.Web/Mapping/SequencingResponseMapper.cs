using SequencingApi.Application.Abstractions.Repositories;
using SequencingApi.Application.Features.Sequencing;
using SequencingApi.Web.Endpoints;

namespace SequencingApi.Web.Mapping;

/// <summary>
/// Projects a <see cref="GetSequencingQueryResult"/> onto the <c>GET /sequencing</c> response
/// contract.
/// </summary>
/// <remarks>
/// Hand-written and field-by-field: there is no source generator here, so a dropped field is not a
/// compile error and only the endpoint tests catch it. The reader has already joined each run-sample
/// to its run and library, and written the file roles in the wire vocabulary.
/// </remarks>
internal static class SequencingResponseMapper
{
    public static SequencingResponse ToResponse(GetSequencingQueryResult result, string predictiveNumber) =>
        new(predictiveNumber, [.. result.Samples.Select(ToResponse)]);

    private static SequencingSampleResponse ToResponse(SequencedSample sample) =>
        new(sample.PseudonymizedPredictiveNumber, [.. sample.RunSamples.Select(ToResponse)]);

    private static RunSampleResponse ToResponse(SequencedRunSample runSample) => new(
        runSample.RunId,
        runSample.RunDate,
        runSample.Platform,
        runSample.InstrumentId,
        runSample.FlowcellId,
        runSample.SourceClass,
        runSample.ExperimentName,
        runSample.PercentageQ30,
        runSample.ClusterCountPassingFilter,
        runSample.PercentageClustersPassingFilter,
        runSample.ClusterDensity,
        runSample.EstimatedYield,
        runSample.CompletionStatus,
        runSample.ErrorDescription,
        runSample.LaneCount,
        runSample.Library is { } library ? ToResponse(library) : null,
        runSample.Analysis is { } analysis ? ToResponse(analysis) : null);

    private static LibraryResponse ToResponse(SequencedLibrary library) => new(
        library.InputAmount,
        library.LibraryPrepKit,
        library.PcrFree,
        library.TargetEnrichmentKit,
        library.UmiPresent,
        library.IntendedInsertSize,
        library.IntendedReadLength,
        library.Genes);

    private static AnalysisResponse ToResponse(SequencedAnalysis analysis) => new(
        analysis.PipelineName,
        analysis.ReferenceGenome,
        analysis.FileRoles,
        analysis.Quality is { } quality ? new QualityMetricsResponse(quality.MedianReadDepth, quality.ObservedReadLength) : null);
}
