using System.Text;
using System.Text.Json;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// The gap list <see cref="Extractor.Extract"/> returns: the target schema columns nobody decided, and the
/// mapped lines that found no value in any record of their table - Tool 1's to-do list, which names columns
/// and counts records but never carries a value.
/// </summary>
public sealed class GapListTests
{
    private const string Namespace = "http://example.org/people";

    /// <summary>
    /// Two top-level tables and a child table whose <c>person_id</c> the engine fills from the person a
    /// visit is read under.
    /// </summary>
    private static readonly TargetSchema Schema = TargetSchema.Parse("""
        {
          "name": "test-api",
          "version": 1,
          "tables": {
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "person_id", "type": "string", "constraints": { "required": true } },
                { "name": "nickname", "type": "string" },
                { "name": "age", "type": "integer" },
                { "name": "aliases", "type": "list", "itemType": "string" }
              ],
              "primaryKey": ["person_id"]
            },
            "visit": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "visit_id", "type": "string" },
                { "name": "person_id", "type": "string", "constraints": { "required": true } },
                { "name": "place", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } }
              ]
            },
            "pet": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "pet_id", "type": "string" },
                { "name": "name", "type": "string" }
              ],
              "primaryKey": ["pet_id"]
            }
          }
        }
        """).Value;

    [Fact]
    public void UndecidedIsEveryColumnWithoutALineButThoseTheEngineFills()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));

        var gaps = Extract(data, Person(
            ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
            ("nickname", """{ "decision": "no_source" }""")));

        Assert.Equal(
            ["person.age", "person.aliases", "visit.visit_id", "visit.place", "pet.pet_id", "pet.name"],
            gaps.Undecided);
    }

    [Fact]
    public void FoundNothingIsEachMappedLineThatFoundNoValueInAnyRecordOfItsTable()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1" nickname="-" age="40"/><person id="P2"/>"""))
            .With("b.xml", People("""<person id="P3" nickname="  "/>"""));

        var gaps = Extract(data, Person(
            ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
            ("nickname", """{ "decision": "mapped", "select": "@nickname", "null_values": ["-"] }"""),
            ("age", """{ "decision": "mapped", "select": "@age" }"""),
            ("aliases", """{ "decision": "mapped", "select": "p:alias" }""")));

        Assert.Equal(
            [new EmptyColumn("person.nickname", Records: 3, Empty: 3), new EmptyColumn("person.aliases", Records: 3, Empty: 3)],
            gaps.FoundNothing);
    }

    [Fact]
    public void ATableThatReadNoRecordsListsNothing()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" nickname="Ann"/>"""));

        var gaps = Extract(data, string.Join(
            ", ",
            Person(
                ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
                ("nickname", """{ "decision": "mapped", "select": "@nickname" }""")),
            Table(
                "pet",
                "/p:people/p:pet",
                ("pet_id", """{ "decision": "mapped", "select": "@id" }"""),
                ("name", """{ "decision": "mapped", "select": "@name" }"""))));

        Assert.Empty(gaps.FoundNothing);
    }

    [Fact]
    public void AChildTablesLineIsListedWhenNoRecordUnderAnyParentFoundAValue()
    {
        using var data = new DataDirectory().With(
            "a.xml",
            People("""<person id="P1"><visit id="V1"/><visit id="V2" place=" "/></person><person id="P2"><visit id="V3"/></person>"""));

        var gaps = Extract(data, string.Join(
            ", ",
            Person(("person_id", """{ "decision": "mapped", "select": "@id" }""")),
            Child(
                "visit",
                "p:visit",
                ("visit_id", """{ "decision": "mapped", "select": "@id" }"""),
                ("place", """{ "decision": "mapped", "select": "@place" }"""))));

        Assert.Equal([new EmptyColumn("visit.place", Records: 3, Empty: 3)], gaps.FoundNothing);
    }

    [Fact]
    public void AChildTableThatReadNoRecordsUnderAnyParentListsNothing()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/><person id="P2"/>"""));

        var gaps = Extract(data, string.Join(
            ", ",
            Person(("person_id", """{ "decision": "mapped", "select": "@id" }""")),
            Child("visit", "p:visit", ("place", """{ "decision": "mapped", "select": "@place" }"""))));

        Assert.Empty(gaps.FoundNothing);
    }

    [Fact]
    public void FoundNothingFollowsTheTargetSchemasOrderNotTheExtractionFiles()
    {
        // The file maps pet before person; the target schema has person, then visit, then pet.
        using var data = new DataDirectory().With(
            "a.xml",
            People("""<person id="P1"><visit id="V1"/></person><pet id="Q1"/>"""));

        var gaps = Extract(data, string.Join(
            ", ",
            Table(
                "pet",
                "/p:people/p:pet",
                ("pet_id", """{ "decision": "mapped", "select": "@id" }"""),
                ("name", """{ "decision": "mapped", "select": "@name" }""")),
            Person(
                ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
                ("nickname", """{ "decision": "mapped", "select": "@nickname" }""")),
            Child("visit", "p:visit", ("place", """{ "decision": "mapped", "select": "@place" }"""))));

        Assert.Equal(["person.nickname", "visit.place", "pet.name"], gaps.FoundNothing.Select(gap => gap.Column));
    }

    [Fact]
    public void AValueThatFailsToDecodeWasFoundAndItsFailedRecordStillCounts()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1" age="old"/><person id="P2"/>"""));

        var result = Extractor.Extract(
            ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText(Person(
                ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
                ("nickname", """{ "decision": "mapped", "select": "@nickname" }"""),
                ("age", """{ "decision": "mapped", "select": "@age" }"""))))),
            Schema,
            data.Path,
            default).Value;

        Assert.Equal("age", Assert.Single(result.Errors).Column);
        Assert.Equal([new EmptyColumn("person.nickname", Records: 2, Empty: 2)], result.Gaps.FoundNothing);
    }

    [Fact]
    public void TheGapListNeverCarriesAValueOrAnIdentifier()
    {
        // Every value a gap could have come from - read, failed, placeholder or data file name - is distinct,
        // and both lists have entries: the nickname is only ever a placeholder, and the visit and pet tables
        // have no lines.
        using var data = new DataDirectory().With(
            "export-P-9137.xml",
            People("""<person id="P-9137" nickname="--" age="seventy"><alias>Zelda</alias></person><person id="P-2201" nickname="--"><alias>Quill</alias></person>"""));

        var gaps = Extract(data, Person(
            ("person_id", """{ "decision": "mapped", "select": "@id" }"""),
            ("nickname", """{ "decision": "mapped", "select": "@nickname", "null_values": ["--"] }"""),
            ("age", """{ "decision": "mapped", "select": "@age" }"""),
            ("aliases", """{ "decision": "mapped", "select": "p:alias" }""")));
        var json = JsonSerializer.Serialize(gaps);

        Assert.NotEmpty(gaps.Undecided);
        Assert.Equal([new EmptyColumn("person.nickname", Records: 2, Empty: 2)], gaps.FoundNothing);
        Assert.All(
            ["P-9137", "P-2201", "--", "seventy", "Zelda", "Quill", "export"],
            value => Assert.DoesNotContain(value, json, StringComparison.Ordinal));
    }

    private static GapList Extract(DataDirectory data, string tables)
    {
        var result = Extractor.Extract(
            ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText(tables))),
            Schema,
            data.Path,
            default);
        Assert.False(result.IsError, Describe(result));
        return result.Value.Gaps;
    }

    /// <summary>An extraction file reading the tables <paramref name="tables"/> maps from every <c>*.xml</c> file.</summary>
    private static string ExtractionFileText(string tables) => $$"""
        {
          "format_version": 1,
          "source": "test-source",
          "schema": "test-api@1",
          "files": {
            "people": { "reader": "xml", "name": "*.xml", "namespaces": { "p": "{{Namespace}}" } }
          },
          "tables": { {{tables}} }
        }
        """;

    /// <summary>The <c>person</c> table, one record per <c>&lt;person&gt;</c>, with these lines.</summary>
    private static string Person(params (string Column, string Line)[] lines) =>
        Table("person", "/p:people/p:person", lines);

    private static string Table(string table, string path, params (string Column, string Line)[] lines) =>
        Lines(table, $$"""{ "file": "people", "select": "{{path}}" }""", lines);

    /// <summary>A child table: its records are read relative to each record of its parent.</summary>
    private static string Child(string table, string path, params (string Column, string Line)[] lines) =>
        Lines(table, $$"""{ "join": "nested", "select": "{{path}}" }""", lines);

    private static string Lines(string table, string record, (string Column, string Line)[] lines) => $$"""
        "{{table}}": {
          "record": {{record}},
          "columns": { {{string.Join(", ", lines.Select(line => $"\"{line.Column}\": {line.Line}"))}} }
        }
        """;

    private static string People(string people) =>
        $"""<?xml version="1.0" encoding="utf-8"?><people xmlns="{Namespace}">{people}</people>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
