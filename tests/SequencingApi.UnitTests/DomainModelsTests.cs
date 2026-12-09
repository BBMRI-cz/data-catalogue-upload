using ErrorOr;
using SequencingApi.Domain;
using SequencingApi.Domain.Common;
using SequencingApi.Domain.Libraries;
using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Domain.Runs;
using Xunit;

namespace SequencingApi.UnitTests;

public sealed class DomainModelsTests
{
    private const string RunId = "240104_M02340_0399_LCBRW";

    private static RunSample Sample(string pseudonym) => RunSample.Create(pseudonym).Value;

    // --- minimal construction --------------------------------------------------------

    [Fact]
    public void SequencingRunMinimalConstructionStaysValid()
    {
        var run = SequencingRunAggregate.Create(RunId).Value;

        Assert.Equal(RunId, run.Id.Value);
        Assert.Empty(run.RunSamples);
        Assert.Null(run.LaneCount);
    }

    [Fact]
    public void RunSampleMinimalConstructionStaysValid()
    {
        var runSample = RunSample.Create("mmci_predictive_1").Value;

        Assert.Equal("mmci_predictive_1", runSample.PseudonymizedPredictiveNumber.Value);
        Assert.Null(runSample.LibraryClue);
        Assert.Null(runSample.LibraryId);
        Assert.Null(runSample.Analysis);
    }

    [Fact]
    public void LibraryMinimalConstructionStaysValid()
    {
        var library = LibraryAggregate.Create("HyperCap").Value;

        Assert.Equal("HyperCap", library.Name);
        Assert.Empty(library.Genes);
        Assert.Null(library.MatchText);
    }

    [Fact]
    public void QualityMetricsAllowsEveryMetricAbsent() => Assert.Null(QualityMetrics.Create().Value.MedianReadDepth);

    // --- a run owns its run-samples --------------------------------------------------

    [Fact]
    public void ARunHoldsTheRunSamplesItIsGiven()
    {
        var run = SequencingRunAggregate.Create(RunId, runSamples: [Sample("p0001"), Sample("p0002")]).Value;

        Assert.Equal(["p0001", "p0002"], run.RunSamples.Select(runSample => runSample.PseudonymizedPredictiveNumber.Value));
    }

    [Fact]
    public void ARunRefusesTwoRunSamplesWithTheSamePseudonym() =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, runSamples: [Sample("p0001"), Sample("p0001")]));

    [Fact]
    public void ARunRefusesAPseudonymRepeatedWithStrayWhitespace() =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, runSamples: [Sample("p0001"), Sample(" p0001 ")]));

    [Fact]
    public void ThePseudonymIsCaseSignificantSoPseudonymsDifferingOnlyByCaseAreTwoRunSamples()
    {
        // Opaque, so not case-folded: another facility's pseudonyms may differ only by case.
        var run = SequencingRunAggregate.Create(RunId, runSamples: [Sample("p0001"), Sample("P0001")]).Value;

        Assert.Equal(2, run.RunSamples.Count);
    }

    // --- run-sample ------------------------------------------------------------------

    [Fact]
    public void RunSampleRejectsAnEmptyPseudonym() => AssertValidationError(RunSample.Create("   "));

    [Fact]
    public void RunSampleKeepsItsLibraryClueAsWritten()
    {
        const string clue = "NextGENe parameter dump\r\n  MMCI_MOP_2024a  \r\n";

        Assert.Equal(clue, RunSample.Create("p0001", libraryClue: clue).Value.LibraryClue);
    }

    [Fact]
    public void ABlankLibraryClueIsNoClue() =>
        Assert.Null(RunSample.Create("p0001", libraryClue: " \r\n ").Value.LibraryClue);

    [Fact]
    public void RunSampleKeepsItsLibraryAndAnalysis()
    {
        var analysis = Analysis.Create("NextGENe").Value;

        var runSample = RunSample.Create("p0001", libraryId: new LibraryId("hypercap-mop-20240101"), analysis: analysis).Value;

        Assert.Equal(new LibraryId("hypercap-mop-20240101"), runSample.LibraryId);
        Assert.Same(analysis, runSample.Analysis);
    }

    // --- analysis --------------------------------------------------------------------

    [Fact]
    public void AnalysisRejectsEmptyPipelineName() => AssertValidationError(Analysis.Create("  "));

    [Fact]
    public void AnalysisMinimalConstructionStaysValid()
    {
        var analysis = Analysis.Create("NextGENe").Value;

        Assert.Empty(analysis.FileNames);
        Assert.Empty(analysis.FileRoles);
        Assert.Null(analysis.Quality);
    }

    [Fact]
    public void AnalysisKeepsItsFileNamesAsGiven()
    {
        string[] names = ["Reports/p0001_Mutation_Report1.vcf", "bamconversion.log", "p0001.bam"];

        var analysis = Analysis.Create("NextGENe", fileNames: names).Value;

        Assert.Equal(names, analysis.FileNames);
    }

    [Fact]
    public void AnalysisComputesEachFileRoleOnceInTheOrderOfItsFileNames()
    {
        var analysis = Analysis.Create(
            "NextGENe",
            fileNames:
            [
                "Reports/p0001_Coverage_Curve_Report1.txt",
                "Reports/p0001_Mutation_Report1.vcf",
                "Reports/p0001_Mutation_Report2.vcf",
                "bamconversion.log",
                "p0001.bam",
                "p0001.bam.bai",
                "p0001_realigned.bam",
            ]).Value;

        Assert.Equal([FileRole.CoverageReport, FileRole.Vcf, FileRole.Bam, FileRole.BamIndex], analysis.FileRoles);
    }

    [Theory]
    [InlineData("p0001.bam", FileRole.Bam)]
    [InlineData("p0001.BAM", FileRole.Bam)]
    [InlineData("p0001.bam.bai", FileRole.BamIndex)]
    [InlineData("p0001.bai", FileRole.BamIndex)]
    [InlineData("Reports/p0001_Mutation_Report1.vcf", FileRole.Vcf)]
    [InlineData("Reports/p0001_Mutation_Report1_Filtered.vcf", FileRole.VcfFiltered)]
    [InlineData("Reports/p0001_SummaryReport.pdf", FileRole.SummaryReport)]
    [InlineData("Reports/p0001_Coverage_Curve_Report1.txt", FileRole.CoverageReport)]
    [InlineData("Reports/p0001_Mutation_Report1.txt", FileRole.VariantReport)]
    public void AFileNameGivesTheRoleItsNameSays(string fileName, FileRole expected) =>
        Assert.Equal([expected], Analysis.Create("NextGENe", fileNames: [fileName]).Value.FileRoles);

    [Theory]
    [InlineData("Reports/p0001_Mutation_Report1_settings.txt")]
    [InlineData("Reports/p0001_Mutation_Report1_Filtered_settings.txt")]
    [InlineData("Reports/p0001_Coverage_Curve_Report1_Settings.txt")]
    [InlineData("Reports/p0001_Mutation_Report1_Statistics.txt")]
    [InlineData("Reports/p0001_Coverage_Curve_Report1_Statistics.txt")]
    [InlineData("p0001_StatInfo.txt")]
    [InlineData("p0001_Parameters.txt")]
    [InlineData("bamconversion.log")]
    public void TheFilesBesideAReportGiveNoRole(string fileName)
    {
        // The pipeline writes a `_settings` dump naming its .ini template next to every report, and a
        // `_Statistics` summary whose numbers are stored as quality metrics instead. Matching on the
        // report's name alone swept both up: 9222 rows, a fifth of the file table.
        var analysis = Analysis.Create("NextGENe", fileNames: [fileName]).Value;

        Assert.Equal([fileName], analysis.FileNames);
        Assert.Empty(analysis.FileRoles);
    }

    [Fact]
    public void AFileRoleComesFromTheFilesOwnNameNotItsFolder()
    {
        var analysis = Analysis.Create(
            "NextGENe",
            fileNames: ["Filtered/p0001.vcf", "Mutation_Report/notes.txt"]).Value;

        Assert.Equal([FileRole.Vcf], analysis.FileRoles);
    }

    // --- quality metrics -------------------------------------------------------------

    [Fact]
    public void QualityRejectsNegativeCounts()
    {
        AssertValidationError(QualityMetrics.Create(medianReadDepth: -1));
        AssertValidationError(QualityMetrics.Create(observedReadLength: -1));
    }

    [Fact]
    public void QualityKeepsBothMetricsItIsGiven()
    {
        var quality = QualityMetrics.Create(medianReadDepth: 524.81, observedReadLength: 75).Value;

        Assert.Equal(524.81, quality.MedianReadDepth);
        Assert.Equal(75, quality.ObservedReadLength);
    }

    // --- run -------------------------------------------------------------------------

    [Fact]
    public void SequencingRunRejectsEmptyRunId() => AssertValidationError(SequencingRunAggregate.Create(" "));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void SequencingRunRejectsNonPositiveLaneCount(int laneCount) =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, laneCount: laneCount));

    [Fact]
    public void SequencingRunKeepsItsLaneCount() =>
        Assert.Equal(4, SequencingRunAggregate.Create(RunId, laneCount: 4).Value.LaneCount);

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    public void SequencingRunRejectsOutOfRangeQ30(double percentageQ30) =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, percentageQ30: percentageQ30));

    [Fact]
    public void SequencingRunKeepsQ30() =>
        Assert.Equal(94.5, SequencingRunAggregate.Create(RunId, percentageQ30: 94.5).Value.PercentageQ30);

    [Theory]
    [InlineData(-0.1)]
    [InlineData(100.1)]
    public void SequencingRunRejectsOutOfRangeClustersPassingFilter(double percentage) =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, percentageClustersPassingFilter: percentage));

    [Fact]
    public void SequencingRunRejectsNegativeClusterCount() =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, clusterCountPassingFilter: -1));

    [Fact]
    public void SequencingRunRejectsNegativeClusterDensity() =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, clusterDensity: -0.1));

    [Fact]
    public void SequencingRunRejectsNegativeEstimatedYield() =>
        AssertValidationError(SequencingRunAggregate.Create(RunId, estimatedYield: -0.1));

    /// <summary>
    /// A count and a share of the same thing, kept apart: one instrument family states 26.9 million
    /// clusters, the other states 87%. Merged into one field, "87" would read as a cluster count.
    /// </summary>
    [Fact]
    public void SequencingRunKeepsClusterCountAndShareApart()
    {
        var run = SequencingRunAggregate.Create(
            RunId,
            clusterCountPassingFilter: 26_901_812,
            percentageClustersPassingFilter: 87.14986,
            clusterDensity: 233.356873,
            estimatedYield: 112.832085,
            completionStatus: "  CompletedAsPlanned ",
            errorDescription: "Flowcell  temperature out of range").Value;

        Assert.Equal(26_901_812L, run.ClusterCountPassingFilter);
        Assert.Equal(87.14986, run.PercentageClustersPassingFilter);
        Assert.Equal(233.356873, run.ClusterDensity);
        Assert.Equal(112.832085, run.EstimatedYield);
        Assert.Equal("CompletedAsPlanned", run.CompletionStatus);
        Assert.Equal("Flowcell temperature out of range", run.ErrorDescription);
    }

    // --- library: its key is its own ---------------------------------------------------

    [Fact]
    public void TheLibraryIdIsTheNameAndTheStartOfItsWindow() =>
        Assert.Equal(
            new LibraryId("hypercap-mop-20240101"),
            LibraryAggregate.Create("HyperCap MOP", availableFrom: new DateOnly(2024, 1, 1)).Value.Id);

    [Fact]
    public void ALibraryWithNoStartDateIsKeyedOnItsNameAlone() =>
        Assert.Equal(
            new LibraryId("trusight-oncology-500"),
            LibraryAggregate.Create("TruSight Oncology 500", availableTo: new DateOnly(2025, 12, 31)).Value.Id);

    [Fact]
    public void TwoVersionsOfOneNameAreTwoLibraries() =>
        Assert.NotEqual(
            LibraryAggregate.Create("HyperCap MOP", availableFrom: new DateOnly(2022, 1, 1)).Value.Id,
            LibraryAggregate.Create("HyperCap MOP", availableFrom: new DateOnly(2024, 1, 1)).Value.Id);

    [Theory]
    [InlineData("HyperCap  MOP")]
    [InlineData(" HyperCap/MOP ")]
    [InlineData("hypercap-mop")]
    [InlineData("HyperCap -- MOP")]
    public void TheLibraryIdIgnoresHowTheNameIsPunctuated(string name) =>
        Assert.Equal(new LibraryId("hypercap-mop"), LibraryAggregate.Create(name).Value.Id);

    [Fact]
    public void LibraryRejectsEmptyName() => AssertValidationError(LibraryAggregate.Create("  "));

    [Fact]
    public void LibraryRejectsANameWithNothingToKeyOn() => AssertValidationError(LibraryAggregate.Create("*** --"));

    [Fact]
    public void LibraryRejectsInvertedAvailabilityRange() =>
        AssertValidationError(LibraryAggregate.Create(
            "HyperCap",
            availableFrom: new DateOnly(2024, 1, 1),
            availableTo: new DateOnly(2023, 1, 1)));

    [Fact]
    public void LibraryAllowsOpenEndedAvailability() =>
        Assert.Null(LibraryAggregate.Create("HyperCap", availableFrom: new DateOnly(2024, 1, 1)).Value.AvailableTo);

    [Fact]
    public void LibraryRejectsNegativeInputAmount() =>
        AssertValidationError(LibraryAggregate.Create("HyperCap", inputAmount: -1));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void LibraryRejectsNonPositiveInsertSize(int insertSize) =>
        AssertValidationError(LibraryAggregate.Create("HyperCap", intendedInsertSize: insertSize));

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void LibraryRejectsNonPositiveReadLength(int readLength) =>
        AssertValidationError(LibraryAggregate.Create("HyperCap", intendedReadLength: readLength));

    // --- predictive mapping ------------------------------------------------------------

    [Fact]
    public void AMappingEntryHoldsBothNumbers()
    {
        var entry = PredictiveMappingAggregate.Create("p0001", "4-21").Value;

        Assert.Equal(new PseudonymizedPredictiveNumber("p0001"), entry.PseudonymizedPredictiveNumber);
        Assert.Equal("4-21", entry.PredictiveNumber);
    }

    [Fact]
    public void AMappingEntryRejectsAnEmptyPseudonym() =>
        AssertValidationError(PredictiveMappingAggregate.Create(" ", "4-21"));

    [Fact]
    public void AMappingEntryRejectsAnEmptyPredictiveNumber() =>
        AssertValidationError(PredictiveMappingAggregate.Create("p0001", " "));

    private static void AssertValidationError<T>(ErrorOr<T> result)
    {
        Assert.True(result.IsError);
        Assert.Equal(ErrorType.Validation, result.FirstError.Type);
    }
}
