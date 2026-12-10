using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.MappingFiles;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// A mapping file is checked when a sync loads it, before any value is looked up: its format version,
/// then its shape against the JSON Schema, then that no value is listed twice under one field and
/// sample type. Every problem is reported at once, each with the path to where it sits, so a broken file
/// is fixed in one go. One test per check, file text in and the loaded file or its problems out.
/// </summary>
public sealed class MappingFileCheckTests
{
    private const string Shape = "does not fit the mapping file's JSON Schema";

    /// <summary>A file with <paramref name="fields"/> as its <c>fields</c>, and nothing wrong elsewhere.</summary>
    private static string File(string fields) =>
        $$"""{ "format_version": 1, "source": "mmci", "fields": {{{fields}}} }""";

    private static ErrorOr<MappingFile> Load(string json) => MappingFileParser.Parse(Encoding.UTF8.GetBytes(json));

    private static void AssertProblems(ErrorOr<MappingFile> loaded, params string[] problems)
    {
        Assert.True(loaded.IsError, "The file loaded, but it should not have.");
        Assert.Equal(problems, loaded.Errors.Select(error => error.Description));
    }

    /// <summary>
    /// The JSON Schema spells the fields out, so a field the uploader starts looking up - or stops -
    /// has to change it too: this fails until it does. The four material-code fields are the ones whose
    /// entries key on a sample type.
    /// </summary>
    [Fact]
    public void TheJsonSchemaTakesExactlyTheFieldsTheUploaderLooksUp()
    {
        var fields = MappingFileSchema.Document.GetProperty("properties").GetProperty("fields").GetProperty("properties")
            .EnumerateObject()
            .ToDictionary(field => field.Name, field => field.Value.GetProperty("$ref").GetString());

        Assert.Equal(
            OntologyFields.LookedUp.Select(field => field.ToString()).Order(StringComparer.Ordinal),
            fields.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(
            MaterialCodeFields.All.Select(field => field.ToString()).Order(StringComparer.Ordinal),
            fields.Where(field => field.Value == "#/$defs/materialEntries").Select(field => field.Key).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void AFileThatFitsLoadsWithItsSourceAndTheHashOfItsBytes()
    {
        var json = File("""
            "Personal.genderAtBirth": [
              { "values": ["female"], "decision": "term", "term": "assigned female at birth", "about": "GSSO's spelling." }
            ],
            "Material.pathologicalState": [
              { "sample_type": "tissue", "values": ["3"], "decision": "no_term", "about": "Benign tumour." }
            ]
            """);

        var loaded = Load(json);

        Assert.False(loaded.IsError, string.Join("; ", loaded.ErrorsOrEmptyList.Select(error => error.Description)));
        Assert.Equal("mmci", loaded.Value.Source);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json))), loaded.Value.Sha256);
        Assert.Equal(
            MappingAnswer.Mapped("assigned female at birth"),
            loaded.Value.Lookup(OntologyFields.GenderAtBirth, "female", TermContext.Empty));
        Assert.Equal(
            MappingAnswer.NoTerm,
            loaded.Value.Lookup(OntologyFields.PathologicalState, "3", TermContext.Material("tissue")));
    }

    /// <summary>
    /// A served value is trimmed and then compared exactly: whitespace around it does not matter, its
    /// case does, and a material code matches only under the sample type its entry names.
    /// </summary>
    [Fact]
    public void AServedValueMatchesExactlyOnceTrimmed()
    {
        var file = Load(File("""
            "Personal.primaryAffiliatedInstitute": [
              { "values": ["MOU"], "decision": "term", "term": "Masaryk Memorial Cancer Institute" }
            ],
            "Material.materialType": [
              { "sample_type": "serum", "values": ["SD"], "decision": "term", "term": "Peripheral Blood" }
            ]
            """)).Value;

        Assert.Equal(
            MappingAnswer.Mapped("Masaryk Memorial Cancer Institute"),
            file.Lookup(OntologyFields.PrimaryAffiliatedInstitute, " MOU\t", TermContext.Empty));
        Assert.Equal(MappingAnswer.NotFound, file.Lookup(OntologyFields.PrimaryAffiliatedInstitute, "mou", TermContext.Empty));
        Assert.Equal(MappingAnswer.NotFound, file.Lookup(OntologyFields.ManagingBiobank, "MOU", TermContext.Empty));
        Assert.Equal(MappingAnswer.NotFound, file.Lookup(OntologyFields.MaterialType, "SD", TermContext.Material("tissue")));
    }

    /// <summary>Editors write a byte order mark at times; the file still loads, and is still hashed as it is on disk.</summary>
    [Fact]
    public void AByteOrderMarkIsReadPast()
    {
        var bytes = (byte[])[.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes(File(""))];

        var loaded = MappingFileParser.Parse(bytes);

        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), loaded.Value.Sha256);
    }

    /// <summary>The <c>$schema</c> an editor reads is allowed, and never read by the uploader.</summary>
    [Fact]
    public void ASchemaReferenceIsAllowed() =>
        Assert.False(Load("""{ "$schema": "anything", "format_version": 1, "source": "mmci", "fields": {} }""").IsError);

    [Fact]
    public void TextThatIsNotJsonIsRefused()
    {
        var loaded = Load("""{ "format_version": 1, """);

        Assert.Equal("MappingFile.InvalidJson", Assert.Single(loaded.Errors).Code);
        Assert.StartsWith("the mapping file is not valid JSON: ", loaded.FirstError.Description, StringComparison.Ordinal);
    }

    /// <summary>A property written twice would leave which one counts to the parser, so it is not JSON this file may be.</summary>
    [Fact]
    public void APropertyWrittenTwiceIsRefused()
    {
        var loaded = Load("""{ "format_version": 1, "source": "mmci", "source": "bbm", "fields": {} }""");

        Assert.Equal("MappingFile.InvalidJson", Assert.Single(loaded.Errors).Code);
    }

    /// <summary>The uploader reads one version of the format, and says which when a file is written in another.</summary>
    [Theory]
    [InlineData("2", "format_version is 2, but the uploader reads format version 1")]
    [InlineData("\"1\"", "format_version is '1', but the uploader reads format version 1")]
    public void AnotherFormatVersionIsRefused(string version, string problem)
    {
        var loaded = Load($$"""{ "format_version": {{version}}, "source": "mmci", "fields": {} }""");

        Assert.Equal("MappingFile.FormatVersion", Assert.Single(loaded.Errors).Code);
        AssertProblems(loaded, problem);
    }

    [Fact]
    public void TheTopLevelPropertiesAreRequired() =>
        AssertProblems(
            Load("{}"),
            "the mapping file does not fit its JSON Schema: it needs 'format_version', 'source', 'fields'");

    [Fact]
    public void AnUnknownPropertyIsRefused() =>
        AssertProblems(
            Load("""{ "format_version": 1, "source": "mmci", "schema": "biobank-api@1", "fields": {} }"""),
            $"schema {Shape}: the format has no such property here");

    /// <summary>
    /// A property named with digits alone is written like an index in the path, and is still reported -
    /// however many digits it has - rather than failing the load with an exception.
    /// </summary>
    [Fact]
    public void AnAllDigitPropertyNameIsReportedRatherThanThrown() =>
        AssertProblems(
            Load("""{ "format_version": 1, "source": "mmci", "fields": {}, "99999999999": 1 }"""),
            $"[99999999999] {Shape}: the format has no such property here");

    [Fact]
    public void TheSourceIsLowercaseWordsJoinedByHyphens() =>
        AssertProblems(
            Load("""{ "format_version": 1, "source": "MMCI", "fields": {} }"""),
            $"source {Shape}: 'MMCI' does not match ^[a-z0-9]+(-[a-z0-9]+)*$");

    /// <summary>
    /// Availability and the sequencing method are computed, never looked up, so an entry for them would
    /// never be read; nor would one for a field the uploader does not fill.
    /// </summary>
    [Theory]
    [InlineData("Biospecimens.availability")]
    [InlineData("Sequencing.sequencingMethod")]
    [InlineData("Personal.gender")]
    public void AFieldTheUploaderDoesNotLookUpIsRefused(string field) =>
        AssertProblems(
            Load(File($$""" "{{field}}": [] """)),
            $"fields.{field} {Shape}: the uploader does not look this field up, so it takes no entries");

    /// <summary>A copied <c>label</c> - a hint, never part of the key - or a misspelled property fails loudly.</summary>
    [Fact]
    public void AnUnknownPropertyInAnEntryIsRefused() =>
        AssertProblems(
            Load(File("""
                "Material.materialType": [
                  { "sample_type": "genome", "label": "Whole blood with DNA stabiliser", "values": ["PS"], "decision": "term", "term": "Peripheral Blood" }
                ]
                """)),
            $"fields.Material.materialType[0].label {Shape}: the format has no such property here");

    [Fact]
    public void AMaterialCodeFieldNeedsASampleType() =>
        AssertProblems(
            Load(File("""
                "Biospecimens.storageConditions": [
                  { "values": ["PS"], "decision": "no_term", "about": "Undecided." }
                ]
                """)),
            $"fields.Biospecimens.storageConditions[0] {Shape}: it needs 'sample_type'");

    /// <summary>The uploader never looks any other field up with a sample type, so an entry keyed on one would never match.</summary>
    [Fact]
    public void AnyOtherFieldTakesNoSampleType() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [
                  { "sample_type": "tissue", "values": ["female"], "decision": "term", "term": "assigned female at birth" }
                ]
                """)),
            $"fields.Personal.genderAtBirth[0].sample_type {Shape}: only the four material-code fields key on a sample type");

    /// <summary>A typo in the sample type fails the load rather than leave an entry that never matches.</summary>
    [Fact]
    public void ASampleTypeIsTissueSerumOrGenome() =>
        AssertProblems(
            Load(File("""
                "Material.materialType": [
                  { "sample_type": "plasma", "values": ["SD"], "decision": "term", "term": "Peripheral Blood" }
                ]
                """)),
            $"fields.Material.materialType[0].sample_type {Shape}: 'plasma' is not one of 'tissue', 'serum', 'genome'");

    [Fact]
    public void ADecisionIsTermOrNoTerm() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [ { "values": ["female"], "decision": "mapped", "term": "assigned female at birth" } ]
                """)),
            $"fields.Personal.genderAtBirth[0].decision {Shape}: 'mapped' is not one of 'term', 'no_term'");

    [Fact]
    public void ATermDecisionNeedsItsTerm() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [ { "values": ["female"], "decision": "term" } ]
                """)),
            $"fields.Personal.genderAtBirth[0] {Shape}: it needs 'term'");

    /// <summary>"No term" says the values have none, so a term beside it would contradict it.</summary>
    [Fact]
    public void ANoTermDecisionTakesNoTerm() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [
                  { "values": ["x"], "decision": "no_term", "term": "assigned x at birth", "about": "Not a sex." }
                ]
                """)),
            $"fields.Personal.genderAtBirth[0].term {Shape}: only a term entry takes it");

    /// <summary>A deliberate empty records why, where the decision is, rather than in a code comment.</summary>
    [Fact]
    public void ANoTermDecisionNeedsItsReason() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [ { "values": ["x"], "decision": "no_term" } ]
                """)),
            $"fields.Personal.genderAtBirth[0] {Shape}: it needs 'about'");

    [Fact]
    public void AnEntryListsAtLeastOneValue() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [ { "values": [], "decision": "term", "term": "assigned female at birth" } ]
                """)),
            $"fields.Personal.genderAtBirth[0].values {Shape}: it is empty");

    [Fact]
    public void AValueIsANonEmptyString() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [ { "values": ["", 1], "decision": "term", "term": "assigned female at birth" } ]
                """)),
            $"fields.Personal.genderAtBirth[0].values[0] {Shape}: it is empty",
            $"fields.Personal.genderAtBirth[0].values[1] {Shape}: 1 is not a string");

    /// <summary>A served value is trimmed before it is compared, so a value written with whitespace around it could never match.</summary>
    [Fact]
    public void AValueHasNoWhitespaceAroundIt() =>
        AssertProblems(
            Load(File("""
                "Personal.primaryAffiliatedInstitute": [
                  { "values": ["MOU ", "MMCI"], "decision": "term", "term": "Masaryk Memorial Cancer Institute" }
                ]
                """)),
            $"fields.Personal.primaryAffiliatedInstitute[0].values[0] {Shape}: 'MOU ' has whitespace around it, and a served value is trimmed before it is compared");

    /// <summary>A value listed twice would leave a question of which entry wins, so it is refused - within an entry too.</summary>
    [Fact]
    public void AValueListedTwiceUnderOneFieldIsRefused() =>
        AssertProblems(
            Load(File("""
                "Personal.genderAtBirth": [
                  { "values": ["female", "female"], "decision": "term", "term": "assigned female at birth" },
                  { "values": ["female"], "decision": "no_term", "about": "Second thoughts." }
                ]
                """)),
            "fields.Personal.genderAtBirth[0].values[1]: 'female' is already listed under Personal.genderAtBirth, at fields.Personal.genderAtBirth[0].values[0]",
            "fields.Personal.genderAtBirth[1].values[0]: 'female' is already listed under Personal.genderAtBirth, at fields.Personal.genderAtBirth[0].values[0]");

    [Fact]
    public void ACodeListedTwiceUnderOneFieldAndSampleTypeIsRefused()
    {
        var loaded = Load(File("""
            "Material.pathologicalState": [
              { "sample_type": "tissue", "values": ["1", "53"], "decision": "term", "term": "Tumor" },
              { "sample_type": "tissue", "values": ["53"], "decision": "term", "term": "Normal" }
            ]
            """));

        Assert.Equal("MappingFile.DuplicateValue", Assert.Single(loaded.Errors).Code);
        AssertProblems(
            loaded,
            "fields.Material.pathologicalState[1].values[0]: '53' is already listed under Material.pathologicalState for tissue, at fields.Material.pathologicalState[0].values[1]");
    }

    /// <summary>The key is field, value and sample type, so one code under two sample types, or in two fields, is two keys.</summary>
    [Fact]
    public void OneCodeUnderTwoSampleTypesOrTwoFieldsIsTwoKeys()
    {
        var file = Load(File("""
            "Material.materialType": [
              { "sample_type": "serum", "values": ["PS"], "decision": "term", "term": "Peripheral Blood" },
              { "sample_type": "genome", "values": ["PS"], "decision": "term", "term": "Peripheral Blood" }
            ],
            "Biospecimens.biospecimenForm": [
              { "sample_type": "genome", "values": ["PS"], "decision": "term", "term": "Whole Blood" }
            ]
            """)).Value;

        Assert.Equal(MappingAnswer.Mapped("Whole Blood"), file.Lookup(OntologyFields.BiospecimenForm, "PS", TermContext.Material("genome")));
    }

    /// <summary>
    /// Every problem the shape has is reported at once, each with its path - in the order the JSON
    /// Schema is evaluated, which is not always the file's.
    /// </summary>
    [Fact]
    public void EveryProblemIsReportedAtOnce()
    {
        var loaded = Load("""
                {
                  "format_version": 1,
                  "source": "MMCI",
                  "fields": {
                    "Personal.genderAtBirth": [ { "values": ["female"], "decision": "term" } ],
                    "Material.materialType": [ { "sample_type": "blood", "values": ["SD"], "decision": "term", "term": "Peripheral Blood" } ]
                  }
                }
                """);

        Assert.Equal(
            [
                $"fields.Material.materialType[0].sample_type {Shape}: 'blood' is not one of 'tissue', 'serum', 'genome'",
                $"fields.Personal.genderAtBirth[0] {Shape}: it needs 'term'",
                $"source {Shape}: 'MMCI' does not match ^[a-z0-9]+(-[a-z0-9]+)*$",
            ],
            loaded.Errors.Select(error => error.Description).Order(StringComparer.Ordinal));
    }
}
