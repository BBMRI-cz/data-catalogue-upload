using Uploader.Application.Abstractions;
using Uploader.Application.Dtos;
using Uploader.Application.Mapping;
using Uploader.Domain.Common;
using Uploader.Infrastructure.Configuration;
using Uploader.Infrastructure.Http;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// Wire to catalogue rows in one pass: a recorded <c>GET /sequencing?predictive_number=4-21</c> body
/// goes through the real <see cref="HttpSourceDataGateway"/> and the real mapper, and the payload the
/// catalogue would receive is inspected. This is what catches a serializer mismatch — the whole reason
/// this alignment was needed — which a mapper unit test cannot see because it starts from an
/// already-built DTO.
/// </summary>
public sealed class SequencingFetchTests
{
    private const string PredictiveNumber = "4-21";

    /// <summary>The owning biobank sample's pseudonym, the fake map's form of <c>S-T</c>.</summary>
    private const string SamplePseudonym = "mmci_sample_S-T";

    [Fact]
    public async Task SequencingArrivesWithRunsPreparationAndPanel()
    {
        var sequencing = await FetchAsync(RecordedResponse.Sequencing());

        // One sample sequenced three times, once for MammaPrint: a preparation per remaining run, none
        // collapsed onto another.
        Assert.Equal(2, sequencing.SamplePreparations.Count);
        Assert.Equal(2, sequencing.SamplePreparations.Select(prep => prep.SampleprepIdentifier).Distinct().Count());

        var prepared = Prepared(sequencing, "240104_M02340_0399_LCBRW");
        Assert.Equal("sampleprep_p0001_240104_M02340_0399_LCBRW", prepared.SampleprepIdentifier);

        // The biospecimen is derived from the biobank sample's pseudonym, not from the sequencing
        // API's pseudonymized predictive id.
        Assert.Equal("mmci_biospecimen_S-T", prepared.BelongsToBiospecimen);

        Assert.Equal(250, prepared.InputAmount);
        Assert.Equal("KAPA HyperPlus", prepared.LibraryPreparationKit);
        Assert.Equal("KAPA HyperCap", prepared.TargetEnrichmentKit);
        Assert.False(prepared.PcrFree);
        Assert.True(prepared.UmisPresent);
        Assert.Equal(350, prepared.IntendedInsertSize);
        Assert.Equal(151, prepared.IntendedReadLength);
        // The recorded panel stars none of its genes, so none is fully sequenced.
        Assert.Null(prepared.FullySequencedGenes);
        Assert.Equal(["BRCA1", "BRCA2", "TP53"], prepared.PartiallySequencedGenes);

        var run = prepared.Sequencing!;
        Assert.Equal("p0001_240104_M02340_0399_LCBRW", run.SequencingIdentifier);
        Assert.Equal(prepared.SampleprepIdentifier, run.BelongsToSamplePreparation);
        Assert.Equal("2024-01-04", run.SequencingDate);
        Assert.Equal("Illumina platform", run.SequencingPlatform);
        Assert.Equal("MiSeq", run.SequencingInstrumentModel);
        Assert.Equal("Illumina Sequencing", run.SequencingMethod);
        Assert.Equal(95.9, run.PercentageQ30);
    }

    [Fact]
    public async Task InstrumentModelComesFromTheInstrumentSerial()
    {
        var sequencing = await FetchAsync(RecordedResponse.Sequencing());

        // The source serves the folder name ("NextSeq"), which is not a term; the serial tells the
        // 550 apart from the 500.
        Assert.Equal("MiSeq", Prepared(sequencing, "240104_M02340_0399_LCBRW").Sequencing!.SequencingInstrumentModel);
        Assert.Equal(
            "Illumina NextSeq 550",
            Prepared(sequencing, "240102_NB552710_0064_AHG7L").Sequencing!.SequencingInstrumentModel);
    }

    [Fact]
    public async Task ReadDepthIsRoundedFromTheServedDecimal()
    {
        var run = Prepared(await FetchAsync(RecordedResponse.Sequencing()), "240104_M02340_0399_LCBRW").Sequencing!;

        // The source states 640.32 and refuses to round it; FAIR Genomes types the field as an integer,
        // so the rounding happens here. Deserializing a decimal is the half a DTO of int? would throw on.
        Assert.Equal(640, run.MedianReadDepth);
        Assert.Equal(151, run.ObservedReadLength);
    }

    [Fact]
    public async Task RunStatisticsArePackedIntoOtherQualityMetrics()
    {
        var sequencing = await FetchAsync(RecordedResponse.Sequencing());

        // MiSeq states an absolute cluster count, NextSeq a percentage. Neither is convertible into the
        // other, so each run carries only its own.
        var miSeq = Prepared(sequencing, "240104_M02340_0399_LCBRW").Sequencing!.OtherQualityMetrics;
        Assert.Contains("ClusterPF: 26901812", miSeq);
        Assert.DoesNotContain("PercentageClustersPF", miSeq);

        var nextSeq = Prepared(sequencing, "240102_NB552710_0064_AHG7L").Sequencing!.OtherQualityMetrics;
        Assert.Contains("PercentageClustersPF: 87.14986", nextSeq);
        Assert.Contains("FlowcellID: AHG7LGBGXV", nextSeq);
        Assert.Contains("CompletionStatus: CompletedAsPlanned", nextSeq);
        Assert.DoesNotContain("ClusterPF:", nextSeq);

        // error_description is null on this run, so it is omitted rather than written empty.
        Assert.DoesNotContain("ErrorDescription", nextSeq);
    }

    [Fact]
    public async Task AnalysisCarriesPipelineGenomeAndFiles()
    {
        var run = Prepared(await FetchAsync(RecordedResponse.Sequencing()), "240104_M02340_0399_LCBRW").Sequencing!;

        var analysis = Assert.Single(run.Analyses);
        Assert.Equal("analysis_p0001_240104_M02340_0399_LCBRW", analysis.AnalysisIdentifier);
        Assert.Equal(run.SequencingIdentifier, analysis.BelongsToSequencing);
        Assert.Equal("NextGENe", analysis.BioinformaticProtocolUsed);
        Assert.Equal("GRCh37", analysis.ReferenceGenomeUsed);
        // The run writes seven files across seven roles; those collapse onto the four EDAM terms
        // the catalogue's ontology has, with the three report roles all landing on PDF. Sorted,
        // because the order files arrive in must not change the row's fingerprint.
        Assert.Equal(["BAI", "BAM", "PDF", "VCF"], analysis.DataFormatsStored);

        // No source states this, so it stays null rather than being invented.
        Assert.Null(analysis.AlgorithmsUsed);
    }

    /// <summary>
    /// The recorded run serves its build as NextGENe's reference path writes it, <c>v37</c>; before
    /// the switch to the extraction engine the sequencing API served <c>GRCh37</c>. Both must publish
    /// the same rows: a save replaces the whole row, so a raw build that found no term would erase the
    /// reference genome from every published row, and a row that came out differently would be sent
    /// again for nothing.
    /// </summary>
    [Fact]
    public async Task TheRawBuildPublishesTheSameRowsAsTheTermItNames()
    {
        const string RawBuild = "\"reference_genome\": \"v37\"";
        var recorded = RecordedResponse.Sequencing();
        Assert.Contains(RawBuild, recorded, StringComparison.Ordinal);
        var rawMisses = new List<UnmappedValue>();
        var termMisses = new List<UnmappedValue>();

        var fromRawBuild = await FetchAsync(recorded, rawMisses);
        var fromTerm = await FetchAsync(
            recorded.Replace(RawBuild, "\"reference_genome\": \"GRCh37\"", StringComparison.Ordinal), termMisses);

        Assert.Equal(Fingerprint.Of(fromTerm), Fingerprint.Of(fromRawBuild));
        Assert.Equal(termMisses, rawMisses);
        Assert.DoesNotContain(rawMisses, miss => miss.Key.Field == OntologyFields.ReferenceGenomeUsed);
    }

    /// <summary>
    /// The recorded NextSeq run names its kits <c>TSO500 DNA</c> and <c>TSO500</c>, which are not terms
    /// of the lists here. They are left out of a preparation that still goes out - its genes and run are
    /// all there - and recorded exactly as served, before the payload is fingerprinted.
    /// </summary>
    [Fact]
    public async Task AKitThatIsNotATermIsLeftOutAndRecorded()
    {
        var misses = new List<UnmappedValue>();

        var prepared = Prepared(await FetchAsync(RecordedResponse.Sequencing(), misses), "240102_NB552710_0064_AHG7L");

        Assert.Null(prepared.LibraryPreparationKit);
        Assert.Null(prepared.TargetEnrichmentKit);
        Assert.Equal(["ALK", "EGFR"], prepared.PartiallySequencedGenes);
        Assert.Equal("Illumina NextSeq 550", prepared.Sequencing!.SequencingInstrumentModel);
        Assert.Equal(
            [
                new UnmappedValue(new(OntologyFields.LibraryPreparationKit, "TSO500 DNA", TermContext.Empty), TermHints.Empty),
                new UnmappedValue(new(OntologyFields.TargetEnrichmentKit, "TSO500", TermContext.Empty), TermHints.Empty),
            ],
            misses);
    }

    [Fact]
    public async Task AMammaPrintRunNeverBecomesAPreparation()
    {
        var sequencing = await FetchAsync(RecordedResponse.Sequencing());

        // The fixture's third run is filed under complete-runs, and only its MP_18_2024 experiment
        // name says it is MammaPrint. The sequencing API serves it; the catalogue does not get it.
        Assert.DoesNotContain(
            sequencing.SamplePreparations,
            prep => prep.SampleprepIdentifier!.EndsWith("240430_M02340_0412_ABCDE", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EmptySamplesResponseProducesNoPreparations()
    {
        // A predictive number the sequencing API does not know: 200 with an empty sample list, which
        // must read as "nothing sequenced", not as a failure and not as an empty placeholder record.
        var response = await FetchResponseAsync(RecordedResponse.EmptySequencing());

        Assert.False(CatalogueSequencingMapper.HasPreparations(response));
        Assert.Empty(CatalogueSequencingMapper.ToPayload(response, SamplePseudonym, LiveTerms.Resolver(), [])
            .SamplePreparations);
    }

    private static async Task<CatalogueSequencingPayload> FetchAsync(
        string recordedBody,
        ICollection<UnmappedValue>? misses = null) =>
        CatalogueSequencingMapper.ToPayload(
            await FetchResponseAsync(recordedBody), SamplePseudonym, LiveTerms.Resolver(), misses ?? []);

    private static async Task<SequencingDto> FetchResponseAsync(string recordedBody)
    {
        var gateway = new HttpSourceDataGateway(
            RecordedResponse.ClientFactory(recordedBody), new UploaderOptions());
        var fetched = await gateway.FetchSequencingAsync(PredictiveNumber, CancellationToken.None);

        return fetched.Value!;
    }

    private static SamplePreparationRecord Prepared(CatalogueSequencingPayload sequencing, string runId) =>
        Assert.Single(
            sequencing.SamplePreparations,
            prep => prep.Sequencing!.SequencingIdentifier!.EndsWith(runId, StringComparison.Ordinal));
}
