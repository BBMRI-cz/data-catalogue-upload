using Mediator;
using Microsoft.AspNetCore.Mvc;
using SequencingApi.Application.Features.Sequencing;
using SequencingApi.Web.Http;
using SequencingApi.Web.Mapping;

namespace SequencingApi.Web.Endpoints;

internal static class SequencingEndpoints
{
    public static IEndpointRouteBuilder MapSequencingEndpoints(this IEndpointRouteBuilder app)
    {
        // The uploader's entry point: one predictive number in, everything held for it out. This is
        // the real predictive number the patient API serves, not the pseudonymized one.
        app.MapGet("/sequencing", async (
            [FromQuery(Name = "predictive_number")] string? predictiveNumber,
            ISender sender,
            CancellationToken cancellationToken) =>
        {
            // An omitted parameter is an empty one here; the validator turns it into a 400 rather
            // than letting it read as "this patient has no sequencing".
            var requested = predictiveNumber ?? string.Empty;

            var result = await sender.Send(new GetSequencingQuery(requested), cancellationToken);
            return result.Match(
                sequencing => Results.Ok(SequencingResponseMapper.ToResponse(sequencing, requested)),
                ErrorResults.Problem);
        })
        .WithTags("sequencing");

        return app;
    }
}

/// <summary>
/// Response shape for <c>GET /sequencing</c>: this service's own model in snake_case, not the
/// uploader's FAIR vocabulary. The uploader maps it on its side, the same division biobank_api uses.
/// </summary>
/// <remarks>
/// <see cref="Samples"/> is a list because a predictive number is not unique here, and an empty one
/// is the normal answer for a patient with no sequencing — deliberately a 200, not a 404, since the
/// question was well formed and "nothing" is the true answer to it.
/// </remarks>
public sealed record SequencingResponse(
    string PredictiveNumber,
    IReadOnlyList<SequencingSampleResponse> Samples);

/// <summary>
/// One sample: every run-sample carrying one pseudonymized predictive number, the name of its sample
/// folders. Named as the model names it, so the field says it is a pseudonym and never the real number.
/// </summary>
public sealed record SequencingSampleResponse(
    string PseudonymizedPredictiveNumber,
    IReadOnlyList<RunSampleResponse> RunSamples);

/// <summary>
/// One run-sample: one occasion the sample was sequenced. The run's own metadata is flattened in
/// beside the run-sample's library and analysis: a run-sample belongs to exactly one run, so serving
/// runs separately would only hand the client a join to perform.
/// <para>
/// <see cref="SourceClass"/> and <see cref="ExperimentName"/> say what kind of run it was. This
/// service serves every run; deciding which ones a consumer wants is the consumer's business.
/// </para>
/// </summary>
/// <param name="Library">The linked library; null when no library is linked.</param>
/// <param name="Analysis">The run-sample's analysis; null when it has none.</param>
public sealed record RunSampleResponse(
    string RunId,
    DateOnly? RunDate,
    string? Platform,
    string? InstrumentId,
    string? FlowcellId,
    string? SourceClass,
    string? ExperimentName,
    double? PercentageQ30,
    long? ClusterCountPassingFilter,
    double? PercentageClustersPassingFilter,
    double? ClusterDensity,
    double? EstimatedYield,
    string? CompletionStatus,
    string? ErrorDescription,
    int? LaneCount,
    LibraryResponse? Library,
    AnalysisResponse? Analysis);

/// <summary>
/// The library the run-sample was prepared with: its preparation fields and the genes it was enriched
/// for, as the libraries table writes them — a trailing star marks a gene whose coding regions are all
/// covered.
/// </summary>
public sealed record LibraryResponse(
    int? InputAmount,
    string? LibraryPrepKit,
    bool? PcrFree,
    string? TargetEnrichmentKit,
    bool? UmiPresent,
    int? IntendedInsertSize,
    int? IntendedReadLength,
    IReadOnlyList<string> Genes);

/// <summary>An analysis of a sequenced sample, with the metrics its pipeline computed.</summary>
/// <param name="FileRoles">Each kind of output it produced, once (<c>bam</c>, <c>bam_index</c>, <c>vcf_filtered</c>, …).</param>
public sealed record AnalysisResponse(
    string PipelineName,
    string? ReferenceGenome,
    IReadOnlyList<string> FileRoles,
    QualityMetricsResponse? Quality);

/// <summary>Pipeline-computed quality metrics; both fields are optional, absence means not reported.</summary>
public sealed record QualityMetricsResponse(
    double? MedianReadDepth,
    int? ObservedReadLength);
