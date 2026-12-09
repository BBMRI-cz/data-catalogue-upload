using System.Text;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// The checks an extraction file passes when it loads, at <see cref="Extractor.Extract"/>: against the
/// API's target schema - its version, its tables and columns, the columns it requires, the parent keys
/// the engine fills, and hints that fit their column's type. A file that fails one stops the extraction
/// before any data file is read, with every problem and the path to where it sits.
/// </summary>
public sealed class ExtractionFileCheckTests
{
    private const string Namespace = "http://example.org/people";

    /// <summary>
    /// <c>person</c>, a top-level table with a column of every type, and <c>visit</c>, a child table whose
    /// <c>person_id</c> is the parent key the engine fills.
    /// </summary>
    private static readonly TargetSchema Schema = TargetSchema.Parse("""
        {
          "name": "test-api",
          "version": 2,
          "tables": {
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "person_id", "type": "string", "constraints": { "required": true } },
                { "name": "nickname", "type": "string" },
                { "name": "sex", "type": "string", "categories": ["male", "female"] },
                { "name": "age", "type": "integer" },
                { "name": "active", "type": "boolean" },
                { "name": "born", "type": "date" },
                { "name": "seen", "type": "datetime" },
                { "name": "aliases", "type": "list", "itemType": "string" }
              ],
              "primaryKey": ["person_id"]
            },
            "visit": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "visit_id", "type": "string", "constraints": { "required": true } },
                { "name": "person_id", "type": "string", "constraints": { "required": true } },
                { "name": "ward", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } }
              ]
            }
          }
        }
        """).Value;

    private const string PersonId = """ "person_id": { "decision": "mapped", "select": "@id" } """;

    private const string VisitId = """ "visit_id": { "decision": "mapped", "select": "@id" } """;

    private const string DoesNotFit = "does not fit the extraction file's JSON Schema";

    [Fact]
    public void AFileThatPassesEveryCheckIsRun()
    {
        var result = Extract(ExtractionFileText(Person(PersonId)));

        Assert.False(result.IsError, Describe(result));
        Assert.Equal("P1", Assert.Single(result.Value.Records).GetString("person_id"));
    }

    [Theory]
    [InlineData("mmci")]
    [InlineData("mou-2")]
    [InlineData("bbmri-cz-brno")]
    public void ASourceOfLowercaseLettersDigitsAndHyphensIsRun(string source)
    {
        var result = Extract(ExtractionFileText(Person(PersonId), source: source));

        Assert.False(result.IsError, Describe(result));
        Assert.Equal(source, result.Value.Source);
    }

    [Theory]
    [InlineData("MMCI")]
    [InlineData("mmci_2")]
    [InlineData("mmci brno")]
    [InlineData("-mmci")]
    [InlineData("mmci--brno")]
    [InlineData("")]
    public void ASourceOfAnythingElseStopsTheExtraction(string source)
    {
        var result = Extract(ExtractionFileText(Person(PersonId), source: source));

        AssertInvalid(result, $"source {DoesNotFit}: '{source}' does not match ^[a-z0-9]+(-[a-z0-9]+)*$");
    }

    [Theory]
    [InlineData("once")]
    [InlineData("accumulate")]
    public void ATableRepeatsOnceOrAccumulates(string repeats)
    {
        var result = Extract(ExtractionFileText(Person(PersonId, repeats)));

        Assert.False(result.IsError, Describe(result));
    }

    [Theory]
    [InlineData("always")]
    [InlineData("ONCE")]
    public void ATableThatRepeatsAnyOtherWayStopsTheExtraction(string repeats)
    {
        var result = Extract(ExtractionFileText(Person(PersonId, repeats)));

        AssertInvalid(result, $"tables.person.repeats {DoesNotFit}: '{repeats}' is not one of 'once', 'accumulate'");
    }

    [Theory]
    [InlineData("once")]
    [InlineData("accumulate")]
    public void AChildTableThatDeclaresRepeatsStopsTheExtraction(string repeats)
    {
        var result = Extract(ExtractionFileText(Person(PersonId) + "," + $$"""
            "visit": {
              "record": { "join": "nested", "select": "p:visit" },
              "repeats": "{{repeats}}",
              "columns": { "visit_id": { "decision": "mapped", "select": "@id" } }
            }
            """));

        AssertInvalid(result, "tables.visit.repeats is declared on a child table; only a top-level table repeats, as a child table's records belong to its parent's");
    }

    [Theory]
    [InlineData("maybe")]
    [InlineData("Mapped")]
    [InlineData("undecided")]
    public void ALineThatIsNeitherMappedNorNoSourceStopsTheExtraction(string decision)
    {
        var result = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "age": { "decision": "{{decision}}" }
            """)));

        AssertInvalid(result, $"tables.person.columns.age.decision {DoesNotFit}: '{decision}' is not one of 'mapped', 'no_source'");
    }

    [Theory]
    [InlineData("""{ "decision": "mapped" }""", "tables.person.columns.age", "it needs 'select'")]
    [InlineData("""{ "decision": "mapped", "select": 7 }""", "tables.person.columns.age.select", "7 is not a string")]
    [InlineData("""{ "decision": "mapped", "select": "" }""", "tables.person.columns.age.select", "it is empty")]
    [InlineData("""{ "decision": "mapped", "select": "@age", "null_values": "-" }""", "tables.person.columns.age.null_values", "'-' is not an array")]
    [InlineData("""{ "decision": "mapped", "select": "@age", "null_values": ["-", " ? "] }""", "tables.person.columns.age.null_values[1]", @"' ? ' does not match ^\S([\s\S]*\S)?$")]
    [InlineData("""{ "decision": "mapped", "select": "@age", "null_values": ["-", ""] }""", "tables.person.columns.age.null_values[1]", @"'' does not match ^\S([\s\S]*\S)?$")]
    [InlineData("""{ "decision": "mapped", "select": "@age", "null_values": ["-", "-"] }""", "tables.person.columns.age.null_values", "it lists the same value more than once")]
    [InlineData("""{ "decision": "no_source", "select": "@age" }""", "tables.person.columns.age.select", "only a mapped line takes it")]
    [InlineData("""{ "decision": "no_source", "match": "^(.*)$" }""", "tables.person.columns.age.match", "only a mapped line takes it")]
    [InlineData("""{ "decision": "Mapped", "select": "@age" }""", "tables.person.columns.age.decision", "'Mapped' is not one of 'mapped', 'no_source'")]
    [InlineData("""{ "select": "@age" }""", "tables.person.columns.age", "it needs 'decision'")]
    public void ALineOfTheWrongShapeStopsTheExtraction(string line, string path, string reason)
    {
        var result = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "age": {{line}}
            """)));

        AssertInvalid(result, $"{path} {DoesNotFit}: {reason}");
    }

    [Fact]
    public void APropertyTheFormatDoesNotHaveStopsTheExtraction()
    {
        // A misspelt hint would otherwise be ignored, and the line read without it.
        var result = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "age": { "decision": "mapped", "select": "@age", "null_value": ["-"] }
            """)));

        AssertInvalid(result, $"tables.person.columns.age.null_value {DoesNotFit}: the format has no such property here");
    }

    [Theory]
    [InlineData("xmlns", "http://example.org/people")]
    [InlineData("xml", "http://example.org/people")]
    public void ANamespaceXmlReservesStopsTheExtraction(string prefix, string uri)
    {
        var result = Extract(ExtractionFileText(Person(PersonId)).Replace(
            $"\"p\": \"{Namespace}\"",
            $"\"p\": \"{Namespace}\", \"{prefix}\": \"{uri}\"",
            StringComparison.Ordinal));

        var error = AssertStopped(result, "ExtractionFile.Invalid");
        Assert.StartsWith($"files.people.namespaces.{prefix} cannot be declared: ", error.Description, StringComparison.Ordinal);
    }

    [Fact]
    public void AFileOfTheWrongShapeStopsTheExtractionWithEveryProblem()
    {
        var result = Extract($$"""
            {
              "format_version": 1,
              "source": "test-source",
              "schema": "test-api@2",
              "comment": "not a property an extraction file has",
              "tables": { {{Person(PersonId)}} }
            }
            """);

        AssertInvalid(
            result,
            "the extraction file does not fit its JSON Schema: it needs 'files'",
            $"comment {DoesNotFit}: the format has no such property here");
    }

    [Fact]
    public void AFileWithoutAFormatVersionStopsTheExtraction()
    {
        var result = Extract(Replace(ExtractionFileText(Person(PersonId)), "\"format_version\": 1,", ""));

        AssertInvalid(result, "the extraction file does not fit its JSON Schema: it needs 'format_version'");
    }

    [Theory]
    [InlineData("2", "2")]
    [InlineData("0", "0")]
    [InlineData("1.5", "1.5")]
    [InlineData("\"1\"", "'1'")]
    [InlineData("null", "null")]
    public void AFileOfAnotherFormatVersionStopsTheExtraction(string version, string shown)
    {
        var result = Extract(Replace(ExtractionFileText(Person(PersonId)), "\"format_version\": 1,", $"\"format_version\": {version},"));

        var error = AssertStopped(result, "ExtractionFile.FormatVersion");
        Assert.Equal($"format_version is {shown}, but this engine reads format version 1", error.Description);
    }

    [Fact]
    public void AFileOfAnotherFormatVersionIsNotCheckedAgainstThisOnesShape()
    {
        // Another version may have another shape: which version the engine reads is what its writer needs to hear.
        var result = Extract($$"""
            {
              "format_version": 2,
              "source": "test-source",
              "schema": "test-api@2",
              "sources": { "people": { "reader": "xml", "glob": "*.xml" } },
              "tables": { {{Person(PersonId)}} }
            }
            """);

        AssertStopped(result, "ExtractionFile.FormatVersion");
    }

    [Theory]
    [InlineData(
        "\"files\": {",
        "\"inputs\": {",
        new[] { "the extraction file does not fit its JSON Schema: it needs 'files'", $"inputs {DoesNotFit}: the format has no such property here" })]
    [InlineData(
        "\"name\": \"*.xml\"",
        "\"files\": \"*.xml\"",
        new[] { $"files.people {DoesNotFit}: it needs 'name'", $"files.people.files {DoesNotFit}: the format has no such property here" })]
    [InlineData(
        "\"file\": \"people\"",
        "\"input\": \"people\"",
        new[] { $"tables.person.record.input {DoesNotFit}: the format has no such property here" })]
    [InlineData(
        "\"select\": \"/p:people/p:person\"",
        "\"path\": \"/p:people/p:person\"",
        new[] { $"tables.person.record {DoesNotFit}: it needs 'select'", $"tables.person.record.path {DoesNotFit}: the format has no such property here" })]
    public void ANameTheFormatRenamedStopsTheExtraction(string name, string oldName, string[] reasons)
    {
        var result = Extract(Replace(ExtractionFileText(Person(PersonId)), name, oldName));

        AssertInvalid(result, reasons);
    }

    [Fact]
    public void TheJsonSchemaIsCheckedBeforeTheTargetSchema()
    {
        // Wrong in both ways: only its shape is reported, as the target schema checks need a file of the right shape.
        var result = Extract(ExtractionFileText(Person("""
            "shoe_size": { "decision": "mapped", "select": "@shoe", "null_values": "-" }
            """), schema: "test-api@1"));

        Assert.Equal(["ExtractionFile.Invalid"], result.Errors.Select(error => error.Code));
    }

    [Theory]
    [InlineData("test-api@1")]
    [InlineData("test-api@3")]
    [InlineData("other-api@2")]
    public void AFileWrittenForAnotherTargetSchemaVersionStopsTheExtraction(string schema)
    {
        var result = Extract(ExtractionFileText(Person(PersonId), schema: schema));

        var error = AssertStopped(result, "ExtractionFile.SchemaVersion");
        Assert.Equal($"schema names '{schema}', but this API reads test-api@2", error.Description);
    }

    [Fact]
    public void ATableTheTargetSchemaDoesNotHaveStopsTheExtraction()
    {
        var result = Extract(ExtractionFileText($$"""
            {{Person(PersonId)}},
            "pet": { "record": { "file": "people", "select": "/p:people/p:pet" }, "columns": {} }
            """));

        var error = AssertStopped(result, "ExtractionFile.UnknownTable");
        Assert.Equal("tables.pet names a table the target schema test-api does not have", error.Description);
    }

    [Fact]
    public void AColumnTheTargetSchemaDoesNotHaveStopsTheExtraction()
    {
        var result = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "shoe_size": { "decision": "mapped", "select": "@shoe" }
            """)));

        var error = AssertStopped(result, "ExtractionFile.UnknownColumn");
        Assert.Equal("tables.person.columns.shoe_size names a column table 'person' does not have", error.Description);
    }

    [Fact]
    public void ARequiredColumnWithoutALineStopsTheExtraction()
    {
        var result = Extract(ExtractionFileText(Person("""
            "nickname": { "decision": "mapped", "select": "@nickname" }
            """)));

        var error = AssertStopped(result, "ExtractionFile.RequiredColumnNotMapped");
        Assert.Equal("tables.person.columns.person_id is required by the target schema, so it needs a mapped line; it has none", error.Description);
    }

    [Fact]
    public void ARequiredColumnTheSourceHasNoValueForStopsTheExtraction()
    {
        var result = Extract(ExtractionFileText(Person("""
            "person_id": { "decision": "no_source" }
            """)));

        var error = AssertStopped(result, "ExtractionFile.RequiredColumnNotMapped");
        Assert.Equal("tables.person.columns.person_id is required by the target schema, so it needs a mapped line; it has decision 'no_source'", error.Description);
    }

    [Theory]
    [InlineData("""{ "decision": "mapped", "select": "../@id" }""")]
    [InlineData("""{ "decision": "no_source" }""")]
    public void AParentKeyTheEngineFillsTakesNoLine(string line)
    {
        var result = Extract(ExtractionFileText($$"""
            {{Person(PersonId)}},
            {{Visit($$"""
                "visit_id": { "decision": "mapped", "select": "@id" },
                "person_id": {{line}}
                """)}}
            """));

        var error = AssertStopped(result, "ExtractionFile.EngineFilledColumn");
        Assert.Equal(
            "tables.visit.columns.person_id is filled by the engine from the person record it is read under; leave it out",
            error.Description);
    }

    [Fact]
    public void AParentKeyIsNotARequiredColumnToMap()
    {
        var result = Extract(ExtractionFileText($$"""
            {{Person(PersonId)}},
            {{Visit("""
                "visit_id": { "decision": "mapped", "select": "@id" }
                """)}}
            """));

        Assert.False(result.IsError, Describe(result));
    }

    [Fact]
    public void AChildTableWithoutAJoinStopsTheExtraction()
    {
        var result = Extract(ExtractionFileText($$"""
            {{Person(PersonId)}},
            {{Visit(VisitId, record: """{ "select": "p:visit" }""")}}
            """));

        AssertInvalid(result, "tables.visit.record needs a 'join': visit has a foreign key to person, so it says how it is tied to it, 'nested' or 'by_key'");
    }

    [Fact]
    public void AChildTableWithoutAJoinIsReportedWhenItsParentIsNotMappedToo()
    {
        var result = Extract(ExtractionFileText(Visit(VisitId, record: """{ "select": "p:visit" }""")));

        AssertInvalid(
            result,
            "tables.visit.record needs a 'join': visit has a foreign key to person, so it says how it is tied to it, 'nested' or 'by_key'",
            "tables.visit is read under its parent table 'person', which the extraction file does not map");
    }

    [Theory]
    [InlineData("nested")]
    [InlineData("by_key")]
    public void ATopLevelTableWithAJoinStopsTheExtraction(string join)
    {
        var result = Extract(ExtractionFileText(Replace(Person(PersonId), "\"file\": \"people\"", $"\"join\": \"{join}\", \"file\": \"people\"")));

        AssertInvalid(result, $"tables.person.record.join is '{join}', but person has no foreign key to another table, so it has no parent to join");
    }

    [Theory]
    [InlineData("Nested")]
    [InlineData("by-key")]
    [InlineData("inside")]
    public void AJoinThatIsNeitherNestedNorByKeyStopsTheExtraction(string join)
    {
        var result = Extract(ExtractionFileText($$"""
            {{Person(PersonId)}},
            {{Visit(VisitId, record: $$"""{ "join": "{{join}}", "select": "p:visit" }""")}}
            """));

        AssertInvalid(result, $"tables.visit.record.join {DoesNotFit}: '{join}' is not one of 'nested', 'by_key'");
    }

    [Theory]
    [InlineData("sex", "Male")]
    [InlineData("active", "false")]
    [InlineData("age", "0")]
    [InlineData("born", "2020-01-01")]
    [InlineData("seen", "2020-01-01T10:00:00")]
    public void ANullValueTheColumnWouldReadAsAValueStopsTheExtraction(string column, string nullValue)
    {
        var result = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "{{column}}": { "decision": "mapped", "select": "@{{column}}", "null_values": ["-", "{{nullValue}}"] }
            """)));

        var error = AssertStopped(result, "ExtractionFile.HintDoesNotFit");
        Assert.Equal(
            $"tables.person.columns.{column}.null_values holds '{nullValue}', which the line would otherwise read as a value of the column; a null value must be a placeholder the column cannot hold",
            error.Description);
    }

    [Fact]
    public void ANullValueIsReadThroughTheLinesMatchToTellAValueFromAPlaceholder()
    {
        // "--00" matches and reads as 0, a value; "0" does not match, so it can only be a placeholder.
        var value = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "age": { "decision": "mapped", "select": "@age", "null_values": ["--00"], "match": "^--([0-9]+)$" }
            """)));
        var placeholder = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "age": { "decision": "mapped", "select": "@age", "null_values": ["0"], "match": "^--([0-9]+)$" }
            """)));

        AssertStopped(value, "ExtractionFile.HintDoesNotFit");
        Assert.False(placeholder.IsError, Describe(placeholder));
    }

    [Fact]
    public void APlaceholderTheColumnCannotHoldIsANullValue()
    {
        // Any text is a value of a plain string or a list item, so their null values are the reviewer's call.
        var result = Extract(ExtractionFileText(Person($$"""
            {{PersonId}},
            "nickname": { "decision": "mapped", "select": "@nickname", "null_values": ["n/a", "-"] },
            "sex": { "decision": "mapped", "select": "@sex", "null_values": ["unknown"] },
            "age": { "decision": "mapped", "select": "@age", "null_values": ["-", "?"] },
            "active": { "decision": "mapped", "select": "@active", "null_values": ["yes-ish"] },
            "born": { "decision": "mapped", "select": "@born", "null_values": ["--"] },
            "aliases": { "decision": "mapped", "select": "p:alias", "null_values": ["-"] }
            """)));

        Assert.False(result.IsError, Describe(result));
    }

    private static ErrorOr<ExtractionResult> Extract(string extractionFile)
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));
        return Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(extractionFile)), Schema, data.Path, default);
    }

    /// <summary>Asserts the extraction stopped with exactly one error, of <paramref name="code"/>, and returns it.</summary>
    private static Error AssertStopped(ErrorOr<ExtractionResult> result, string code)
    {
        Assert.True(result.IsError, "the extraction ran");
        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        return error;
    }

    /// <summary>
    /// Asserts the extraction stopped on the extraction file's shape: an <c>ExtractionFile.Invalid</c> error
    /// for each of <paramref name="descriptions"/>, in any order, and no other error.
    /// </summary>
    private static void AssertInvalid(ErrorOr<ExtractionResult> result, params string[] descriptions)
    {
        Assert.True(result.IsError, "the extraction ran");
        Assert.All(result.Errors, error => Assert.Equal("ExtractionFile.Invalid", error.Code));
        Assert.Equal(descriptions.Order(StringComparer.Ordinal), result.Errors.Select(error => error.Description).Order(StringComparer.Ordinal));
    }

    /// <summary>
    /// The <c>person</c> table, read from the <c>people</c> files, with <paramref name="columns"/> as its
    /// lines, and <paramref name="repeats"/> when given.
    /// </summary>
    private static string Person(string columns, string? repeats = null) => $$"""
        "person": {
          "record": { "file": "people", "select": "/p:people/p:person" },
          {{(repeats is null ? "" : $"\"repeats\": \"{repeats}\",")}}
          "columns": { {{columns}} }
        }
        """;

    /// <summary>
    /// The <c>visit</c> table, with <paramref name="columns"/> as its lines, read where <paramref name="record"/>
    /// says - by default nested, under each <c>person</c> record.
    /// </summary>
    private static string Visit(string columns, string record = """{ "join": "nested", "select": "p:visit" }""") => $$"""
        "visit": {
          "record": {{record}},
          "columns": { {{columns}} }
        }
        """;

    /// <summary>An extraction file whose one file kind is every <c>*.xml</c> file, mapping <paramref name="tables"/>.</summary>
    private static string ExtractionFileText(string tables, string schema = "test-api@2", string source = "test-source") => $$"""
        {
          "format_version": 1,
          "source": "{{source}}",
          "schema": "{{schema}}",
          "files": {
            "people": {
              "reader": "xml",
              "name": "*.xml",
              "order": "file-name",
              "namespaces": { "p": "{{Namespace}}" }
            }
          },
          "tables": { {{tables}} }
        }
        """;

    /// <summary><paramref name="text"/> with its one <paramref name="from"/> replaced, failing the test when it has none.</summary>
    private static string Replace(string text, string from, string to)
    {
        Assert.Contains(from, text, StringComparison.Ordinal);
        return text.Replace(from, to, StringComparison.Ordinal);
    }

    private static string People(string people) =>
        $"""<?xml version="1.0" encoding="utf-8"?><people xmlns="{Namespace}">{people}</people>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
