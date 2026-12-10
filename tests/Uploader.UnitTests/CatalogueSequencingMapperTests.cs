using Uploader.Application.Abstractions;
using Uploader.Application.Dtos;
using Uploader.Application.Mapping;
using Uploader.Domain.Common;
using Xunit;

namespace Uploader.UnitTests;

/// <summary>
/// The sequencing API's model straight to the catalogue's FAIR Genomes rows: cardinality, the fields
/// that are carried, the ones deliberately left behind, and the identifiers. The recorded-payload half
/// lives in <c>Uploader.IntegrationTests.SequencingFetchTests</c>; these start from a built DTO. The
/// sample pseudonym is the fake map's <c>mmci_sample_&lt;id&gt;</c>, so an assertion on the biospecimen
/// reference states both that it was substituted and which sample it was substituted from. The
/// ontology values go through a real <see cref="TermResolver"/> over <see cref="LiveTerms"/> and
/// today's rules.
/// </summary>
public sealed class CatalogueSequencingMapperTests
{
    private const string SamplePseudonym = "mmci_sample_S1";
    private const string BiospecimenPseudonym = "mmci_biospecimen_S1";

    [Fact]
    public void SeveralSamplesAndRunsEachBecomeAPreparation()
    {
        var dto = new SequencingDto
        {
            Samples =
            [
                Sample("p0001", Run("R1"), Run("R2")),
                Sample("p0002", Run("R1"), Run("R3")),
            ],
        };

        var preparations = Map(dto).SamplePreparations;

        // Two samples sequenced twice each: four preparations, none collapsed onto another. Note R1 is
        // shared, so the run alone would not tell the first sample's from the second's.
        Assert.Equal(4, preparations.Count);
        Assert.Equal(4, preparations.Select(prep => prep.SampleprepIdentifier).Distinct().Count());
        Assert.Equal(
            ["sampleprep_p0001_R1", "sampleprep_p0001_R2", "sampleprep_p0002_R1", "sampleprep_p0002_R3"],
            preparations.Select(prep => prep.SampleprepIdentifier).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void EmptySamplesProducesNoPreparations()
    {
        // A predictive number the source does not know. It has nothing for the catalogue - no
        // aggregate, so nothing is planned for it - rather than the empty placeholder preparation the
        // previous mapper manufactured.
        var dto = new SequencingDto { PredictiveNumber = "PRED1", Samples = [] };

        Assert.False(CatalogueSequencingMapper.HasPreparations(dto));
        Assert.Empty(Map(dto).SamplePreparations);
    }

    [Theory]
    [InlineData("mamma-print", "MammaPrint-240515")]   // the subtype alone gives it away
    [InlineData("complete-runs", "MP_18_2024")]        // filed with the complete runs: only the name does
    [InlineData("complete-runs", "mp_18_2024")]
    public void MammaPrintRunsAreLeftOut(string sourceClass, string experimentName)
    {
        var mammaPrint = Run("R2") with { SourceClass = sourceClass, ExperimentName = experimentName };

        var preparations = Map(new SequencingDto { Samples = [Sample("p0001", Run("R1"), mammaPrint)] })
            .SamplePreparations;

        Assert.Equal(["sampleprep_p0001_R1"], preparations.Select(prep => prep.SampleprepIdentifier));
    }

    /// <summary>
    /// A number sequenced only for MammaPrint has nothing for the catalogue, so the handler builds no
    /// aggregate for it and the planner deletes what an earlier run published under it.
    /// </summary>
    [Fact]
    public void ANumberSequencedOnlyForMammaPrintHasNoPreparations()
    {
        var dto = new SequencingDto
        {
            Samples = [Sample("p0001", Run("R1") with { SourceClass = "mamma-print" })],
        };

        Assert.False(CatalogueSequencingMapper.HasPreparations(dto));
        Assert.True(CatalogueSequencingMapper.HasPreparations(
            new SequencingDto { Samples = [Sample("p0001", Run("R1"))] }));
    }

    [Theory]
    [InlineData("complete-runs", "HyperCap-EP-240103")]
    [InlineData("nextseq", "TSO500_Run2024_9")]
    [InlineData("missing-analysis", null)]
    public void OtherRunsAreKept(string sourceClass, string? experimentName)
    {
        var run = Run("R1") with { SourceClass = sourceClass, ExperimentName = experimentName };

        Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }).SamplePreparations);
    }

    [Fact]
    public void StarredLibraryGenesAreFullySequencedAndTheRestPartially()
    {
        var prep = PreparationWithGenes("BRCA1*", "TP53", "ALK*");

        // The libraries table stars a gene whose coding regions are all covered. The star is not part
        // of the HGNC symbol, so the gene-star rule takes it off - "BRCA1*" is not a term. Each list is
        // ordered, so the fingerprint does not follow the libraries table's order.
        Assert.Equal(["ALK", "BRCA1"], prep.FullySequencedGenes);
        Assert.Equal(["TP53"], prep.PartiallySequencedGenes);
    }

    /// <summary>
    /// The star decides the list, so a starred gene reaches the resolver as served - star and all - and
    /// a miss is recorded that way, under the list it was placed in.
    /// </summary>
    [Fact]
    public void AGeneThatIsNotATermIsLeftOutAndRecordedAsServed()
    {
        var misses = new List<UnmappedValue>();
        var run = Run("R1") with
        {
            Library = new LibraryDto
            {
                Genes = ["BRCA1*", "NOTAGENE1*", "TP53", "NOTAGENE2"],
            },
        };

        var prep = MapOne(run, misses);

        Assert.Equal(["BRCA1"], prep.FullySequencedGenes);
        Assert.Equal(["TP53"], prep.PartiallySequencedGenes);
        Assert.Equal(
            [
                new UnmappedValue(new(OntologyFields.FullySequencedGenes, "NOTAGENE1*", TermContext.Empty), TermHints.Empty),
                new UnmappedValue(new(OntologyFields.PartiallySequencedGenes, "NOTAGENE2", TermContext.Empty), TermHints.Empty),
            ],
            misses);
    }

    [Fact]
    public void AGeneListWithoutStarsIsAllPartial()
    {
        var prep = PreparationWithGenes("BRCA1", "BRCA2");

        Assert.Null(prep.FullySequencedGenes);
        Assert.Equal(["BRCA1", "BRCA2"], prep.PartiallySequencedGenes);
    }

    [Fact]
    public void AStrayStarIsNotAGene()
    {
        var prep = PreparationWithGenes("BRCA1*", "*");

        Assert.Equal(["BRCA1"], prep.FullySequencedGenes);
        Assert.Null(prep.PartiallySequencedGenes);
    }

    private static SamplePreparationRecord PreparationWithGenes(params string[] genes)
    {
        var run = Run("R1") with
        {
            Library = new LibraryDto
            {
                Genes = genes,
            },
        };

        return Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }).SamplePreparations);
    }

    [Theory]
    [InlineData(640.32, 640)]
    [InlineData(640.5, 640)]   // banker's rounding, Math.Round's default: .5 goes to the even neighbour
    [InlineData(641.5, 642)]
    [InlineData(null, null)]
    public void MedianReadDepthIsRounded(double? served, int? expected)
    {
        var quality = served is null ? null : new QualityMetricsDto { MedianReadDepth = served };
        var run = Run("R1") with { Analysis = new AnalysisDto { PipelineName = "NextGENe", Quality = quality } };

        var prep = Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }).SamplePreparations);

        Assert.Equal(expected, prep.Sequencing!.MedianReadDepth);
    }

    /// <summary>The pipeline computes the quality, while FAIR states it on the sequencing.</summary>
    [Fact]
    public void QualityComesFromTheRunSamplesAnalysis()
    {
        var run = Run("R1") with
        {
            Analysis = new AnalysisDto
            {
                PipelineName = "NextGENe",
                Quality = new QualityMetricsDto { MedianReadDepth = 120.0, ObservedReadLength = 151 },
            },
        };

        var sequencing = Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }).SamplePreparations)
            .Sequencing!;

        Assert.Equal(120, sequencing.MedianReadDepth);
        Assert.Equal(151, sequencing.ObservedReadLength);
    }

    /// <summary>
    /// The source serves at most one analysis per run-sample; FAIR hangs a list off the sequencing, so
    /// it becomes that list's one entry, under the plain identifier.
    /// </summary>
    [Fact]
    public void TheAnalysisIsTheSequencingsOneAnalysis()
    {
        var run = Run("R1") with
        {
            Analysis = new AnalysisDto { PipelineName = "NextGENe", ReferenceGenome = "GRCh37" },
        };

        var sequencing = Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }).SamplePreparations)
            .Sequencing!;

        var analysis = Assert.Single(sequencing.Analyses);
        Assert.Equal("NextGENe", analysis.BioinformaticProtocolUsed);
        Assert.Equal("analysis_p0001_R1", analysis.AnalysisIdentifier);
        Assert.Equal(sequencing.SequencingIdentifier, analysis.BelongsToSequencing);
    }

    [Fact]
    public void AnalysisFileRolesBecomeTheFormatsTheOutputsAreStoredIn()
    {
        var run = Run("R1") with
        {
            Analysis = new AnalysisDto { PipelineName = "NextGENe", FileRoles = ["vcf", "vcf_filtered", "bam"] },
        };

        var analysis = Assert.Single(
            Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }).SamplePreparations)
                .Sequencing!.Analyses);

        // v2 has nowhere to put a file, so an output survives only as its format - and both vcf
        // roles are the same format, so three roles become two terms.
        Assert.Equal(["BAM", "VCF"], analysis.DataFormatsStored);
    }

    /// <summary>
    /// <c>other</c> is the sequencing API's escape hatch for an artifact it does not recognise, so it
    /// has no format on purpose and is not reported; a role nobody has mapped is. An analysis with no
    /// format left leaves the list out of the row.
    /// </summary>
    [Fact]
    public void AFileRoleWithNoFormatIsLeftOutAndOnlyAnUnknownOneIsRecorded()
    {
        var misses = new List<UnmappedValue>();
        var run = Run("R1") with
        {
            Analysis = new AnalysisDto { PipelineName = "NextGENe", FileRoles = ["other", "cram"] },
        };

        var analysis = Assert.Single(MapOne(run, misses).Sequencing!.Analyses);

        Assert.Null(analysis.DataFormatsStored);
        Assert.Equal([new UnmappedValue(new(OntologyFields.DataFormatsStored, "cram", TermContext.Empty), TermHints.Empty)], misses);
    }

    /// <summary>The pipelines write aliases; the ontology carries the builds.</summary>
    [Theory]
    [InlineData("hg19", "GRCh37")]
    [InlineData("GRCh38", "GRCh38")]   // already a term, used as served
    public void AReferenceGenomeAliasBecomesItsBuild(string alias, string term)
    {
        var run = Run("R1") with { Analysis = new AnalysisDto { PipelineName = "NextGENe", ReferenceGenome = alias } };

        Assert.Equal(term, Assert.Single(MapOne(run).Sequencing!.Analyses).ReferenceGenomeUsed);
    }

    [Fact]
    public void AReferenceGenomeNoRuleKnowsIsLeftOutAndRecorded()
    {
        var misses = new List<UnmappedValue>();
        var run = Run("R1") with
        {
            Analysis = new AnalysisDto { PipelineName = "NextGENe", ReferenceGenome = "T2T-CHM13" },
        };

        var analysis = Assert.Single(MapOne(run, misses).Sequencing!.Analyses);

        Assert.Null(analysis.ReferenceGenomeUsed);
        Assert.Equal("NextGENe", analysis.BioinformaticProtocolUsed);
        Assert.Equal(
            [new UnmappedValue(new(OntologyFields.ReferenceGenomeUsed, "T2T-CHM13", TermContext.Empty), TermHints.Empty)], misses);
    }

    [Fact]
    public void AKitThatIsALiveTermIsCarriedAsServed()
    {
        var misses = new List<UnmappedValue>();

        var prep = MapOne(WithKits("KAPA HyperPlus", "KAPA HyperCap"), misses);

        Assert.Equal("KAPA HyperPlus", prep.LibraryPreparationKit);
        Assert.Equal("KAPA HyperCap", prep.TargetEnrichmentKit);
        Assert.Empty(misses);
    }

    /// <summary>
    /// The two kit names MMCI's libraries table writes that the catalogue has no term for. They used to
    /// be fingerprinted and then dropped by the gateway, so a term arriving later never re-sent the
    /// preparation; now they are left out before the fingerprint and reported.
    /// </summary>
    [Theory]
    [InlineData("KAPA HyperPlus Kit")]
    [InlineData("TruSight Oncology 500 Assay")]
    public void AKitThatIsNotATermIsLeftOutAndRecorded(string kit)
    {
        var misses = new List<UnmappedValue>();

        var prep = MapOne(WithKits(kit, "KAPA HyperCap"), misses);

        Assert.Null(prep.LibraryPreparationKit);
        Assert.Equal("KAPA HyperCap", prep.TargetEnrichmentKit);   // the rest of the row still goes out
        Assert.Equal(new UnmappedValue(new(OntologyFields.LibraryPreparationKit, kit, TermContext.Empty), TermHints.Empty), Assert.Single(misses));
    }

    [Fact]
    public void MissingLibraryPreparationLeavesPrepFieldsNull()
    {
        var prep = Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", Run("R1"))] }).SamplePreparations);

        // The preparation still exists and is identified — the run happened, the library table just did
        // not resolve.
        Assert.Equal("sampleprep_p0001_R1", prep.SampleprepIdentifier);
        Assert.Equal(BiospecimenPseudonym, prep.BelongsToBiospecimen);
        Assert.Null(prep.InputAmount);
        Assert.Null(prep.LibraryPreparationKit);
        Assert.Null(prep.TargetEnrichmentKit);
        Assert.Null(prep.FullySequencedGenes);
        Assert.Null(prep.PartiallySequencedGenes);
        Assert.Null(prep.UmisPresent);
    }

    [Fact]
    public void UnknownRunLeavesRunMetadataNull()
    {
        // Samples reference runs by identity with no foreign key, so the source can serve a run it holds
        // no metadata for. Only the id is guaranteed.
        var prep = Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", Run("R1"))] }).SamplePreparations);

        var sequencing = prep.Sequencing!;
        Assert.Equal("p0001_R1", sequencing.SequencingIdentifier);
        Assert.Null(sequencing.SequencingDate);
        Assert.Null(sequencing.SequencingPlatform);
        Assert.Null(sequencing.SequencingInstrumentModel);
        Assert.Equal("Illumina Sequencing", sequencing.SequencingMethod);   // a constant, not run metadata
        Assert.Null(sequencing.PercentageQ30);
        Assert.Null(sequencing.OtherQualityMetrics);
        Assert.Empty(sequencing.Analyses);
    }

    /// <summary>
    /// The platform and the instrument serial go to the resolver as served: neither is a term, so the
    /// mapping file turns each into one - the platform's name, and the serial's instrument model.
    /// </summary>
    [Fact]
    public void TheRunsPlatformAndSerialBecomeTerms()
    {
        var misses = new List<UnmappedValue>();
        var run = Run("R1") with { Platform = "Illumina", InstrumentId = "NB552710" };

        var sequencing = MapOne(run, misses).Sequencing!;

        Assert.Equal("Illumina platform", sequencing.SequencingPlatform);
        Assert.Equal("Illumina NextSeq 550", sequencing.SequencingInstrumentModel);
        Assert.Empty(misses);
    }

    /// <summary>
    /// A NovaSeq serial and a vendor nobody has named a platform for: no entry decides them, so both are
    /// left out of a row that still goes out, and reported.
    /// </summary>
    [Fact]
    public void APlatformAndSerialNoEntryKnowsAreLeftOutAndRecorded()
    {
        var misses = new List<UnmappedValue>();
        var run = Run("R1") with { RunDate = "2024-01-04", Platform = "Element", InstrumentId = "A00123" };

        var sequencing = MapOne(run, misses).Sequencing!;

        Assert.Null(sequencing.SequencingPlatform);
        Assert.Null(sequencing.SequencingInstrumentModel);
        Assert.Equal("2024-01-04", sequencing.SequencingDate);
        Assert.Equal(
            [
                new UnmappedValue(new(OntologyFields.SequencingPlatform, "Element", TermContext.Empty), TermHints.Empty),
                new UnmappedValue(new(OntologyFields.SequencingInstrumentModel, "A00123", TermContext.Empty), TermHints.Empty),
            ],
            misses);
    }

    /// <summary>
    /// Worked out in our code rather than looked up - every MMCI run is Illumina sequencing by
    /// synthesis - but still only sent as a live term: a catalogue that drops it shows it on the
    /// unmapped list instead of rejecting the row.
    /// </summary>
    [Fact]
    public void ASequencingMethodTheCatalogueDoesNotListIsAMiss()
    {
        var misses = new List<UnmappedValue>();
        var terms = new TermResolver(
            LiveTerms.Lists((OntologyFields.SequencingMethod, [])), MappingFiles.Today);

        var sequencing = Assert.Single(
            Map(new SequencingDto { Samples = [Sample("p0001", Run("R1"))] }, misses, terms).SamplePreparations)
            .Sequencing!;

        Assert.Null(sequencing.SequencingMethod);
        Assert.Equal(
            [new UnmappedValue(new(OntologyFields.SequencingMethod, "Illumina Sequencing", TermContext.Empty), TermHints.Empty)],
            misses);
    }

    [Fact]
    public void FieldsWithNoSourceStayNull()
    {
        var sequencing = Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", Run("R1"))] }).SamplePreparations)
            .Sequencing!;

        // FAIR Genomes names these; MMCI's sources state none of them.
        Assert.Null(sequencing.ObservedInsertSize);
        Assert.Null(sequencing.PercentageTr20);
    }

    /// <summary>
    /// The sequencing API's sample id is the run tree's <c>mmci_predictive_&lt;uuid&gt;</c> folder
    /// name, pseudonymous already, so every identifier derived from it is too and is carried as derived.
    /// </summary>
    [Fact]
    public void TheSequencingChainKeepsTheIdentifiersTheSourceAlreadyPseudonymized()
    {
        var run = Run("RUN1") with { Analysis = new AnalysisDto { PipelineName = "NextGENe" } };

        var payload = Map(new SequencingDto { Samples = [Sample("mmci_predictive_abc", run)] });

        var preparation = Assert.Single(payload.SamplePreparations);
        Assert.Equal("mmci_sampleprep_abc_RUN1", preparation.SampleprepIdentifier);
        Assert.Equal("mmci_predictive_abc_RUN1", preparation.Sequencing!.SequencingIdentifier);
        Assert.Equal("mmci_sampleprep_abc_RUN1", preparation.Sequencing.BelongsToSamplePreparation);

        var analysis = Assert.Single(preparation.Sequencing.Analyses);
        Assert.Equal("mmci_analysis_abc_RUN1", analysis.AnalysisIdentifier);
        Assert.Equal("mmci_predictive_abc_RUN1", analysis.BelongsToSequencing);
    }

    /// <summary>
    /// The one identifier in the sequencing chain the source cannot pseudonymize: it points at the
    /// biobank's stored biospecimen, whose id is the biobank's own. It is derived from the owning
    /// sample's pseudonym rather than copied, so it always equals the biospecimen key the sample
    /// payload published.
    /// </summary>
    [Fact]
    public void TheSequencingPayloadIsKeyedOnTheSampleAndPointsAtItsBiospecimen()
    {
        var payload = Map(new SequencingDto { Samples = [Sample("mmci_predictive_abc", Run("RUN1"))] });

        Assert.Equal(SamplePseudonym, payload.ExternalId);
        Assert.Equal(SamplePseudonym, payload.SampleId);
        Assert.Equal(BiospecimenPseudonym, Assert.Single(payload.SamplePreparations).BelongsToBiospecimen);
    }

    private static CatalogueSequencingPayload Map(
        SequencingDto dto,
        ICollection<UnmappedValue>? misses = null,
        TermResolver? terms = null) =>
        CatalogueSequencingMapper.ToPayload(dto, SamplePseudonym, terms ?? LiveTerms.Resolver(), misses ?? []);

    private static SamplePreparationRecord MapOne(RunSampleDto run, ICollection<UnmappedValue>? misses = null) =>
        Assert.Single(Map(new SequencingDto { Samples = [Sample("p0001", run)] }, misses).SamplePreparations);

    private static RunSampleDto WithKits(string? libraryPrepKit, string? targetEnrichmentKit) =>
        Run("R1") with
        {
            Library = new LibraryDto
            {
                LibraryPrepKit = libraryPrepKit,
                TargetEnrichmentKit = targetEnrichmentKit,
            },
        };

    private static SequencingSampleDto Sample(string pseudonymizedPredictiveNumber, params RunSampleDto[] runSamples) =>
        new() { PseudonymizedPredictiveNumber = pseudonymizedPredictiveNumber, RunSamples = runSamples };

    private static RunSampleDto Run(string runId) => new() { RunId = runId };
}
