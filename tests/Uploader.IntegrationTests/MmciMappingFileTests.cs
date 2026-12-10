using System.Text.Json;
using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.MappingFiles;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// The repository's own mapping file, <c>mapping-files/mmci.json</c>: it loads, and through the real
/// resolver it gives every answer the hand-written C# rules gave before it replaced them - for every
/// material code in the biobank's code book, per sample type, on each of the four material fields; for
/// every single-value rule; and for every value the production sources served on 2026-12-10 (#176).
/// These are permanent: an edit to the file that changes a published answer fails here, and has to
/// change the expectation on purpose. A term is a foreign key in EMX2, so each expected term matches
/// it character for character.
/// </summary>
public sealed class MmciMappingFileTests
{
    private const string NoTerm = "(no term)";
    private const string Unmapped = "(unmapped)";

    private const string SolidTissue = "Solid Tissue Specimen";
    private const string Blood = "Peripheral Blood";
    private const string Frozen = "Frozen Tissue";
    private const string SerumOrPlasma = "Serum or Plasma";
    private const string BloodDna = "Blood DNA";
    private const string WholeBlood = "Whole Blood";
    private const string Cryotube = "Cryotube 1–2mL Programmable freezing to <-135°C";
    private const string PpTube = "PP tube 0.5–2mL (-35) to (-18)°C";
    private const string Mmci = "Masaryk Memorial Cancer Institute";
    private const string Bbm = "Bank of Biological Material, Masaryk Memorial Cancer Institute";

    /// <summary>Every term the rules answered, as the catalogue's lists hold them; the kits have none.</summary>
    private static readonly TermResolver Resolver = new(Lists(), MmciMappingFile.Load());

    private static TermLists Lists()
    {
        var lists = OntologyFields.All.ToDictionary(field => field, _ => (IReadOnlySet<string>)new HashSet<string>());
        lists[OntologyFields.GenderAtBirth] = new HashSet<string> { "assigned female at birth", "assigned male at birth" };
        lists[OntologyFields.PrimaryAffiliatedInstitute] = new HashSet<string> { Mmci, Bbm };
        lists[OntologyFields.ManagingBiobank] = new HashSet<string> { Mmci, Bbm };
        lists[OntologyFields.MaterialType] = new HashSet<string> { SolidTissue, Blood };
        lists[OntologyFields.PathologicalState] = new HashSet<string> { "Tumor", "Normal" };
        lists[OntologyFields.BiospecimenForm] = new HashSet<string> { Frozen, SerumOrPlasma, BloodDna, WholeBlood };
        lists[OntologyFields.StorageConditions] = new HashSet<string> { Cryotube, PpTube };
        lists[OntologyFields.SequencingPlatform] = new HashSet<string> { "Illumina platform", "Ion Torrent platform", "PacBio platform" };
        lists[OntologyFields.SequencingInstrumentModel] = new HashSet<string> { "Illumina NextSeq 550", "NextSeq 500", "MiSeq" };
        lists[OntologyFields.DataFormatsStored] = new HashSet<string> { "FASTQ", "BAM", "BAI", "VCF", "PDF" };
        lists[OntologyFields.ReferenceGenomeUsed] = new HashSet<string> { "GRCh37", "GRCh38" };
        return new TermLists(lists);
    }

    /// <summary>What the resolver makes of a value: its term, <see cref="NoTerm"/>, or <see cref="Unmapped"/>.</summary>
    private static string Answer(OntologyField field, string value, string? sampleType = null)
    {
        var misses = new List<UnmappedValue>();
        var context = sampleType is null ? TermContext.Empty : TermContext.Material(sampleType);
        return Resolver.Resolve(field, value, context, TermHints.Empty, misses) ?? (misses.Count == 0 ? NoTerm : Unmapped);
    }

    private static OntologyField Field(string name) => OntologyFields.All.Single(field => field.ToString() == name);

    [Fact]
    public void TheRepositorysMappingFileLoads() =>
        Assert.Equal("mmci", MmciMappingFile.Load().Source);

    /// <summary>
    /// The file's <c>$schema</c> points at the JSON Schema the uploader embeds, so an editor checks the
    /// file against the very rules a sync loads it by.
    /// </summary>
    [Fact]
    public void ItsSchemaReferenceIsTheEmbeddedJsonSchema()
    {
        var repository = RepositoryRoot();
        using var file = JsonDocument.Parse(File.ReadAllText(Path.Join(repository, "mapping-files", "mmci.json")));

        var schemaPath = Path.GetFullPath(Path.Join(repository, "mapping-files", file.RootElement.GetProperty("$schema").GetString()));

        using var schema = JsonDocument.Parse(File.ReadAllText(schemaPath));
        Assert.True(JsonElement.DeepEquals(MappingFileSchema.Document, schema.RootElement), $"{schemaPath} is not the embedded schema.");
    }

    /// <summary>
    /// Every code in the biobank's code book, on each of the four material fields: what was collected,
    /// its pathological state, the form the biobank stores and how it is stored. The codes production
    /// serves are tissue <c>1</c>-<c>4</c> and <c>53</c>-<c>56</c>, serum <c>C</c>, <c>K</c> and
    /// <c>SD</c>, and genome <c>PK</c> and <c>PS</c>; the rest are still in the code book.
    /// </summary>
    public static TheoryData<string, string, string, string, string, string> CodeBook => new()
    {
        { "tissue", "1", SolidTissue, "Tumor", Frozen, Cryotube },          // malignant tumour
        { "tissue", "2", SolidTissue, "Tumor", Frozen, Cryotube },          // metastasis
        { "tissue", "3", SolidTissue, NoTerm, Frozen, Cryotube },           // benign tumour
        { "tissue", "4", SolidTissue, "Normal", Frozen, Cryotube },         // healthy tissue
        { "tissue", "5", SolidTissue, NoTerm, Frozen, Cryotube },           // premalignant tissue
        { "tissue", "7", Blood, NoTerm, NoTerm, Cryotube },                 // mononuclear cells, drawn not excised
        { "tissue", "53", SolidTissue, "Tumor", Frozen, NoTerm },           // the four in RNAlater: no tube named
        { "tissue", "54", SolidTissue, "Normal", Frozen, NoTerm },
        { "tissue", "55", SolidTissue, "Tumor", Frozen, NoTerm },
        { "tissue", "56", SolidTissue, NoTerm, Frozen, NoTerm },
        { "serum", "C", Blood, NoTerm, SerumOrPlasma, Cryotube },
        { "serum", "K", Blood, NoTerm, SerumOrPlasma, Cryotube },
        { "serum", "L", Blood, NoTerm, SerumOrPlasma, Cryotube },
        { "serum", "PD", Blood, NoTerm, SerumOrPlasma, Cryotube },
        { "serum", "S", Blood, NoTerm, SerumOrPlasma, Unmapped },           // nobody has named a tube for it
        { "serum", "SD", Blood, NoTerm, SerumOrPlasma, Cryotube },
        { "serum", "T", Blood, NoTerm, SerumOrPlasma, Cryotube },
        { "serum", "PR", NoTerm, NoTerm, NoTerm, Cryotube },                // primary cell cultures, grown not collected
        { "genome", "PK", Blood, NoTerm, WholeBlood, PpTube },
        { "genome", "PS", Blood, NoTerm, WholeBlood, Unmapped },            // nobody has named a tube for it
        { "genome", "gD", Blood, NoTerm, BloodDna, PpTube },
    };

    [Theory]
    [MemberData(nameof(CodeBook))]
    public void EveryCodeInTheCodeBookGivesTodaysAnswers(
        string sampleType,
        string code,
        string materialType,
        string pathologicalState,
        string biospecimenForm,
        string storageConditions)
    {
        Assert.Equal(materialType, Answer(OntologyFields.MaterialType, code, sampleType));
        Assert.Equal(pathologicalState, Answer(OntologyFields.PathologicalState, code, sampleType));
        Assert.Equal(biospecimenForm, Answer(OntologyFields.BiospecimenForm, code, sampleType));
        Assert.Equal(storageConditions, Answer(OntologyFields.StorageConditions, code, sampleType));
    }

    /// <summary>
    /// The values production served on 2026-12-10 besides the material codes, as the source APIs serve
    /// them: the biobank API lowercases the sex, and the sequencing API serves file roles in snake case.
    /// The serials are listed instrument by instrument, the kits have no answer today, and
    /// <c>GRCh37</c> is a live term already.
    /// </summary>
    [Theory]
    [InlineData("Personal.genderAtBirth", "female", "assigned female at birth")]
    [InlineData("Personal.genderAtBirth", "male", "assigned male at birth")]
    [InlineData("Personal.primaryAffiliatedInstitute", "MOU", Mmci)]
    [InlineData("Biospecimens.managingBiobank", "MOU", Mmci)]
    [InlineData("Sequencing.sequencingPlatform", "Illumina", "Illumina platform")]
    [InlineData("Sequencing.sequencingInstrumentModel", "M02340", "MiSeq")]
    [InlineData("Sequencing.sequencingInstrumentModel", "M06090", "MiSeq")]
    [InlineData("Sequencing.sequencingInstrumentModel", "NB501229", "NextSeq 500")]
    [InlineData("Sequencing.sequencingInstrumentModel", "NB551307", "Illumina NextSeq 550")]
    [InlineData("Sequencing.sequencingInstrumentModel", "NB551575", "Illumina NextSeq 550")]
    [InlineData("Sequencing.sequencingInstrumentModel", "NB552710", "Illumina NextSeq 550")]
    [InlineData("Sequencing.sequencingInstrumentModel", "NS500448", "NextSeq 500")]
    [InlineData("Sequencing.sequencingInstrumentModel", "NS500595", "NextSeq 500")]
    [InlineData("Analysis.referenceGenomeUsed", "GRCh37", "GRCh37")]
    [InlineData("Analysis.dataFormatsStored", "bam", "BAM")]
    [InlineData("Analysis.dataFormatsStored", "bam_index", "BAI")]
    [InlineData("Analysis.dataFormatsStored", "coverage_report", "PDF")]
    [InlineData("Analysis.dataFormatsStored", "summary_report", "PDF")]
    [InlineData("Analysis.dataFormatsStored", "variant_report", "PDF")]
    [InlineData("Analysis.dataFormatsStored", "vcf", "VCF")]
    [InlineData("Analysis.dataFormatsStored", "vcf_filtered", "VCF")]
    [InlineData("Analysis.dataFormatsStored", "fastq", "FASTQ")]                 // the old database's only
    [InlineData("SamplePreparation.libraryPreparationKit", "Accel Amplicon Custom Core Kit", Unmapped)]
    [InlineData("SamplePreparation.libraryPreparationKit", "KAPA HyperPlus Kit", Unmapped)]
    [InlineData("SamplePreparation.libraryPreparationKit", "TruSight Oncology 500 Assay", Unmapped)]
    [InlineData("SamplePreparation.targetEnrichmentKit", "Accel Amplicon Custom Core Kit", Unmapped)]
    [InlineData("SamplePreparation.targetEnrichmentKit", "KAPA HyperChoice", Unmapped)]
    [InlineData("SamplePreparation.targetEnrichmentKit", "TruSight Oncology Enrichment by Illumina", Unmapped)]
    public void EveryValueProductionServesGivesTodaysAnswer(string field, string value, string answer) =>
        Assert.Equal(answer, Answer(Field(field), value));

    /// <summary>The single-value rules' other answers, which production does not serve today.</summary>
    [Theory]
    [InlineData("Personal.primaryAffiliatedInstitute", "MMCI", Mmci)]
    [InlineData("Personal.primaryAffiliatedInstitute", "BBM", Bbm)]
    [InlineData("Biospecimens.managingBiobank", "MMCI", Mmci)]
    [InlineData("Biospecimens.managingBiobank", "BBM", Bbm)]
    [InlineData("Sequencing.sequencingPlatform", "Ion Torrent", "Ion Torrent platform")]
    [InlineData("Sequencing.sequencingPlatform", "PacBio", "PacBio platform")]
    [InlineData("Analysis.dataFormatsStored", "other", NoTerm)]                  // says nothing about the encoding
    [InlineData("Analysis.referenceGenomeUsed", "hg19", "GRCh37")]
    [InlineData("Analysis.referenceGenomeUsed", "v37", "GRCh37")]                // an extraction file's spelling
    [InlineData("Analysis.referenceGenomeUsed", "hg38", "GRCh38")]
    [InlineData("Analysis.referenceGenomeUsed", "v38", "GRCh38")]
    [InlineData("Analysis.referenceGenomeUsed", "GRCh38", "GRCh38")]
    public void TheOtherSingleValueRulesGiveTodaysAnswers(string field, string value, string answer) =>
        Assert.Equal(answer, Answer(Field(field), value));

    /// <summary>A value nobody has decided on is reported, as it was.</summary>
    [Theory]
    [InlineData("Personal.genderAtBirth", "x")]
    [InlineData("Personal.primaryAffiliatedInstitute", "XYZ")]
    [InlineData("Biospecimens.managingBiobank", "XYZ")]
    [InlineData("Sequencing.sequencingPlatform", "Oxford Nanopore")]
    [InlineData("Sequencing.sequencingInstrumentModel", "A00123")]
    [InlineData("Analysis.dataFormatsStored", "cram")]
    [InlineData("Analysis.referenceGenomeUsed", "T2T-CHM13")]
    public void AValueNobodyHasDecidedOnIsUnmapped(string field, string value) =>
        Assert.Equal(Unmapped, Answer(Field(field), value));

    /// <summary>
    /// The deliberate change in matching, which changes no row published today: the C# rules ignored a
    /// value's case, and the file matches it exactly, so a spelling production does not serve is
    /// reported rather than mapped.
    /// </summary>
    [Theory]
    [InlineData("Personal.genderAtBirth", "Female")]
    [InlineData("Personal.primaryAffiliatedInstitute", "mou")]
    [InlineData("Sequencing.sequencingPlatform", "illumina")]
    [InlineData("Analysis.dataFormatsStored", "VCF_Filtered")]
    [InlineData("Analysis.referenceGenomeUsed", "HG19")]
    [InlineData("Sequencing.sequencingInstrumentModel", "nb552710")]
    public void MatchingIsCaseSensitive(string field, string value) =>
        Assert.Equal(Unmapped, Answer(Field(field), value));

    /// <summary>
    /// The deliberate change in instrument models, which changes no row published today: the C# rule
    /// named a model from any serial's prefix, and the file lists each instrument, so a new instrument is
    /// reported - for someone to say which model it is - rather than guessed from its prefix.
    /// </summary>
    [Theory]
    [InlineData("NB551999")]
    [InlineData("NS500999")]
    [InlineData("M09999")]
    public void ANewInstrumentIsUnmappedWhateverItsPrefix(string serial) =>
        Assert.Equal(Unmapped, Answer(OntologyFields.SequencingInstrumentModel, serial));

    /// <summary>
    /// The deliberate change in material codes, which changes no row published today: the C# rules gave
    /// any tissue code a material type and a form by its sample type, and the file has no wildcards, so
    /// a code nobody has seen - or a sample type nobody has - is reported on all four fields.
    /// </summary>
    [Theory]
    [InlineData("tissue", "8")]
    [InlineData("serum", "X")]
    [InlineData("plasma", "1")]
    public void AnUnknownMaterialCodeIsUnmappedOnAllFourFields(string sampleType, string code) =>
        Assert.All(MaterialCodeFields.All, field => Assert.Equal(Unmapped, Answer(field, code, sampleType)));

    /// <summary>The checkout this test assembly was built from, found by walking up to the solution file.</summary>
    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Join(directory.FullName, "DataCatalogueUpload.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("No DataCatalogueUpload.slnx above the test assembly.");
    }
}
