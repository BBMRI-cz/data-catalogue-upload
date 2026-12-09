using System.Security.Cryptography;
using System.Text;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// <see cref="Extractor.Extract"/>, the engine's one entry point: an extraction file and a target schema
/// in, the top-level records and the per-record errors out, over real XML files in a throwaway data
/// directory.
/// </summary>
public sealed class ExtractorTests
{
    private const string Namespace = "http://example.org/people";

    /// <summary>
    /// One top-level table with a column of every type the engine decodes. No column is required, so a
    /// test maps only the columns it reads; the required-column check is <see cref="ExtractionFileCheckTests"/>'.
    /// </summary>
    private static readonly TargetSchema Schema = TargetSchema.Parse("""
        {
          "name": "test-api",
          "version": 1,
          "tables": {
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "person_id", "type": "string" },
                { "name": "nickname", "type": "string" },
                { "name": "sex", "type": "string", "categories": ["male", "female"] },
                { "name": "age", "type": "integer" },
                { "name": "score", "type": "number" },
                { "name": "active", "type": "boolean" },
                { "name": "born", "type": "date" },
                { "name": "seen", "type": "datetime" },
                { "name": "aliases", "type": "list", "itemType": "string" }
              ],
              "primaryKey": ["person_id"]
            }
          }
        }
        """).Value;

    [Fact]
    public void ReadsARecordFromEachElementTheRecordPathMatches()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"/><person id="P2"/>"""))
            .With("b.xml", People("""<person id="P3"/>"""));

        var result = Extract(data, Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")));

        Assert.Collection(
            result.Records,
            record => AssertRecord(record, "a.xml", "P1"),
            record => AssertRecord(record, "a.xml", "P2"),
            record => AssertRecord(record, "b.xml", "P3"));
        Assert.Empty(result.Errors);

        static void AssertRecord(ExtractedRecord record, string dataFile, string id)
        {
            Assert.Equal("person", record.Table);
            Assert.Equal(dataFile, record.DataFile);
            Assert.Equal(id, record.GetString("person_id"));
            Assert.Empty(record.Children);
        }
    }

    [Fact]
    public void ReportsTheExtractionFilesSourceAndHash()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));
        var text = ExtractionFileText(Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")));

        var result = Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(text)), Schema, data.Path, default);

        Assert.False(result.IsError, Describe(result));
        Assert.Equal("test-source", result.Value.Source);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text))), result.Value.FileHash);
    }

    [Fact]
    public void ReadsTheDataFilesTheGlobMatchesRegardlessOfCaseInOrdinalFileNameOrder()
    {
        using var data = new DataDirectory()
            .With("exports/b.xml", People("""<person id="B"/>"""))
            .With("exports/C.XML", People("""<person id="C"/>"""))
            .With("exports/a.xml", People("""<person id="A"/>"""))
            .With("exports/notes.txt", "not an export")
            .With("elsewhere.xml", People("""<person id="X"/>"""));

        var result = Extract(data, Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")), files: "exports/*.xml");

        Assert.Equal(["exports/C.XML", "exports/a.xml", "exports/b.xml"], result.Records.Select(record => record.DataFile));
        Assert.Equal(["C", "A", "B"], result.Records.Select(record => record.GetString("person_id")));
    }

    [Fact]
    public void TrimsEveryValueAndReadsAnEmptyOneAsNull()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="  P1  " nickname="   "><note> Ann  Lee </note></person>"""));

        var record = Single(data, Lines(
            ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
            ("nickname", """{ "decision": "mapped", "select": "@nickname" }""")));

        Assert.Equal("P1", record.GetString("person_id"));
        Assert.Null(record.GetString("nickname"));
    }

    [Fact]
    public void KeepsTheInsideOfAStringAsTheSourceSpellsIt()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><nickname> Ann  Lee </nickname></person>"""));

        var record = Single(data, Lines(("nickname", """{ "decision": "mapped", "select": "p:nickname" }""")));

        Assert.Equal("Ann  Lee", record.GetString("nickname"));
    }

    [Fact]
    public void ReadsAListedNullValueAsNull()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1" nickname=" - "/><person id="P2" nickname="--"/>"""));

        var result = Extract(data, Lines(
            ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
            ("nickname", """{ "decision": "mapped", "select": "@nickname", "null_values": ["-"] }""")));

        Assert.Equal([null, "--"], result.Records.Select(record => record.GetString("nickname")));
    }

    [Fact]
    public void AMatchKeepsItsFirstCaptureGroupForTheTypeToDecode()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" age="--07"/>"""));

        var record = Single(data, Lines(("age", """{ "decision": "mapped", "select": "@age", "match": "^--(\\d{2})$" }""")));

        Assert.Equal(7, record.GetInteger("age"));
    }

    [Fact]
    public void AMatchWithoutAGroupKeepsTheWholeMatch()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" nickname="code ABC-12 end"/>"""));

        var record = Single(data, Lines(("nickname", """{ "decision": "mapped", "select": "@nickname", "match": "[A-Z]+-[0-9]+" }""")));

        Assert.Equal("ABC-12", record.GetString("nickname"));
    }

    [Fact]
    public void AMatchThatKeepsNothingLeavesNoValue()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1" nickname="code:"/><person id="P2"><alias>id:</alias><alias>id:A1</alias></person>"""));

        var result = Extract(data, Lines(
            ("nickname", """{ "decision": "mapped", "select": "@nickname", "match": "^code:(.*)$" }"""),
            ("aliases", """{ "decision": "mapped", "select": "p:alias", "match": "^id:(.*)$" }""")));

        Assert.Empty(result.Errors);
        Assert.Null(result.Records[0].GetString("nickname"));
        Assert.Equal(["A1"], result.Records[1].GetList("aliases"));
    }

    [Fact]
    public void NullValuesAreReadBeforeTheMatch()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" age="-"/>"""));

        var result = Extract(data, Lines(("age", """{ "decision": "mapped", "select": "@age", "null_values": ["-"], "match": "^--(\\d{2})$" }""")));

        Assert.Null(Assert.Single(result.Records).GetInteger("age"));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void AValueTheMatchDoesNotFitFailsItsRecord()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" age="July"/><person id="P2" age="--05"/>"""));

        var result = Extract(data, Lines(
            ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
            ("age", """{ "decision": "mapped", "select": "@age", "match": "^--(\\d{2})$" }""")));

        Assert.Equal("P2", Assert.Single(result.Records).GetString("person_id"));
        var error = Assert.Single(result.Errors);
        Assert.Equal(new RecordError("a.xml", "age", "'July' does not match ^--(\\d{2})$"), error);
    }

    [Theory]
    [InlineData("42", 42)]
    [InlineData("+42", 42)]
    [InlineData("-3", -3)]
    [InlineData(" 0 ", 0)]
    public void DecodesAnInteger(string text, int expected)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" age="{text}"/>"""));

        var record = Single(data, Lines(("age", """{ "decision": "mapped", "select": "@age" }""")));

        Assert.Equal(expected, record.GetInteger("age"));
    }

    [Theory]
    [InlineData("4.0")]
    [InlineData("1,000")]
    [InlineData("1 000")]
    [InlineData("forty")]
    [InlineData("99999999999")]
    public void AValueThatIsNotAnIntegerFailsItsRecord(string text)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" age="{text}"/>"""));

        var result = Extract(data, Lines(("age", """{ "decision": "mapped", "select": "@age" }""")));

        Assert.Empty(result.Records);
        Assert.Equal(new RecordError("a.xml", "age", $"'{text}' is not an integer"), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("3.5", 3.5)]
    [InlineData("-0.25", -0.25)]
    [InlineData("+42", 42)]
    [InlineData(".5", 0.5)]
    [InlineData("99999999999", 99999999999)]
    [InlineData(" 640.32 ", 640.32)]
    public void DecodesANumberWithADecimalPoint(string text, double expected)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" score="{text}"/>"""));

        var record = Single(data, Lines(("score", """{ "decision": "mapped", "select": "@score" }""")));

        Assert.Equal(expected, record.GetNumber("score"));
    }

    [Theory]
    [InlineData("3,5")]
    [InlineData("1,000.5")]
    [InlineData("1 000")]
    [InlineData("1e3")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("ninety")]
    public void AValueThatIsNotANumberFailsItsRecord(string text)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" score="{text}"/>"""));

        var result = Extract(data, Lines(("score", """{ "decision": "mapped", "select": "@score" }""")));

        Assert.Empty(result.Records);
        Assert.Equal(new RecordError("a.xml", "score", $"'{text}' is not a number"), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("true", true)]
    [InlineData("TRUE", true)]
    [InlineData("false", false)]
    [InlineData("False", false)]
    public void DecodesABooleanInAnyCase(string text, bool expected)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" active="{text}"/>"""));

        var record = Single(data, Lines(("active", """{ "decision": "mapped", "select": "@active" }""")));

        Assert.Equal(expected, record.GetBoolean("active"));
    }

    [Theory]
    [InlineData("yes")]
    [InlineData("1")]
    public void AValueThatIsNotABooleanFailsItsRecord(string text)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" active="{text}"/>"""));

        var result = Extract(data, Lines(("active", """{ "decision": "mapped", "select": "@active" }""")));

        Assert.Equal(new RecordError("a.xml", "active", $"'{text}' is neither true nor false"), Assert.Single(result.Errors));
    }

    [Fact]
    public void DecodesADate()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" born="2022-12-07"/>"""));

        var record = Single(data, Lines(("born", """{ "decision": "mapped", "select": "@born" }""")));

        Assert.Equal(new DateOnly(2022, 12, 7), record.GetDate("born"));
    }

    [Theory]
    [InlineData("2022-12-07T07:35:00")]
    [InlineData("2022-13-07")]
    [InlineData("someday")]
    public void AValueThatIsNotADateFailsItsRecord(string text)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" born="{text}"/>"""));

        var result = Extract(data, Lines(("born", """{ "decision": "mapped", "select": "@born" }""")));

        Assert.Equal(new RecordError("a.xml", "born", $"'{text}' is not a date"), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("2023-03-24T11:15:00", 11, 15)]
    [InlineData("2023-03-24", 0, 0)]
    public void DecodesADateTimeWithOrWithoutATimeOfDay(string text, int hour, int minute)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" seen="{text}"/>"""));

        var record = Single(data, Lines(("seen", """{ "decision": "mapped", "select": "@seen" }""")));

        Assert.Equal(new DateTime(2023, 3, 24, hour, minute, 0), record.GetDateTime("seen"));
    }

    [Fact]
    public void AValueThatIsNotADateTimeFailsItsRecord()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" seen="last week"/>"""));

        var result = Extract(data, Lines(("seen", """{ "decision": "mapped", "select": "@seen" }""")));

        Assert.Equal(new RecordError("a.xml", "seen", "'last week' is not a date and time"), Assert.Single(result.Errors));
    }

    [Theory]
    [InlineData("male", "male")]
    [InlineData("Female", "female")]
    [InlineData("MALE", "male")]
    public void AcceptsAListedCategoryInAnyCaseAsTheTargetSchemaSpellsIt(string text, string expected)
    {
        using var data = new DataDirectory().With("a.xml", People($"""<person id="P1" sex="{text}"/>"""));

        var record = Single(data, Lines(("sex", """{ "decision": "mapped", "select": "@sex" }""")));

        Assert.Equal(expected, record.GetString("sex"));
    }

    [Fact]
    public void AValueThatIsNotAListedCategoryFailsItsRecord()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" sex="M"/>"""));

        var result = Extract(data, Lines(("sex", """{ "decision": "mapped", "select": "@sex" }""")));

        Assert.Equal(new RecordError("a.xml", "sex", "'M' is not one of male, female"), Assert.Single(result.Errors));
    }

    [Fact]
    public void AListTakesEveryNodeItsSelectorMatchesTrimmedWithEmptiesDropped()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"><aliases><alias> Ann </alias><alias>  </alias><alias>Annie</alias></aliases></person>"""));

        var record = Single(data, Lines(("aliases", """{ "decision": "mapped", "select": "p:aliases/p:alias" }""")));

        Assert.Equal(["Ann", "Annie"], record.GetList("aliases"));
    }

    [Fact]
    public void AListAppliesNullValuesAndTheMatchToEachItem()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"><alias>-</alias><alias>id:A1</alias><alias>id:B2</alias></person>"""));

        var record = Single(data, Lines(("aliases", """{ "decision": "mapped", "select": "p:alias", "null_values": ["-"], "match": "^id:(.+)$" }""")));

        Assert.Equal(["A1", "B2"], record.GetList("aliases"));
    }

    [Fact]
    public void AnyOtherColumnTakesTheFirstNodeItsSelectorMatches()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"><nickname>first</nickname><nickname>second</nickname></person>"""));

        var record = Single(data, Lines(("nickname", """{ "decision": "mapped", "select": "p:nickname" }""")));

        Assert.Equal("first", record.GetString("nickname"));
    }

    [Fact]
    public void AColumnWithoutAValueOrAMappedLineIsEmpty()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));

        var record = Single(data, Lines(
            ("person_id", """{ "decision": "mapped", "select": "@id", "about": "Read by reviewers; ignored by the engine." }"""),
            ("nickname", """{ "decision": "mapped", "select": "p:nickname" }"""),
            ("aliases", """{ "decision": "mapped", "select": "p:alias" }"""),
            ("sex", """{ "decision": "no_source", "about": "This source does not record sex." }""")));

        Assert.Null(record.GetString("nickname"));
        Assert.Empty(record.GetList("aliases"));
        Assert.Null(record.GetString("sex"));
        Assert.Null(record.GetInteger("age"));
        Assert.Null(record.GetNumber("score"));
        Assert.Equal(
            ["person_id", "nickname", "sex", "age", "score", "active", "born", "seen", "aliases"],
            record.Values.Keys);
    }

    [Fact]
    public void ARecordWithSeveralBadValuesFailsOnceNamingEachColumn()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" age="old" sex="x"/>"""));

        var result = Extract(data, Lines(
            ("sex", """{ "decision": "mapped", "select": "@sex" }"""),
            ("age", """{ "decision": "mapped", "select": "@age" }""")));

        Assert.Empty(result.Records);
        Assert.Equal(
            new RecordError("a.xml", null, "sex: 'x' is not one of male, female; age: 'old' is not an integer"),
            Assert.Single(result.Errors));
    }

    [Fact]
    public void ADataFileThatIsNotXmlFailsItsRecordsAndTheRestAreRead()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"/>"""))
            .With("b.xml", """<people xmlns="http://example.org/people"><person id="P2">""")
            .With("c.xml", People("""<person id="P3"/>"""));

        var result = Extract(data, Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")));

        Assert.Equal(["P1", "P3"], result.Records.Select(record => record.GetString("person_id")));
        var error = Assert.Single(result.Errors);
        Assert.Equal("b.xml", error.DataFile);
        Assert.Null(error.Column);
        Assert.NotEmpty(error.Reason);
    }

    [Fact]
    public void AMissingDirectoryStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));

        var result = TryExtract(data, Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")), files: "exports/*.xml");

        Assert.True(result.IsError);
        Assert.Equal("Extraction.DirectoryMissing", result.FirstError.Code);
    }

    [Fact]
    public void AFileKindNoDataFileMatchesStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.txt", "not an export");

        var result = TryExtract(data, Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")));

        Assert.True(result.IsError);
        Assert.Equal("Extraction.NoDataFiles", result.FirstError.Code);
    }

    [Theory]
    [InlineData("""{ "decision": "mapped", "select": "@id" """, "ExtractionFile.InvalidJson")]
    [InlineData("""{ "decision": "mapped" }""", "ExtractionFile.Invalid")]
    [InlineData("""{ "decision": "maybe", "select": "@id" }""", "ExtractionFile.Invalid")]
    [InlineData("""{ "decision": "mapped", "select": "q:id" }""", "ExtractionFile.InvalidSelector")]
    [InlineData("""{ "decision": "mapped", "select": "@id[" }""", "ExtractionFile.InvalidSelector")]
    [InlineData("""{ "decision": "mapped", "select": "@id", "match": "(unclosed" }""", "ExtractionFile.InvalidMatch")]
    public void AnExtractionFileThatCannotBeUsedStopsTheExtraction(string line, string code)
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));

        var result = TryExtract(data, Lines(("person_id", line)));

        Assert.True(result.IsError);
        Assert.Equal(code, result.FirstError.Code);
    }

    [Fact]
    public void AReaderTheEngineDoesNotHaveStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));
        var text = ExtractionFileText(Lines(("person_id", """{ "decision": "mapped", "select": "@id" }""")))
            .Replace("\"reader\": \"xml\"", "\"reader\": \"csv\"", StringComparison.Ordinal);

        var result = Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(text)), Schema, data.Path, default);

        Assert.True(result.IsError);
        Assert.Equal("ExtractionFile.Unsupported", result.FirstError.Code);
    }

    private static ExtractedRecord Single(DataDirectory data, string columns)
    {
        var result = Extract(data, columns);
        Assert.Empty(result.Errors);
        return Assert.Single(result.Records);
    }

    private static ExtractionResult Extract(DataDirectory data, string columns, string files = "*.xml")
    {
        var result = TryExtract(data, columns, files);
        Assert.False(result.IsError, Describe(result));
        return result.Value;
    }

    private static ErrorOr<ExtractionResult> TryExtract(DataDirectory data, string columns, string files = "*.xml") =>
        Extractor.Extract(
            ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText(columns, files))),
            Schema,
            data.Path,
            default);

    /// <summary>An extraction file reading <c>person</c> records from every file <paramref name="files"/> matches.</summary>
    private static string ExtractionFileText(string columns, string files = "*.xml") => $$"""
        {
          "format_version": 1,
          "source": "test-source",
          "schema": "test-api@1",
          "files": {
            "people": {
              "reader": "xml",
              "name": "{{files}}",
              "order": "file-name",
              "namespaces": { "p": "{{Namespace}}" }
            }
          },
          "tables": {
            "person": {
              "record": { "file": "people", "select": "/p:people/p:person" },
              "columns": { {{columns}} }
            }
          }
        }
        """;

    private static string Lines(params (string Column, string Line)[] lines) =>
        string.Join(", ", lines.Select(line => $"\"{line.Column}\": {line.Line}"));

    private static string People(string people) =>
        $"""<?xml version="1.0" encoding="utf-8"?><people xmlns="{Namespace}">{people}</people>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
