using SequencingApi.Infrastructure.Mapping;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// The persistence mappers, field by field. They are hand-written and one-way, and some of what they
/// store is never served - a library's name, window and match text, a run-sample's library clue - so
/// no endpoint test would notice one of those going missing. The fixtures set every field to a
/// distinct value for exactly this.
/// </summary>
public sealed class MapperTests
{
    [Fact]
    public void ALibraryIsStoredWithEveryField()
    {
        var entity = LibraryMapper.ToEntity(SequencingFixtures.HyperCap());

        Assert.Equal("hypercap-mop-20240101", entity.LibraryId);
        Assert.Equal("HyperCap MOP", entity.Name);
        Assert.Equal("HC", entity.Abbreviation);
        Assert.Equal("MMCI_MOP_2024a", entity.MatchText);
        Assert.Equal(new DateOnly(2024, 1, 1), entity.AvailableFrom);
        Assert.Equal(new DateOnly(2024, 12, 31), entity.AvailableTo);
        Assert.Equal(["BRCA1*", "BRCA2", "TP53"], entity.Genes);
        Assert.Equal(250, entity.InputAmount);
        Assert.Equal("KAPA HyperPlus", entity.LibraryPrepKit);
        Assert.False(entity.PcrFree);
        Assert.Equal("KAPA HyperCap", entity.TargetEnrichmentKit);
        Assert.True(entity.UmiPresent);
        Assert.Equal(350, entity.IntendedInsertSize);
        Assert.Equal(151, entity.IntendedReadLength);
    }

    [Fact]
    public void ARunSampleKeepsItsClueAndLibraryAndKeysItsAnalysisLikeItself()
    {
        var run = SequencingFixtures.MiSeqRun(
            Domain.Runs.RunSample.Create(
                "p0001",
                libraryClue: "MMCI_MOP_2024a",
                libraryId: SequencingFixtures.HyperCapId,
                analysis: SequencingFixtures.FullAnalysis()).Value);

        var runSample = Assert.Single(SequencingRunMapper.ToEntity(run).RunSamples);

        Assert.Equal(SequencingFixtures.MiSeqRunId, runSample.RunId);
        Assert.Equal("p0001", runSample.PseudonymizedPredictiveNumber);
        Assert.Equal("MMCI_MOP_2024a", runSample.LibraryClue);
        Assert.Equal("hypercap-mop-20240101", runSample.LibraryId);

        var analysis = runSample.Analysis!;
        Assert.Equal((SequencingFixtures.MiSeqRunId, "p0001"), (analysis.RunId, analysis.PseudonymizedPredictiveNumber));
        Assert.Equal("NextGENe", analysis.PipelineName);
        Assert.Equal("GRCh37", analysis.ReferenceGenome);
        Assert.Equal(["p0001.bam", "p0001.bam.bai", "p0001_Filtered.vcf", "p0001_realigned.bam"], analysis.FileNames);
        Assert.Equal(["bam", "bam_index", "vcf_filtered"], analysis.FileRoles);   // stored as served

        var quality = analysis.Quality!;
        Assert.Equal((SequencingFixtures.MiSeqRunId, "p0001"), (quality.RunId, quality.PseudonymizedPredictiveNumber));
        Assert.Equal(640.32, quality.MedianReadDepth);
        Assert.Equal(151, quality.ObservedReadLength);
    }

    [Fact]
    public void ARunSampleWithoutALibraryOrAnAnalysisStoresNeither()
    {
        var run = SequencingFixtures.MiSeqRun(Domain.Runs.RunSample.Create("p0003").Value);

        var runSample = Assert.Single(SequencingRunMapper.ToEntity(run).RunSamples);

        Assert.Null(runSample.LibraryClue);
        Assert.Null(runSample.LibraryId);
        Assert.Null(runSample.Analysis);
    }

    [Fact]
    public void AMappingEntryIsStoredWithItsNormalizedNumber()
    {
        var entity = PredictiveMappingMapper.ToEntity(SequencingFixtures.Mapping("p0002", "5678-29"));

        Assert.Equal("p0002", entity.PseudonymizedPredictiveNumber);
        Assert.Equal("5678-29", entity.PredictiveNumber);
        Assert.Equal("2029-5678", entity.NormalizedPredictiveNumber);
    }
}
