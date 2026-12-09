using System.Text;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// Child tables at <see cref="Extractor.Extract"/>: a table with a foreign key to another is read under
/// that table's records, relative to each one, with its parent key filled from the record it was read
/// under.
/// </summary>
public sealed class ChildTableTests
{
    private const string Namespace = "http://example.org/people";

    /// <summary>
    /// People; the pets and visits read under each person; the toys read under each pet; and vet bills,
    /// which reference both a person and a pet, with their lines.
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
                { "name": "age", "type": "integer" }
              ],
              "primaryKey": ["person_id"]
            },
            "pet": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "pet_id", "type": "string" },
                { "name": "person_id", "type": "string", "constraints": { "required": true } },
                { "name": "age", "type": "integer" }
              ],
              "primaryKey": ["pet_id"],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } }
              ]
            },
            "visit": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "visit_id", "type": "string" },
                { "name": "person_id", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } }
              ]
            },
            "toy": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "toy_id", "type": "string" },
                { "name": "pet_id", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["pet_id"], "reference": { "resource": "pet", "fields": ["pet_id"] } }
              ]
            },
            "vet_bill": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "bill_id", "type": "string" },
                { "name": "person_id", "type": "string" },
                { "name": "pet_id", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } },
                { "fields": ["pet_id"], "reference": { "resource": "pet", "fields": ["pet_id"] } }
              ]
            },
            "bill_line": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "bill_id", "type": "string" },
                { "name": "amount", "type": "integer" }
              ],
              "foreignKeys": [
                { "fields": ["bill_id"], "reference": { "resource": "vet_bill", "fields": ["bill_id"] } }
              ]
            }
          }
        }
        """).Value;

    [Fact]
    public void ReadsAChildRecordUnderTheParentRecordItSitsInWithTheParentKeyFilled()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""
                <person id="P1"><pets><pet id="D1"/><pet id="D2"/></pets></person>
                <person id="P2"><pets><pet id="C1"/></pets></person>
                """));

        var result = Extract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))));

        Assert.Empty(result.Errors);
        Assert.Collection(
            result.Records,
            person => Assert.Equal([("D1", "P1"), ("D2", "P1")], Pets(person)),
            person => Assert.Equal([("C1", "P2")], Pets(person)));
        Assert.All(result.Records.SelectMany(person => person.Children), pet =>
        {
            Assert.Equal("pet", pet.Table);
            Assert.Equal("a.xml", pet.DataFile);
            Assert.Empty(pet.Children);
        });
    }

    [Fact]
    public void ReadsTheChildrenTableByTableInTheOrderTheExtractionFileListsThem()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1"><visit id="V1"/><pets><pet id="D1"/></pets><visit id="V2"/></person>"""));

        var result = Extract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("visit", "p:visit", ("visit_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))));

        var person = Assert.Single(result.Records);
        Assert.Equal(["visit", "visit", "pet"], person.Children.Select(child => child.Table));
        Assert.Equal(["V1", "V2"], person.Children.Where(child => child.Table == "visit").Select(visit => visit.GetString("visit_id")));
        Assert.All(person.Children, child => Assert.Equal("P1", child.GetString("person_id")));
    }

    [Fact]
    public void ReadsARecordUnderAChildRecordWithItsKeyFilledFromThatChild()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""
                <person id="P1"><pets><pet id="D1"><toy id="T1"/><toy id="T2"/></pet><pet id="D2"><toy id="T3"/></pet></pets></person>
                """));

        var result = Extract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))),
            Child("toy", "p:toy", ("toy_id", Mapped("@id"))));

        var pets = Assert.Single(result.Records).Children;
        Assert.Equal(
            [("T1", "D1"), ("T2", "D1"), ("T3", "D2")],
            pets.SelectMany(pet => pet.Children).Select(toy => (toy.GetString("toy_id"), toy.GetString("pet_id"))));
        Assert.All(pets.SelectMany(pet => pet.Children), toy => Assert.Equal("toy", toy.Table));
    }

    [Fact]
    public void AParentKeyIsFilledFromTheParentRecord()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><pets><pet id="D1"/></pets></person>"""));

        // The file has no line for the pet's person_id - the load checks refuse one (ExtractionFileCheckTests).
        var result = Extract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))));

        Assert.Empty(result.Errors);
        Assert.Equal("P1", Assert.Single(Assert.Single(result.Records).Children).GetString("person_id"));
    }

    [Fact]
    public void AValueThatFailsInAChildRecordFailsItsWholeTopLevelRecordNamingTheChildsColumn()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""
                <person id="P1"><pets><pet id="D1" age="3"/><pet id="D2" age="old"/></pets></person>
                <person id="P2"><pets><pet id="C1" age="5"/></pets></person>
                """));

        var result = Extract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id")), ("age", Mapped("@age"))));

        Assert.Equal("P2", Assert.Single(result.Records).GetString("person_id"));
        Assert.Equal(new RecordError("a.xml", "pet.age", "'old' is not an integer"), Assert.Single(result.Errors));
    }

    [Fact]
    public void ValuesThatFailInARecordAndUnderItFailItOnceNamingEachColumn()
    {
        using var data = new DataDirectory()
            .With("a.xml", People("""<person id="P1" age="ten"><pets><pet age="old"/><pet age="1.5"/></pets></person>"""));

        var result = Extract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id")), ("age", Mapped("@age"))),
            Child("pet", "p:pets/p:pet", ("age", Mapped("@age"))));

        Assert.Empty(result.Records);
        Assert.Equal(
            new RecordError("a.xml", null, "age: 'ten' is not an integer; pet.age: 'old' is not an integer; pet.age: '1.5' is not an integer"),
            Assert.Single(result.Errors));
    }

    [Fact]
    public void AChildTableWhoseParentTheFileDoesNotMapStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><pets><pet id="D1"/></pets></person>"""));

        var result = TryExtract(data, Child("pet", "/p:people/p:person/p:pets/p:pet", ("pet_id", Mapped("@id"))));

        Assert.True(result.IsError);
        Assert.Equal("ExtractionFile.Invalid", result.FirstError.Code);
        Assert.Equal("tables.pet is read under its parent table 'person', which the extraction file does not map", result.FirstError.Description);
    }

    [Fact]
    public void AChildTableUnderAParentThatIsNotReadStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><pets><pet id="D1"><toy id="T1"/></pet></pets></person>"""));

        var result = TryExtract(
            data,
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))),
            Child("toy", "p:toy", ("toy_id", Mapped("@id"))));

        Assert.True(result.IsError);
        Assert.Equal(
            [
                "tables.pet is read under its parent table 'person', which the extraction file does not map",
                "tables.toy is read under its parent table 'pet', which is not read itself",
            ],
            result.Errors.Select(error => error.Description));
    }

    [Fact]
    public void ANestedChildsRecordThatNamesAFileStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><pets><pet id="D1"/></pets></person>"""));

        var result = TryExtract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Table("pet", """{ "join": "nested", "file": "people", "select": "p:pets/p:pet" }""", [("pet_id", Mapped("@id"))]));

        Assert.True(result.IsError);
        Assert.Equal("ExtractionFile.Invalid", result.FirstError.Code);
        Assert.Equal(
            "tables.pet.record names file 'people'; a nested child is read from its parent's records, so its record names none",
            result.FirstError.Description);
    }

    [Fact]
    public void ATableWithForeignKeysToTwoTablesStopsTheExtraction()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"><pets><pet id="D1"><bill id="B1"/></pet></pets></person>"""));

        var result = TryExtract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))),
            Child("vet_bill", "p:bill", ("bill_id", Mapped("@id"))));

        Assert.True(result.IsError);
        Assert.Equal("ExtractionFile.Unsupported", result.FirstError.Code);
        Assert.Equal(
            "tables.vet_bill has foreign keys to person and pet; the engine reads a child table under one parent table",
            result.FirstError.Description);
    }

    [Fact]
    public void AChildOfATableTheEngineRefusesIsNotReportedAsUnmapped()
    {
        using var data = new DataDirectory().With("a.xml", People("""<person id="P1"/>"""));

        var result = TryExtract(
            data,
            TopLevel("person", "/p:people/p:person", ("person_id", Mapped("@id"))),
            Child("pet", "p:pets/p:pet", ("pet_id", Mapped("@id"))),
            Child("vet_bill", "p:bill", ("bill_id", Mapped("@id"))),
            Child("bill_line", "p:line", ("amount", Mapped("@amount"))));

        Assert.True(result.IsError);
        Assert.Equal(
            [
                "tables.vet_bill has foreign keys to person and pet; the engine reads a child table under one parent table",
                "tables.bill_line is read under its parent table 'vet_bill', which is not read itself",
            ],
            result.Errors.Select(error => error.Description));
    }

    private static IEnumerable<(string?, string?)> Pets(ExtractedRecord person) =>
        person.Children.Select(pet => (pet.GetString("pet_id"), pet.GetString("person_id")));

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

    /// <summary>A top-level table: its records are read from the <c>people</c> files.</summary>
    private static string TopLevel(string table, string path, params (string Column, string Line)[] lines) =>
        Table(table, $$"""{ "file": "people", "select": "{{path}}" }""", lines);

    /// <summary>A child table: its records are read relative to each record of its parent.</summary>
    private static string Child(string table, string path, params (string Column, string Line)[] lines) =>
        Table(table, $$"""{ "join": "nested", "select": "{{path}}" }""", lines);

    private static string Table(string table, string record, (string Column, string Line)[] lines) =>
        $$"""
        "{{table}}": { "record": {{record}}, "columns": { {{string.Join(", ", lines.Select(line => $"\"{line.Column}\": {line.Line}"))}} } }
        """;

    private static string Mapped(string select) => $$"""{ "decision": "mapped", "select": "{{select}}" }""";

    private static string People(string people) =>
        $"""<?xml version="1.0" encoding="utf-8"?><people xmlns="{Namespace}">{people}</people>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
