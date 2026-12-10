using ErrorOr;
using Uploader.Application.Abstractions;
using Uploader.Application.Dtos;
using Uploader.Domain;
using Uploader.Domain.Common;

namespace Uploader.Application.Mapping;

/// <summary>
/// Maps the sequencing API's response straight onto the catalogue's FAIR Genomes rows -
/// <c>SamplePreparation</c>, <c>Sequencing</c> and <c>Analysis</c> - and builds the
/// <see cref="SequencingAggregate"/> the sync planner keeps them under. The source serves its own
/// model (samples, their run-samples, each run-sample's library and analysis), and this is where it
/// becomes FAIR Genomes: one preparation per run-sample, each carrying its run and that run-sample's
/// analysis.
/// MammaPrint runs are left out; <c>source_class</c> and <c>experiment_name</c> are read only to
/// recognise them.
/// <para>
/// The chain arrives pseudonymized already: its identifiers derive, via <see cref="SequencingMapping"/>,
/// from the sequencing API's <c>pseudonymized_predictive_number</c>, the run tree's
/// <c>mmci_predictive_&lt;uuid&gt;</c> folder name. The one reference out of it - to the biobank's stored biospecimen - is derived from the owning
/// sample's pseudonym via <see cref="BiobankMapping"/>, never copied, so it cannot drift from the key
/// the sample payload published.
/// </para>
/// <para>
/// <b>Served but deliberately dropped</b>: only the echoed root <c>predictive_number</c> (real, and
/// already the aggregate's id). The source serves nothing else the catalogue does not consume. An
/// analysis's outputs arrive as their roles only — FAIR Genomes has no file inventory anywhere in the
/// preparation -> sequencing -> analysis chain, and v2 removed even the data-location columns v1 had,
/// so an output survives only as its format in <see cref="AnalysisRecord.DataFormatsStored"/>. The run
/// statistics FAIR does not name are packed into <see cref="SequencingRecord.OtherQualityMetrics"/>,
/// see <see cref="SequencingMapping"/>.
/// </para>
/// <para>
/// <b>FAIR fields left null</b> for want of a source: <c>ObservedInsertSize</c>,
/// <c>PercentageTr20</c> and <c>AlgorithmsUsed</c>.
/// </para>
/// <para>
/// <b>Ontology columns</b> go to the run's <see cref="TermResolver"/> exactly as the source served
/// them, before the payload is fingerprinted: the kit names, each gene symbol with its star, the
/// platform, the instrument serial, each of the analysis's file roles and the
/// pipeline's reference-genome alias, all with an empty <see cref="TermContext"/>. The star is the one
/// thing read here, because it decides which gene list a symbol is placed in; taking it off is the
/// gene-star code rule's job. The sequencing method is computed rather than served
/// (<see cref="SequencingMapping.SequencingMethod"/>) and only checked against the live list. A value
/// the resolver cannot place is left out of a row that still goes out.
/// </para>
/// </summary>
public static class CatalogueSequencingMapper
{
    private const string SamplePrepModule = "sampleprep";
    private const string AnalysisModule = "analysis";

    /// <summary>
    /// Whether the response has anything for the catalogue. A predictive number the source does not
    /// know answers with an empty sample list, and one sequenced only for MammaPrint has only runs that
    /// are left out; neither gets an aggregate, so the planner deletes what was published under it.
    /// </summary>
    public static bool HasPreparations(SequencingDto dto) => Pairs(dto).Any();

    /// <summary>What the sync planner needs of the sequencing: its real predictive number and its owner.</summary>
    /// <param name="ownerId">The sample the number's sequencing hangs from, see <see cref="SequencingOwner"/>.</param>
    public static ErrorOr<SequencingAggregate> ToSequencing(SequencingId id, SampleId ownerId) =>
        SequencingAggregate.Create(id.Value, ownerId);

    /// <param name="samplePseudonym">The owning sample's pseudonym, which keys the payload.</param>
    /// <param name="misses">Where the values the resolver could not place are recorded.</param>
    public static CatalogueSequencingPayload ToPayload(
        SequencingDto dto,
        string samplePseudonym,
        TermResolver terms,
        ICollection<UnmappedValue> misses) =>
        new()
        {
            ExternalId = samplePseudonym,
            SampleId = samplePseudonym,
            SamplePreparations =
            [
                .. Pairs(dto).Select(pair => ToPreparation(pair.Sample, pair.RunSample, samplePseudonym, terms, misses)),
            ],
        };

    /// <summary>
    /// Every run-sample the response holds, with its sample, MammaPrint runs left out. Each is its own
    /// preparation, so a resequenced sample loses nothing.
    /// </summary>
    private static IEnumerable<(SequencingSampleDto Sample, RunSampleDto RunSample)> Pairs(SequencingDto dto) =>
        from sample in dto.Samples ?? []
        from runSample in sample.RunSamples ?? []
        where !IsMammaPrint(runSample)
        select (sample, runSample);

    /// <summary>
    /// MammaPrint is a separate assay that never belonged in the catalogue; the previous uploader read
    /// only <c>MiSEQ/complete-runs</c> and <c>NextSeq</c>. The sequencing API serves it like any other
    /// run, so it is left out here: by the <c>mamma-print</c> subtype it is filed under, or by its
    /// <c>MP_</c> experiment name for the one filed under <c>complete-runs</c>.
    /// </summary>
    private static bool IsMammaPrint(RunSampleDto runSample) =>
        string.Equals(runSample.SourceClass, "mamma-print", StringComparison.OrdinalIgnoreCase)
        || runSample.ExperimentName?.StartsWith("MP_", StringComparison.OrdinalIgnoreCase) == true;

    private static SamplePreparationRecord ToPreparation(
        SequencingSampleDto sample,
        RunSampleDto runSample,
        string samplePseudonym,
        TermResolver terms,
        ICollection<UnmappedValue> misses)
    {
        var preparationId = SequencingMapping.Identifier(
            SamplePrepModule, sample.PseudonymizedPredictiveNumber, runSample.RunId);
        var library = runSample.Library;
        var (fullySequenced, partiallySequenced) = SplitGenes(library?.Genes, terms, misses);

        return new SamplePreparationRecord
        {
            SampleprepIdentifier = preparationId,

            // The biobank's stored biospecimen, not the sequencing API's pseudonymized predictive
            // number. v2 points a preparation at the biospecimen rather
            // than the material, and the id is derived so it cannot drift from the row it names.
            BelongsToBiospecimen = BiobankMapping.BiospecimenIdentifier(samplePseudonym),
            InputAmount = library?.InputAmount,
            LibraryPreparationKit = terms.Resolve(
                OntologyFields.LibraryPreparationKit, library?.LibraryPrepKit, misses),
            PcrFree = library?.PcrFree,
            TargetEnrichmentKit = terms.Resolve(
                OntologyFields.TargetEnrichmentKit, library?.TargetEnrichmentKit, misses),

            FullySequencedGenes = fullySequenced,
            PartiallySequencedGenes = partiallySequenced,
            UmisPresent = library?.UmiPresent,
            IntendedInsertSize = library?.IntendedInsertSize,
            IntendedReadLength = library?.IntendedReadLength,
            Sequencing = ToSequencingRecord(sample, runSample, preparationId, terms, misses),
        };
    }

    /// <summary>
    /// The libraries table marks a gene whose coding regions are all covered with a star
    /// ("Genes (*all coding regions covered)"), and the sequencing API keeps the star in the symbol.
    /// That placement is ours: a starred gene is fully sequenced, the rest partially. The symbol goes to
    /// the resolver as served, star and all - <c>BRCA1*</c> is not an HGNC term, and taking the star
    /// off is the gene-star code rule's job. A list left empty is left out of the row.
    /// </summary>
    private static (IReadOnlyList<string>? Fully, IReadOnlyList<string>? Partially) SplitGenes(
        IReadOnlyList<string>? genes,
        TermResolver terms,
        ICollection<UnmappedValue> misses)
    {
        var starred = (genes ?? []).ToLookup(gene => gene.TrimEnd().EndsWith('*'));
        var fully = terms.ResolveAll(OntologyFields.FullySequencedGenes, starred[true], misses);
        var partially = terms.ResolveAll(OntologyFields.PartiallySequencedGenes, starred[false], misses);

        return (fully.Count == 0 ? null : fully, partially.Count == 0 ? null : partially);
    }

    private static SequencingRecord ToSequencingRecord(
        SequencingSampleDto sample,
        RunSampleDto runSample,
        string? preparationId,
        TermResolver terms,
        ICollection<UnmappedValue> misses)
    {
        // Quality is computed by the analysis, while FAIR states it on the sequencing.
        var quality = runSample.Analysis?.Quality;
        var sequencingId = SequencingMapping.SequencingIdentifier(sample.PseudonymizedPredictiveNumber, runSample.RunId);

        return new SequencingRecord
        {
            SequencingIdentifier = sequencingId,
            BelongsToSamplePreparation = preparationId,
            SequencingDate = runSample.RunDate,
            SequencingPlatform = terms.Resolve(OntologyFields.SequencingPlatform, runSample.Platform, misses),

            // The model is resolved from the serial, which the mapping file lists instrument by
            // instrument: the sequencing API serves no model, and the folder a run is filed under
            // (NextSeq) does not tell a NextSeq 500 from a 550.
            SequencingInstrumentModel = terms.Resolve(
                OntologyFields.SequencingInstrumentModel, runSample.InstrumentId, misses),
            SequencingMethod = terms.Resolve(
                OntologyFields.SequencingMethod, SequencingMapping.SequencingMethod, misses),

            // FAIR types the median depth as an integer; the source keeps the fraction it was given
            // (a mean over the region of interest) and leaves the rounding to whoever needs a whole
            // number. That is here.
            MedianReadDepth = quality?.MedianReadDepth is { } depth ? (int)Math.Round(depth) : null,
            ObservedReadLength = quality?.ObservedReadLength,
            ObservedInsertSize = null,
            PercentageQ30 = runSample.PercentageQ30,
            PercentageTr20 = null,
            OtherQualityMetrics = SequencingMapping.OtherQualityMetrics(
                runSample.ClusterCountPassingFilter,
                runSample.PercentageClustersPassingFilter,
                runSample.LaneCount,
                runSample.FlowcellId,
                runSample.ClusterDensity,
                runSample.EstimatedYield,
                runSample.CompletionStatus,
                runSample.ErrorDescription),
            Analyses = ToAnalyses(sample, runSample, sequencingId, terms, misses),
        };
    }

    /// <summary>
    /// The run-sample's analysis as the sequencing row's analyses: none or one, since the source serves
    /// at most one per run-sample. FAIR hangs a list of analyses off a sequencing.
    /// </summary>
    private static List<AnalysisRecord> ToAnalyses(
        SequencingSampleDto sample,
        RunSampleDto runSample,
        string? sequencingId,
        TermResolver terms,
        ICollection<UnmappedValue> misses)
    {
        if (runSample.Analysis is not { } analysis)
        {
            return [];
        }

        var analysisId = SequencingMapping.Identifier(
            AnalysisModule, sample.PseudonymizedPredictiveNumber, runSample.RunId);
        return [ToAnalysis(analysis, analysisId, sequencingId, terms, misses)];
    }

    private static AnalysisRecord ToAnalysis(
        AnalysisDto dto,
        string? analysisId,
        string? sequencingId,
        TermResolver terms,
        ICollection<UnmappedValue> misses)
    {
        // The role says what a file is for and is a closed set, so it can be turned into an ontology
        // term reliably; several roles collapse onto one format.
        var formats = terms.ResolveAll(OntologyFields.DataFormatsStored, dto.FileRoles ?? [], misses);

        return new AnalysisRecord
        {
            AnalysisIdentifier = analysisId,
            BelongsToSequencing = sequencingId,
            DataFormatsStored = formats.Count == 0 ? null : formats,
            AlgorithmsUsed = null,
            ReferenceGenomeUsed = terms.Resolve(OntologyFields.ReferenceGenomeUsed, dto.ReferenceGenome, misses),
            BioinformaticProtocolUsed = dto.PipelineName,
        };
    }
}
