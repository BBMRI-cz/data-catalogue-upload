using SequencingApi.Domain.Libraries;
using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Domain.Runs;
using Xunit;

namespace SequencingApi.UnitTests;

/// <summary>
/// Value cleaning is asserted through the factories rather than against the internal helper — the
/// observable contract is what a created aggregate holds, not how it got there.
/// </summary>
public sealed class NormalizationTests
{
    // --- the pseudonym is opaque -----------------------------------------------------

    [Fact]
    public void RunSampleTrimsThePseudonymWithoutChangingCase() =>
        Assert.Equal(
            "mmci_predictive_AbC",
            RunSample.Create("  mmci_predictive_AbC  ").Value.PseudonymizedPredictiveNumber.Value);

    [Fact]
    public void MappingTrimsThePseudonymWithoutChangingCase() =>
        Assert.Equal(
            "mmci_predictive_AbC",
            PredictiveMappingAggregate.Create("  mmci_predictive_AbC  ", "4-21").Value.PseudonymizedPredictiveNumber.Value);

    [Fact]
    public void MappingTrimsThePredictiveNumber() =>
        Assert.Equal("2029/5678", PredictiveMappingAggregate.Create("p0001", "  2029/5678 ").Value.PredictiveNumber);

    // --- normalized predictive number: every party writes the same number its own way

    [Theory]
    [InlineData("2029/5678")]      // the biobank
    [InlineData("2029_5678")]      // a MiSeq sample sheet
    [InlineData("2029-5678")]
    [InlineData("2029_5678_DNA")]  // a NextSeq sample sheet marks the nucleic acid
    [InlineData("2029_5678_rna")]
    [InlineData("DNA_2029_5678")]
    [InlineData("5678-29")]        // an older MiSeq sheet puts the year last
    [InlineData("5678-29_DNA")]
    [InlineData("29-5678")]
    [InlineData("29_5678")]
    [InlineData("  2029/5678  ")]
    public void TheNormalizedPredictiveNumberIsTheSameForEveryWrittenFormOfTheNumber(string predictiveNumber) =>
        Assert.Equal("2029-5678", Mapping(predictiveNumber).NormalizedPredictiveNumber);

    [Theory]
    [InlineData("2022/0846")]
    [InlineData("846-22")]
    public void TheNormalizedPredictiveNumberDropsLeadingZeros(string predictiveNumber) =>
        Assert.Equal("2022-846", Mapping(predictiveNumber).NormalizedPredictiveNumber);

    [Fact]
    public void TheNormalizedPredictiveNumberReadsTheYearFirstWhenBothHalvesAreTwoDigits() =>
        // Ambiguous on its face; the pseudonymizer that produced these numbers read it this way.
        Assert.Equal("2012-19", Mapping("12-19").NormalizedPredictiveNumber);

    [Theory]
    [InlineData("patient-4711")]
    [InlineData("mmci_predictive_00000000-0000-4000-8000-000000000000")]
    [InlineData("ST12-23")]
    [InlineData("2022_control1")]
    [InlineData("123")]
    public void ANumberWithoutARecognisableFormHasNoNormalizedForm(string predictiveNumber) =>
        Assert.Null(Mapping(predictiveNumber).NormalizedPredictiveNumber);

    private static PredictiveMappingAggregate Mapping(string predictiveNumber) =>
        PredictiveMappingAggregate.Create("mmci_predictive_1", predictiveNumber).Value;

    // --- run id is the de-duplication key ----------------------------------------------

    [Theory]
    [InlineData("  240104_m02340_0399_lcbrw  ")]
    [InlineData("240104_M02340_0399_LCBRW")]
    public void RunIdIsTrimmedAndUpperCased(string rawRunId) =>
        Assert.Equal("240104_M02340_0399_LCBRW", SequencingRunAggregate.Create(rawRunId).Value.Id.Value);

    // --- run text --------------------------------------------------------------------

    [Theory]
    [InlineData("HyperCap-EP-240103", "HyperCap-EP-240103")]
    [InlineData("  HyperCap_240103 ", "HyperCap_240103")]
    [InlineData("TSO500  Run2024_9", "TSO500 Run2024_9")]
    public void ExperimentNameOnlyLosesStrayWhitespace(string raw, string expected) =>
        Assert.Equal(
            expected,
            SequencingRunAggregate.Create("240104_M02340_0399_LCBRW", experimentName: raw).Value.ExperimentName);

    [Fact]
    public void InstrumentIdIsUpperCased() =>
        Assert.Equal(
            "NB552710",
            SequencingRunAggregate.Create("230101_N0000000", instrumentId: " nb552710 ").Value.InstrumentId);

    [Fact]
    public void FlowcellIdIsUpperCased() =>
        Assert.Equal(
            "AHG7LGBGXV",
            SequencingRunAggregate.Create("230101_N0000000", flowcellId: "ahg7lgbgxv").Value.FlowcellId);

    [Fact]
    public void SourceClassIsLowerCased() =>
        Assert.Equal(
            "miseq/complete-runs",
            SequencingRunAggregate.Create("240104_M02340_0399_LCBRW", sourceClass: " MiSEQ/Complete-Runs ")
                .Value.SourceClass);

    [Fact]
    public void BlankRunTextBecomesNull() =>
        Assert.Null(SequencingRunAggregate.Create("240104_M02340_0399_LCBRW", completionStatus: "   ").Value.CompletionStatus);

    // --- analysis --------------------------------------------------------------------

    [Fact]
    public void ReferenceGenomeKeepsItsCase() =>
        Assert.Equal("GRCh37", Analysis.Create("NextGENe", referenceGenome: " GRCh37 ").Value.ReferenceGenome);

    [Fact]
    public void PipelineNameLosesStrayWhitespace() =>
        Assert.Equal("NextGENe V2", Analysis.Create("  NextGENe   V2 ").Value.PipelineName);

    // --- library ---------------------------------------------------------------------

    [Fact]
    public void LibraryGenesAreUpperCasedDedupedAndOrderPreserved() =>
        Assert.Equal(
            ["BRCA1", "BRCA2*"],
            LibraryAggregate.Create("HyperCap", genes: ["brca1", " BRCA2* ", "  ", "BRCA1"]).Value.Genes);

    [Fact]
    public void LibraryGenesDefaultToEmpty() =>
        Assert.Empty(LibraryAggregate.Create("HyperCap").Value.Genes);

    [Fact]
    public void LibraryNameLosesStrayWhitespace() =>
        Assert.Equal("Hyper Cap", LibraryAggregate.Create(" Hyper   Cap ").Value.Name);

    [Fact]
    public void LibraryAbbreviationIsUpperCased() =>
        Assert.Equal("MP", LibraryAggregate.Create("MammaPrint", abbreviation: " mp ").Value.Abbreviation);

    [Fact]
    public void LibraryMatchTextIsTrimmed() =>
        Assert.Equal("MMCI_MOP_2024a", LibraryAggregate.Create("HyperCap", matchText: " MMCI_MOP_2024a ").Value.MatchText);

    [Fact]
    public void LibraryPrepKitLosesStrayWhitespace() =>
        Assert.Equal(
            "KAPA HyperPlus",
            LibraryAggregate.Create("HyperCap", libraryPrepKit: " KAPA   HyperPlus ").Value.LibraryPrepKit);
}
