using System.Text;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// How <see cref="Extractor.Extract"/> reads a top-level record that recurs across data files, as its
/// table's <c>repeats</c> says: <c>once</c> (the default) refuses a key read more than once, and
/// <c>accumulate</c> returns every copy, for the API to fold.
/// </summary>
public sealed class RepeatsTests
{
    private const string Namespace = "http://example.org/people";

    /// <summary><c>person</c>, keyed on <c>person_id</c>, and <c>pet</c>, read under each person.</summary>
    private static readonly TargetSchema Schema = TargetSchema.Parse("""
        {
          "name": "test-api",
          "version": 1,
          "tables": {
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "person_id", "type": "string" },
                { "name": "age", "type": "integer" }
              ],
              "primaryKey": ["person_id"]
            },
            "pet": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "pet_id", "type": "string" },
                { "name": "person_id", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } }
              ]
            }
          }
        }
        """).Value;

    [Fact]
    public void ByDefaultAKeyReadFromSeveralDataFilesIsOneErrorAndNoneOfItsCopiesIsReturned()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"/><person id="P2"/>"""))
            .With("b.xml", People("""<person id="P1"/><person id="P3"/>"""));

        var result = Extract(data, Person());

        Assert.Equal(["P2", "P3"], result.Records.Select(record => record.GetString("person_id")));
        var error = Assert.Single(result.Errors);
        Assert.Equal(new RecordError("a.xml", "person_id", "'P1' appears in 2 records (a.xml, b.xml), and person repeats once, so none of them is read"), error);
    }

    [Fact]
    public void OnceRefusesAKeyReadTwiceFromOneDataFile()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/><person id="P1"/><person id="P1"/>"""));

        var result = Extract(data, Person("once"));

        Assert.Empty(result.Records);
        Assert.Equal(new RecordError("a.xml", "person_id", "'P1' appears in 3 records (a.xml), and person repeats once, so none of them is read"), Assert.Single(result.Errors));
    }

    [Fact]
    public void OnceCountsACopyThatFailedAndReportsTheRepeatInsteadOfItsFailure()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1" age="old"/><person id="P2" age="x"/>"""))
            .With("b.xml", People("""<person id="P1" age="40"/>"""));

        var result = Extract(data, Person());

        Assert.Empty(result.Records);
        Assert.Equal(
            [
                new RecordError("a.xml", "person_id", "'P1' appears in 2 records (a.xml, b.xml), and person repeats once, so none of them is read"),
                new RecordError("a.xml", "age", "'x' is not an integer"),
            ],
            result.Errors);
    }

    [Fact]
    public void OnceNeverTakesARecordWithoutAKeyForACopy()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person age="40"/><person id=" " age="41"/>"""))
            .With("b.xml", People("""<person age="42"/>"""));

        var result = Extract(data, Person());

        Assert.Equal([40, 41, 42], result.Records.Select(record => record.GetInteger("age")));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void OnceNamesEachColumnOfAKeyOfSeveral()
    {
        var schema = TargetSchema.Parse("""
            {
              "name": "test-api",
              "version": 1,
              "tables": {
                "visit": {
                  "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
                  "fields": [
                    { "name": "ward", "type": "string" },
                    { "name": "day", "type": "date" },
                    { "name": "bed", "type": "integer" }
                  ],
                  "primaryKey": ["ward", "day"]
                }
              }
            }
            """).Value;
        var file = ExtractionFileText([$$"""
            "visit": {
              "record": { "file": "people", "select": "/p:people/p:visit" },
              "columns": {
                "ward": { "decision": "mapped", "select": "@ward" },
                "day": { "decision": "mapped", "select": "@day" },
                "bed": { "decision": "mapped", "select": "@bed" }
              }
            }
            """]);
        using var data = new DataDirectory()
            .With("a.xml", People("""<visit ward="A" day="2024-05-01" bed="1"/><visit ward="A" day="2024-05-02" bed="1"/>"""))
            .With("b.xml", People("""<visit ward="A" day="2024-05-01" bed="2"/>"""));

        var result = Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(file)), schema, data.Path, default);

        Assert.False(result.IsError, Describe(result));
        Assert.Equal([new DateOnly(2024, 5, 2)], result.Value.Records.Select(record => record.GetDate("day")));
        Assert.Equal(
            new RecordError("a.xml", null, "key ward 'A', day '2024-05-01' appears in 2 records (a.xml, b.xml), and visit repeats once, so none of them is read"),
            Assert.Single(result.Value.Errors));
    }

    [Theory]
    [InlineData(null, RepeatStrategy.Once)]
    [InlineData("once", RepeatStrategy.Once)]
    [InlineData("accumulate", RepeatStrategy.Accumulate)]
    public void TheResultSaysHowEachTopLevelTableRepeats(string? repeats, RepeatStrategy expected)
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><pet id="T1"/></person>"""));

        var result = Extract(data, Person(repeats), """
            "pet": { "record": { "join": "nested", "select": "p:pet" }, "columns": { "pet_id": { "decision": "mapped", "select": "@id" } } }
            """);

        Assert.Equal(new Dictionary<string, RepeatStrategy> { ["person"] = expected }, result.Repeats);
    }

    [Fact]
    public void AccumulateReturnsEveryCopyOfAKeyInFileOrder()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1" age="40"/><person id="P2"/>"""))
            .With("b.xml", People("""<person id="P1" age="41"/>"""));

        var result = Extract(data, Person("accumulate"));

        Assert.Equal(
            [("a.xml", "P1", 40), ("a.xml", "P2", null), ("b.xml", "P1", 41)],
            result.Records.Select(record => (record.DataFile, record.GetString("person_id"), record.GetInteger("age"))));
        Assert.Empty(result.Errors);
    }

    private static ExtractionResult Extract(DataDirectory data, params string[] tables)
    {
        var result = TryExtract(data, tables);
        Assert.False(result.IsError, Describe(result));
        return result.Value;
    }

    private static ErrorOr<ExtractionResult> TryExtract(DataDirectory data, params string[] tables) =>
        Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText(tables))), Schema, data.Path, default);

    /// <summary>An extraction file reading every <c>.xml</c> file of the data directory, mapping <paramref name="tables"/>.</summary>
    private static string ExtractionFileText(string[] tables) => $$"""
        {
          "format_version": 1,
          "source": "test-source",
          "schema": "test-api@1",
          "files": {
            "people": { "reader": "xml", "name": "*.xml", "order": "file-name", "namespaces": { "p": "{{Namespace}}" } }
          },
          "tables": { {{string.Join(", ", tables)}} }
        }
        """;

    /// <summary>
    /// The <c>person</c> table, its id and age mapped, repeating as <paramref name="repeats"/> says - or,
    /// when it is null, declaring nothing, so the default applies.
    /// </summary>
    private static string Person(string? repeats = null) => $$"""
        "person": {
          "record": { "file": "people", "select": "/p:people/p:person" },
          {{(repeats is null ? "" : $"\"repeats\": \"{repeats}\",")}}
          "columns": {
            "person_id": { "decision": "mapped", "select": "@id" },
            "age": { "decision": "mapped", "select": "@age" }
          }
        }
        """;

    private static string People(string people) =>
        $"""<?xml version="1.0" encoding="utf-8"?><people xmlns="{Namespace}">{people}</people>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
