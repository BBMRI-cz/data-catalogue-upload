using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain;
using SequencingApi.Domain.Common;
using SequencingApi.Domain.Runs;
using SequencingApi.Infrastructure.DataSource.Mmci;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// End-to-end read of the miniature MMCI tree in <c>TestData/</c> (copied next to the test assembly).
/// </summary>
/// <remarks>
/// The fixture is built around the hazards the source survey says <em>will</em> happen rather than
/// might: a run filed under two subtypes, a sample sequenced three times, a sample folder with no
/// analysis, a folder the sample sheet never mentioned, and a libraries table whose newest version
/// dropped columns the older one carried. See <c>TestData/README.md</c>.
/// </remarks>
public sealed class MmciSequencingDataSourceTests
{
    private static readonly string TestDataPath = Path.Join(AppContext.BaseDirectory, "TestData");
    private static readonly string RunsPath = Path.Join(TestDataPath, "Runs");
    private static readonly string LibrariesPath = Path.Join(TestDataPath, "Libraries");
    private static readonly string MappingPath = Path.Join(TestDataPath, "MappingTable");

    private static RecordReadResult Read() =>
        new MmciSequencingDataSource(RunsPath, LibrariesPath, MappingPath).ReadRecords(default).Value;

    private static SequencingRunAggregate Run(RecordReadResult result, string runId) =>
        Assert.Single(result.Runs, run => run.Id.Value == runId);

    private static RunSample RunSample(RecordReadResult result, string runId, string pseudonym) =>
        Assert.Single(Run(result, runId).RunSamples, runSample => runSample.PseudonymizedPredictiveNumber.Value == pseudonym);

    private const string MiSeqRunId = "240104_M02340_0399_LCBRW";
    private const string MammaPrintRunId = "240430_M02340_0412_ABCDE";
    private const string NextSeqRunId = "240102_NB552710_0064_AHG7L";

    [Fact]
    public void ReadsEveryRunInTheYearTreeAndNothingOutsideIt()
    {
        var result = Read();

        // backups/, errors/ and logs/ are not part of the tree: an errors/ run is a raw copy of a run
        // that is already in the tree, so counting it would double-count the corpus.
        Assert.Equal(
            ["240102_NB552710_0064_AHG7L", "240104_M02340_0399_LCBRW", "240430_M02340_0412_ABCDE"],
            result.Runs.Select(run => run.Id.Value).Order());
    }

    [Fact]
    public void ARunFiledUnderTwoSubtypesIsKeptOnceAndTheDiscardedCopyIsReported()
    {
        var result = Read();

        Assert.Single(result.Runs, run => run.Id.Value == "240430_M02340_0412_ABCDE");

        // The complete-runs copy has the samples; the mamma-print copy is the empty leftover.
        var kept = Assert.Single(result.Runs, run => run.Id.Value == "240430_M02340_0412_ABCDE");
        Assert.Equal("complete-runs", kept.SourceClass);
        Assert.Contains(result.Errors, error => error.Reference.StartsWith("2024/MiSEQ/mamma-print", StringComparison.Ordinal));
    }

    [Fact]
    public void ReadsTheRunMetadataSpreadAcrossItsSeveralFiles()
    {
        var run = Assert.Single(Read().Runs, candidate => candidate.Id.Value == "240104_M02340_0399_LCBRW");

        Assert.Equal("M02340", run.InstrumentId);                           // RunInfo
        Assert.Equal("Illumina", run.Platform);
        Assert.Equal("complete-runs", run.SourceClass);                     // the folder level
        Assert.Equal(new DateOnly(2024, 1, 4), run.RunDate);
        Assert.Equal("000000000-LCBRW", run.FlowcellId);
        Assert.Equal(1, run.LaneCount);
        Assert.Equal("HyperCap-EP-240103", run.ExperimentName);             // sample sheet
        Assert.Equal(95.9, run.PercentageQ30);                              // AnalysisLog
    }

    [Fact]
    public void ARunWithoutAnAnalysisLogSimplyHasNoQ30()
    {
        // Only the MiSeq control software writes one; three runs in ten do not have it at all.
        var run = Assert.Single(Read().Runs, candidate => candidate.Id.Value == "240102_NB552710_0064_AHG7L");

        Assert.Null(run.PercentageQ30);
    }

    [Fact]
    public void TheLaneCountIsTheRunsOwn()
    {
        var result = Read();

        Assert.Equal(1, Run(result, MiSeqRunId).LaneCount);
        Assert.Equal(4, Run(result, NextSeqRunId).LaneCount);
    }

    [Fact]
    public void ASampleSequencedInThreeRunsIsARunSampleInEachOfThem()
    {
        // Re-sequencing is routine: one pseudonym, one run-sample per run, nothing grouping them but
        // the pseudonym itself.
        var result = Read();

        Assert.Equal(
            [NextSeqRunId, MiSeqRunId, MammaPrintRunId],
            result.Runs
                .Where(run => run.RunSamples.Any(runSample => runSample.PseudonymizedPredictiveNumber.Value == "p0001"))
                .Select(run => run.Id.Value));
    }

    [Fact]
    public void EveryMappingEntryIsReadAsWritten()
    {
        var result = Read();

        // The tree only ever knows the pseudonym; this is the join to the patient service.
        Assert.Equal(
            [("p0001", "4-21"), ("p0009", "79-21"), ("p0050", "84-21")],
            result.PredictiveMappings.Select(mapping => (mapping.PseudonymizedPredictiveNumber.Value, mapping.PredictiveNumber)));

        // p0002 is deliberately absent from the mapping - its run-sample is still read.
        RunSample(result, MiSeqRunId, "p0002");
    }

    [Fact]
    public void ADuplicatePseudonymInTheMappingKeepsTheFirstEntryAndIsReported()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Join(directory, "predictive.json"), """
                {
                    "predictive": [
                        { "predictive_number": "4-21", "pseudo_number": "p0001" },
                        { "predictive_number": "5-21", "pseudo_number": "p0001" }
                    ]
                }
                """);

            var result = new MmciSequencingDataSource(RunsPath, LibrariesPath, directory).ReadRecords(default).Value;

            var mapping = Assert.Single(result.PredictiveMappings);
            Assert.Equal("4-21", mapping.PredictiveNumber);
            Assert.Contains(result.Errors, error => error.Reason.Contains("duplicate pseudo_number", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void ASampleFolderWithNoAnalysisIsARunSampleWithNone()
    {
        // "Folder exists" does not mean "was analysed" - most of the corpus is reads only, and the
        // model has to be able to say so rather than dropping the sample or inventing an error.
        var runSample = RunSample(Read(), MiSeqRunId, "p0002");

        Assert.Null(runSample.Analysis);
    }

    [Fact]
    public void AFolderTheSampleSheetDoesNotListIsStillARunSample()
    {
        // The folder, not the sheet, says what a run holds; #152 dropped the skip of empty, unlisted
        // folders along with the reads it judged them by.
        var result = Read();

        Assert.Null(RunSample(result, MiSeqRunId, "p0003").Analysis);
        Assert.DoesNotContain(result.Errors, error => error.Reference.EndsWith("p0003", StringComparison.Ordinal));
    }

    /// <summary>
    /// A sheet that lists one sample twice must cost that repeat and nothing else. The natural
    /// <c>ToDictionary</c> threw here, and because nothing in the read path catches, the whole
    /// ingest ended with no record persisted at all — so this pins the surrounding runs too.
    /// </summary>
    [Fact]
    public void ASampleListedTwiceInTheSheetIsReportedAndCostsNothingElse()
    {
        var result = Read();

        Assert.Contains(
            result.Errors,
            error => error.Reference.EndsWith("p0001", StringComparison.Ordinal)
                && error.Reason.Contains("more than once", StringComparison.OrdinalIgnoreCase));

        // The duplicate is dropped, not turned into a second run-sample...
        RunSample(result, MiSeqRunId, "p0001");

        // ...and every other run in the tree still read, which is the half that was actually at risk.
        Assert.Equal(3, result.Runs.Count);
        Assert.Equal(7, result.Runs.Sum(run => run.RunSamples.Count));
    }

    [Fact]
    public void NextSeqStopsAtRawReads()
    {
        var run = Run(Read(), NextSeqRunId);

        Assert.All(run.RunSamples, runSample => Assert.Null(runSample.Analysis));
    }

    [Fact]
    public void ReadsTheAnalysisWithItsFileNamesRolesAndQualityMetrics()
    {
        var analysis = RunSample(Read(), MiSeqRunId, "p0001").Analysis;

        Assert.NotNull(analysis);
        Assert.Equal("NextGENe", analysis!.PipelineName);
        // Translated from the loaded reference file to the accession the catalogue accepts, and
        // taken from the line under the [Reference File(s)] marker rather than from a key match —
        // the path opens with a drive letter, and "Reference Length" is a measurement, not a build.
        Assert.Equal("GRCh37", analysis.ReferenceGenome);

        // Every file the Analysis/ folder holds, at any depth, named relative to it, in path order.
        Assert.Equal(
            [
                "Reports/p0001_Coverage_Curve_Report1.txt",
                "Reports/p0001_Coverage_Curve_Report1_Settings.txt",
                "Reports/p0001_Coverage_Curve_Report1_Statistics.txt",
                "Reports/p0001_Mutation_Report1.txt",
                "Reports/p0001_Mutation_Report1.vcf",
                "Reports/p0001_Mutation_Report1_Filtered.vcf",
                "Reports/p0001_Mutation_Report1_Filtered_settings.txt",
                "Reports/p0001_Mutation_Report1_Statistics.txt",
                "Reports/p0001_Mutation_Report1_settings.txt",
                "Reports/p0001_SummaryReport.pdf",
                "bamconversion.log",
                "p0001.bam",
                "p0001.bam.bai",
                "p0001_Parameters.txt",
                "p0001_StatInfo.txt",
            ],
            analysis.FileNames);

        // Each role once, in the order of the files' paths - Reports/ sorts before the BAM. The
        // conversion log gives no role, nor do the `_Statistics` summaries (their numbers are stored as
        // quality metrics) or the `_settings` dumps the pipeline writes beside every report, naming
        // the .ini template it used: a role match on the report name alone swept those up, 9222 files
        // in the production corpus.
        Assert.Equal(
            [
                FileRole.CoverageReport, FileRole.VariantReport, FileRole.Vcf, FileRole.VcfFiltered,
                FileRole.SummaryReport, FileRole.Bam, FileRole.BamIndex,
            ],
            analysis.FileRoles);
    }

    [Fact]
    public void QualityMetricsComeThroughTheCommaDecimalWindows1250Reports()
    {
        var quality = RunSample(Read(), MiSeqRunId, "p0001").Analysis!.Quality;
        Assert.NotNull(quality);

        // Read off the tab-separated coverage report through its decimal comma, undiminished.
        Assert.Equal(640.32, quality!.MedianReadDepth);
        Assert.Equal(151, quality.ObservedReadLength);

        // The alignment summary states an "Average Coverage" of its own — a mean over the whole
        // reference, not over the target. The target figure is the one that must survive.
        Assert.NotEqual(9, quality.MedianReadDepth);
    }

    [Fact]
    public void TheLibraryResolvesFromTheAnalysisParametersFileWhichIsKeptAsTheClue()
    {
        var runSample = RunSample(Read(), MiSeqRunId, "p0001");

        Assert.Equal(new LibraryId("hypercap-mop-20240101"), runSample.LibraryId);

        // The whole file, as the matcher read it, so the match can be checked against its evidence.
        Assert.NotNull(runSample.LibraryClue);
        Assert.StartsWith("NextGENe parameter dump", runSample.LibraryClue, StringComparison.Ordinal);
        Assert.Contains("MMCI_MOP_2024a", runSample.LibraryClue, StringComparison.Ordinal);
    }

    [Fact]
    public void TheNewestLibrariesVersionWinsButBackFillsTheColumnsItDropped()
    {
        var result = Read();

        Assert.Equal(
            [new LibraryId("hypercap-mop-20240101"), new LibraryId("trusight-oncology-500-20210101")],
            result.Libraries.Select(library => library.Id));

        // Newest version: the 2024 window.
        var library = result.Libraries[0];
        Assert.Equal("HyperCap MOP", library.Name);
        Assert.Equal("HC", library.Abbreviation);
        Assert.Equal("MMCI_MOP_2024a", library.MatchText);
        Assert.Equal(new DateOnly(2024, 1, 1), library.AvailableFrom);
        Assert.Equal(["BRCA1", "BRCA2", "TP53"], library.Genes);
        Assert.Equal("KAPA HyperPlus", library.LibraryPrepKit);
        Assert.False(library.PcrFree);
        Assert.True(library.UmiPresent);

        // ...but the three columns only the older file carries are still stored.
        Assert.Equal(250, library.InputAmount);
        Assert.Equal(350, library.IntendedInsertSize);
        Assert.Equal(151, library.IntendedReadLength);
    }

    [Fact]
    public void ALibraryIsResolvedFromTheExperimentNameWhenThereIsNoParametersFile()
    {
        // NextSeq has no analysis and therefore no parameters file; "TSO500_Run2024_9" is all there is.
        var runSample = RunSample(Read(), NextSeqRunId, "p0009");

        Assert.Equal(new LibraryId("trusight-oncology-500-20210101"), runSample.LibraryId);
        Assert.Null(runSample.LibraryClue);
    }

    [Fact]
    public void ALibraryThatCannotBeResolvedLeavesTheRunSampleWithout()
    {
        // The mamma-print run's "MP_18_2024" has no MammaPrint row in this libraries table.
        Assert.Null(RunSample(Read(), MammaPrintRunId, "p0050").LibraryId);
    }

    [Fact]
    public void TwoLibraryRowsGivingTheSameIdAreReportedAndTheFirstIsKept()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            // The same name and start date twice, spelled a little differently - one library to the
            // table's reader, listed twice.
            File.WriteAllText(Path.Join(directory, "LibrariesV250101.csv"), """
                Panel;Text in parameters;Availability Date Range;Genes (*all coding regions covered)
                HyperCap MOP;MMCI_MOP_2024a;1.1.2024 - 31.12.2025;BRCA1
                HyperCap  MOP;MMCI_MOP_2024b;1.1.2024 - 31.12.2025;TP53
                """);

            var result = new MmciSequencingDataSource(RunsPath, directory, MappingPath).ReadRecords(default).Value;

            var library = Assert.Single(result.Libraries);
            Assert.Equal(new LibraryId("hypercap-mop-20240101"), library.Id);
            Assert.Equal(["BRCA1"], library.Genes);
            Assert.Contains(
                result.Errors,
                error => error.Reason.Contains("hypercap-mop-20240101", StringComparison.Ordinal)
                    && error.Reason.Contains("more than once", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AMissingRootDirectoryFailsLoudlyRatherThanLookingLikeAnEmptyIngest()
    {
        var result = new MmciSequencingDataSource(
            Path.Join(RunsPath, "does-not-exist"), LibrariesPath, MappingPath).ReadRecords(default);

        Assert.True(result.IsError);
        Assert.Equal("Sequencing.DirectoryMissing", result.FirstError.Code);
    }

    [Fact]
    public void ATreeWithNoRunsFailsLoudlyToo()
    {
        var empty = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var result = new MmciSequencingDataSource(empty, LibrariesPath, MappingPath).ReadRecords(default);

            Assert.True(result.IsError);
            Assert.Equal("Sequencing.NoRuns", result.FirstError.Code);
        }
        finally
        {
            Directory.Delete(empty);
        }
    }

    /// <summary>
    /// The mapping table is the one auxiliary input that is not optional. Every ingest replaces the
    /// stored mapping, so tolerating its absence would erase the only route the patient data joins on.
    /// </summary>
    [Fact]
    public void AMissingMappingTableRefusesTheIngestRatherThanErasingThePredictiveNumbers()
    {
        var result = new MmciSequencingDataSource(RunsPath, LibrariesPath, "no-such-mapping-directory")
            .ReadRecords(default);

        Assert.True(result.IsError);
        Assert.Equal("Sequencing.MappingTableMissing", result.FirstError.Code);
        Assert.Contains("cannot proceed", result.FirstError.Description, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void AMappingTableThatParsesToNothingIsRefusedOnTheSameGrounds()
    {
        var directory = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllText(Path.Join(directory, "predictive.json"), """{"predictive":[]}""");

            var result = new MmciSequencingDataSource(RunsPath, LibrariesPath, directory).ReadRecords(default);

            Assert.True(result.IsError);
            Assert.Equal("Sequencing.MappingTableEmpty", result.FirstError.Code);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void AMissingLibrariesTableCostsTheLibrariesAndNothingElse()
    {
        var result = new MmciSequencingDataSource(RunsPath, "no-such-libraries-directory", MappingPath)
            .ReadRecords(default);

        Assert.False(result.IsError);
        Assert.Empty(result.Value.Libraries);
        Assert.Equal(3, result.Value.Runs.Count);
        Assert.All(
            result.Value.Runs.SelectMany(run => run.RunSamples),
            runSample => Assert.Null(runSample.LibraryId));
    }

    [Fact]
    public void EveryReportedFailureNamesTheSourceItCameFrom()
    {
        var result = Read();

        Assert.All(result.Errors, error => Assert.StartsWith("mmci:", error.Source, StringComparison.Ordinal));
    }
}
