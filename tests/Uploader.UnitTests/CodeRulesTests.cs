using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Xunit;

namespace Uploader.UnitTests;

/// <summary>
/// The two rules that fix a value's spelling rather than look its meaning up - the ICD-10 dot and the
/// gene star - which the resolver asks after the mapping file. Each answers a term, "no term" for a
/// stray gene star, or not found, and every case here is the answer the rules gave before they moved
/// out of the C# stand-in for the mapping file, kept so a later change that alters a published term
/// fails. A term is a foreign key in EMX2, so the expected strings match it character for character.
/// </summary>
public sealed class CodeRulesTests
{
    /// <summary>The biobank exports ICD-10 without the dot; the Diagnosis ontology spells it out.</summary>
    [Theory]
    [InlineData("C504", "C50.4")]      // four characters: the last one is the subcategory
    [InlineData(" C774 ", "C77.4")]    // trimmed first
    [InlineData(" C50 ", "C50")]       // trimmed, with no subcategory to separate
    public void DiagnosisGetsTheIcd10Dot(string code, string term) =>
        Assert.Equal(MappingAnswer.Mapped(term), CodeRules.Lookup(OntologyFields.Diagnosis, code));

    /// <summary>
    /// A code the rule would hand back unchanged has nothing translated: if it is a term the resolver
    /// already used it as one, and if it is not, saying otherwise would only hide it.
    /// </summary>
    [Theory]
    [InlineData("C50")]      // already the ontology's spelling
    [InlineData("C5091")]    // five characters: no rule says where the dot goes
    public void ADiagnosisTheDotRuleLeavesAloneIsNotFound(string code) =>
        Assert.Equal(MappingAnswer.NotFound, CodeRules.Lookup(OntologyFields.Diagnosis, code));

    /// <summary>
    /// The libraries table stars a gene whose coding regions are all covered, and the sequencing API
    /// keeps the star in the symbol. Which list the gene goes to is the mapper's business; the star
    /// itself is not part of the HGNC symbol, so the rule takes it off.
    /// </summary>
    [Theory]
    [InlineData("SamplePreparation", "fullySequencedGenes", "BRCA1*", "BRCA1")]
    [InlineData("SamplePreparation", "fullySequencedGenes", " ALK* ", "ALK")]
    [InlineData("SamplePreparation", "partiallySequencedGenes", "TP53*", "TP53")]
    public void AStarredGeneBecomesItsSymbol(string table, string column, string gene, string term) =>
        Assert.Equal(MappingAnswer.Mapped(term), CodeRules.Lookup(new OntologyField(table, column), gene));

    /// <summary>
    /// A symbol with no star has nothing for the rule to take off: if it is a term the resolver already
    /// used it as one, and if it is not, saying otherwise would only hide it.
    /// </summary>
    [Theory]
    [InlineData("SamplePreparation", "fullySequencedGenes")]
    [InlineData("SamplePreparation", "partiallySequencedGenes")]
    public void AGeneTheStarRuleLeavesAloneIsNotFound(string table, string column) =>
        Assert.Equal(MappingAnswer.NotFound, CodeRules.Lookup(new OntologyField(table, column), "NOTAGENE1"));

    [Fact]
    public void AStrayStarIsNotAGene() =>
        Assert.Equal(MappingAnswer.NoTerm, CodeRules.Lookup(OntologyFields.FullySequencedGenes, "*"));

    /// <summary>
    /// Every other field is the mapping file's alone: no rule computes a term for it. An instrument's
    /// model is no exception - which model a serial number is has to be known, not read off the serial,
    /// so each serial is an entry in the file.
    /// </summary>
    [Theory]
    [InlineData("Personal", "genderAtBirth", "female")]
    [InlineData("Material", "materialType", "1")]
    [InlineData("Sequencing", "sequencingPlatform", "Illumina")]
    [InlineData("Sequencing", "sequencingInstrumentModel", "NB552710")]
    [InlineData("SamplePreparation", "libraryPreparationKit", "KAPA HyperPlus Kit")]
    [InlineData("Analysis", "referenceGenomeUsed", "hg19")]
    public void NoRuleCoversAnyOtherField(string table, string column, string value) =>
        Assert.Equal(MappingAnswer.NotFound, CodeRules.Lookup(new OntologyField(table, column), value));
}
