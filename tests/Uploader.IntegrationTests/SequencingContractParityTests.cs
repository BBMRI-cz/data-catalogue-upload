using System.Text.Json;
using Uploader.Application.Dtos;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// Guards the uploader's side of the sequencing contract with <see cref="ContractParity"/>'s
/// both-directions key comparison, one fact per level of the response. Refresh
/// <c>TestData/sequencing-response.json</c> from the sequencing API when this fails; that is the
/// moment to decide what the new field maps to.
/// <para>
/// The DTO carries every served field. Which of them the mapper deliberately leaves behind (today
/// only the echoed root <c>predictive_number</c>) is stated on <c>CatalogueSequencingMapper</c>.
/// </para>
/// <para>
/// The comparison goes through the fixture rather than reflecting over the sequencing API's own
/// response records, which would couple this test project to <c>SequencingApi.Web</c>. It is safe to
/// read keys off any element: the source leaves <c>DefaultIgnoreCondition</c> at <c>Never</c>, so an
/// unset field is written as an explicit null rather than omitted.
/// </para>
/// </summary>
public sealed class SequencingContractParityTests
{
    private static readonly JsonDocument Response = JsonDocument.Parse(RecordedResponse.Sequencing());

    [Fact]
    public void RootKeysMatchTheSequencingDto() =>
        ContractParity.AssertKeysMatch<SequencingDto>(Response.RootElement);

    [Fact]
    public void SampleKeysMatchTheSampleDto() =>
        ContractParity.AssertKeysMatch<SequencingSampleDto>(Sample());

    [Fact]
    public void RunSampleKeysMatchTheRunSampleDto() =>
        ContractParity.AssertKeysMatch<RunSampleDto>(AnalysedRunSample());

    [Fact]
    public void LibraryKeysMatchTheLibraryDto() =>
        ContractParity.AssertKeysMatch<LibraryDto>(AnalysedRunSample().GetProperty("library"));

    [Fact]
    public void AnalysisKeysMatchTheAnalysisDto() =>
        ContractParity.AssertKeysMatch<AnalysisDto>(Analysis());

    [Fact]
    public void QualityKeysMatchTheQualityDto() =>
        ContractParity.AssertKeysMatch<QualityMetricsDto>(Analysis().GetProperty("quality"));

    private static JsonElement Sample() => First(Response.RootElement, "samples");

    // The one run-sample in the fixture that carries a library and an analysis, so every level below it
    // has an element to read keys off.
    private static JsonElement AnalysedRunSample() =>
        Sample().GetProperty("run_samples").EnumerateArray()
            .Single(runSample => runSample.GetProperty("run_id").GetString() == "240104_M02340_0399_LCBRW");

    private static JsonElement Analysis() => AnalysedRunSample().GetProperty("analysis");

    private static JsonElement First(JsonElement parent, string arrayName) =>
        parent.GetProperty(arrayName).EnumerateArray().First();
}
