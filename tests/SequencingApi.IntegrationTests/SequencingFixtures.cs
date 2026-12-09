using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain;
using SequencingApi.Domain.Common;
using SequencingApi.Domain.Libraries;
using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Domain.Runs;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// Ready-made aggregates for the HTTP tests, fed to the host through
/// <see cref="HeldSequencingDataSource"/>. Every optional field carries a distinct non-default value
/// on purpose: the projection and the response mapper are hand-written, so a dropped field is only
/// caught if the served value would notice it going missing.
/// </summary>
/// <remarks>
/// <see cref="Corpus"/> is one small source covering every case the read side distinguishes:
/// <list type="bullet">
/// <item><c>p0001</c> → <c>2029/5678</c>, sequenced in both runs: analysed with a library in the
/// MiSeq run, neither in the NextSeq run.</item>
/// <item><c>p0002</c> → <c>5678-29</c> — the same number as <c>p0001</c>, written the older MiSeq
/// way — linked to a library that is not stored, with an analysis that reported no quality.</item>
/// <item><c>p0003</c> → <c>ST12-23</c>, a number with no normalized form: found only verbatim.</item>
/// <item><c>p0004</c> → <c>2030/1</c>, a mapping entry with no sample folder.</item>
/// <item><c>p0009</c>, a sample folder with no mapping entry: stored, never served.</item>
/// </list>
/// </remarks>
internal static class SequencingFixtures
{
    public const string MiSeqRunId = "240104_M02340_0399_LCBRW";
    public const string NextSeqRunId = "240102_NB552710_0064_AHG7L";

    public static readonly LibraryId HyperCapId = new("hypercap-mop-20240101");

    public static RecordReadResult Corpus(params RecordReadError[] errors) => new(
        [
            MiSeqRun(
                RunSample.Create("p0001", libraryClue: "MMCI_MOP_2024a", libraryId: HyperCapId, analysis: FullAnalysis()).Value,
                RunSample.Create("p0003").Value,
                RunSample.Create("p0009", libraryId: HyperCapId).Value),
            NextSeqRun(
                RunSample.Create("p0001").Value,
                RunSample.Create("p0002", libraryId: new LibraryId("no-such-library"), analysis: Analysis.Create("NextGENe").Value).Value),
        ],
        [HyperCap()],
        [
            Mapping("p0001", "2029/5678"),
            Mapping("p0002", "5678-29"),
            Mapping("p0003", "ST12-23"),
            Mapping("p0004", "2030/1"),
        ],
        errors);

    public static LibraryAggregate HyperCap() =>
        LibraryAggregate.Create(
            "HyperCap MOP",
            availableFrom: new DateOnly(2024, 1, 1),
            availableTo: new DateOnly(2024, 12, 31),
            abbreviation: "HC",
            matchText: "MMCI_MOP_2024a",
            genes: ["BRCA1*", "BRCA2", "TP53"],
            inputAmount: 250,
            libraryPrepKit: "KAPA HyperPlus",
            pcrFree: false,
            targetEnrichmentKit: "KAPA HyperCap",
            umiPresent: true,
            intendedInsertSize: 350,
            intendedReadLength: 151).Value;

    public static Analysis FullAnalysis() =>
        Analysis.Create(
            "NextGENe",
            referenceGenome: "GRCh37",
            fileNames: ["p0001.bam", "p0001.bam.bai", "p0001_Filtered.vcf", "p0001_realigned.bam"],
            quality: QualityMetrics.Create(medianReadDepth: 640.32, observedReadLength: 151).Value).Value;

    /// <summary>A MiSeq run: one lane, a cluster count, a Q30.</summary>
    public static SequencingRunAggregate MiSeqRun(params RunSample[] runSamples) =>
        SequencingRunAggregate.Create(
            MiSeqRunId,
            instrumentId: "M02340",
            platform: "Illumina",
            sourceClass: "complete-runs",
            runDate: new DateOnly(2024, 1, 4),
            flowcellId: "000000000-LCBRW",
            laneCount: 1,
            experimentName: "HyperCap-EP-240103",
            percentageQ30: 94.7,
            clusterCountPassingFilter: 26_901_812,
            runSamples: runSamples).Value;

    /// <summary>A NextSeq run: four lanes, and the completion file's statistics.</summary>
    public static SequencingRunAggregate NextSeqRun(params RunSample[] runSamples) =>
        SequencingRunAggregate.Create(
            NextSeqRunId,
            instrumentId: "NB552710",
            platform: "Illumina",
            sourceClass: "nextseq",
            runDate: new DateOnly(2024, 1, 2),
            flowcellId: "AHG7LBGXV",
            laneCount: 4,
            experimentName: "TSO500_Run2024_9",
            percentageClustersPassingFilter: 87.14986,
            clusterDensity: 233.356873,
            estimatedYield: 112.832085,
            completionStatus: "CompletedAsPlanned",
            errorDescription: "Flowcell temperature out of range",
            runSamples: runSamples).Value;

    public static PredictiveMappingAggregate Mapping(string pseudonym, string predictiveNumber) =>
        PredictiveMappingAggregate.Create(pseudonym, predictiveNumber).Value;
}
