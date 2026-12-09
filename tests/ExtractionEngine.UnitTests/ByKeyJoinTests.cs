using System.Text;
using ErrorOr;
using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// <c>join: by_key</c> at <see cref="Extractor.Extract"/>: a child table read on its own, from its own data
/// files, and attached under the parent record whose primary key its foreign key matches - the foreign key
/// the target schema declares.
/// </summary>
public sealed class ByKeyJoinTests
{
    private const string Namespace = "http://example.org/people";

    /// <summary>
    /// People, with the pets, visits, tags and friendships tied to them; each pet's toys; wards, which have
    /// no primary key, and their beds; and hospital stays, keyed on ward and day, with their meals.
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
            "tag": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "tag", "type": "string" },
                { "name": "nickname", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["nickname"], "reference": { "resource": "person", "fields": ["nickname"] } }
              ]
            },
            "friendship": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "person_id", "type": "string" },
                { "name": "friend_id", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["person_id"], "reference": { "resource": "person", "fields": ["person_id"] } },
                { "fields": ["friend_id"], "reference": { "resource": "person", "fields": ["person_id"] } }
              ]
            },
            "ward": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "ward_id", "type": "string" }
              ]
            },
            "bed": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "bed_id", "type": "string" },
                { "name": "ward_id", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["ward_id"], "reference": { "resource": "ward", "fields": ["ward_id"] } }
              ]
            },
            "stay": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "ward", "type": "string" },
                { "name": "day", "type": "date" }
              ],
              "primaryKey": ["ward", "day"]
            },
            "meal": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [
                { "name": "meal_id", "type": "string" },
                { "name": "day", "type": "date" },
                { "name": "ward", "type": "string" }
              ],
              "foreignKeys": [
                { "fields": ["day", "ward"], "reference": { "resource": "stay", "fields": ["day", "ward"] } }
              ]
            }
          }
        }
        """).Value;

    /// <summary>A pet's lines: its id, and the person it belongs to - the key it is joined on.</summary>
    private static readonly (string, string)[] PetLines = [("pet_id", Mapped("@id")), ("person_id", Mapped("@owner"))];

    [Fact]
    public void AttachesAByKeyChildUnderTheParentWhosePrimaryKeyItsForeignKeyMatchesInFileOrder()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/><person id="P2"/>"""))
            .With("people/b.xml", PeopleFile("""<person id="P3"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P2"/><pet id="D2" owner="P1"/>"""))
            .With("pets/2.xml", PetsFile("""<pet id="D3" owner="P2"/>"""));

        var result = Extract(data, Person(), Pet(PetLines));

        Assert.Empty(result.Errors);
        Assert.Equal(
            [
                ("P1", [("D2", "P1", "pets/1.xml")]),
                ("P2", [("D1", "P2", "pets/1.xml"), ("D3", "P2", "pets/2.xml")]),
                ("P3", []),
            ],
            result.Records.Select(person => (person.GetString("person_id"), PetsOf(person))));
    }

    [Fact]
    public void ByKeyAndNestedChildrenComeTableByTableInTheOrderTheExtractionFileListsThem()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"><visit id="V1"/><visit id="V2"/></person>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1"/><pet id="D2" owner="P1"/>"""));

        var result = Extract(
            data,
            Person(),
            Pet(PetLines),
            Table("visit", """{ "join": "nested", "select": "p:visit" }""", [("visit_id", Mapped("@id"))]));

        var person = Assert.Single(result.Records);
        Assert.Equal(
            [("pet", "pets/1.xml"), ("pet", "pets/1.xml"), ("visit", "people/a.xml"), ("visit", "people/a.xml")],
            person.Children.Select(child => (child.Table, child.DataFile)));
        Assert.All(person.Children, child => Assert.Equal("P1", child.GetString("person_id")));
    }

    [Fact]
    public void ReadsANestedChildUnderAByKeyChildFromTheByKeyChildsDataFiles()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1"><toy id="T1"/><toy id="T2"/></pet>"""));

        var result = Extract(
            data,
            Person(),
            Pet(PetLines),
            Table("toy", """{ "join": "nested", "select": "p:toy" }""", [("toy_id", Mapped("@id"))]));

        var pet = Assert.Single(Assert.Single(result.Records).Children);
        Assert.Equal(
            [("T1", "D1", "pets/1.xml"), ("T2", "D1", "pets/1.xml")],
            pet.Children.Select(toy => (toy.GetString("toy_id"), toy.GetString("pet_id"), toy.DataFile)));
    }

    [Fact]
    public void JoinsOnAKeyOfSeveralColumnsThroughTheForeignKeysPairs()
    {
        // The foreign key lists day before ward, the primary key ward before day: the pairs say which is which.
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<stay ward="A" day="2024-05-01"/><stay ward="B" day="2024-05-01"/>"""))
            .With("pets/1.xml", PetsFile("""<meal id="M1" ward="B" day="2024-05-01"/><meal id="M2" ward="A" day="2024-05-01"/>"""));

        var result = Extract(
            data,
            Table("stay", """{ "file": "people", "select": "/p:people/p:stay" }""", [("ward", Mapped("@ward")), ("day", Mapped("@day"))]),
            Table(
                "meal",
                """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:meal" }""",
                [("meal_id", Mapped("@id")), ("ward", Mapped("@ward")), ("day", Mapped("@day"))]));

        Assert.Equal(
            [("A", ["M2"]), ("B", ["M1"])],
            result.Records.Select(stay => (stay.GetString("ward"), stay.Children.Select(meal => meal.GetString("meal_id")).ToArray())));
    }

    [Fact]
    public void AByKeyChildWhoseKeyMatchesNoParentIsOneErrorNamingItsDataFileAndKey()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1"/><pet id="D2" owner="P9"/><pet id="D3" owner="P1"/>"""));

        var result = Extract(data, Person(), Pet(PetLines));

        Assert.Equal([("P1", [("D1", "P1", "pets/1.xml"), ("D3", "P1", "pets/1.xml")])], result.Records.Select(person => (person.GetString("person_id"), PetsOf(person))));
        Assert.Equal(new RecordError("pets/1.xml", "pet.person_id", "'P9' matches no person record"), Assert.Single(result.Errors));
    }

    [Fact]
    public void AByKeyChildWithoutAKeyMatchesNoParent()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1"/><pet id="D2" owner=" "/>"""));

        var result = Extract(data, Person(), Pet(PetLines));

        Assert.Empty(Assert.Single(result.Records).Children);
        Assert.Equal(
            [
                new RecordError("pets/1.xml", "pet.person_id", "is empty, so it matches no person record"),
                new RecordError("pets/1.xml", "pet.person_id", "is empty, so it matches no person record"),
            ],
            result.Errors);
    }

    [Fact]
    public void AByKeyChildWithAKeyOfSeveralColumnsThatMatchesNoParentNamesEachColumn()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<stay ward="A" day="2024-05-01"/>"""))
            .With("pets/1.xml", PetsFile("""<meal id="M1" ward="A" day="2024-05-02"/><meal id="M2" day="2024-05-01"/>"""));

        var result = Extract(
            data,
            Table("stay", """{ "file": "people", "select": "/p:people/p:stay" }""", [("ward", Mapped("@ward")), ("day", Mapped("@day"))]),
            Table(
                "meal",
                """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:meal" }""",
                [("meal_id", Mapped("@id")), ("ward", Mapped("@ward")), ("day", Mapped("@day"))]));

        Assert.Equal(
            [
                new RecordError("pets/1.xml", null, "key day '2024-05-02', ward 'A' matches no stay record"),
                new RecordError("pets/1.xml", null, "key day '2024-05-01', ward (empty) matches no stay record"),
            ],
            result.Errors);
    }

    [Fact]
    public void AByKeyChildThatMatchesNoParentIsReportedWithWhatFailedInIt()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P9" age="old"/>"""));

        var result = Extract(data, Person(), Pet([.. PetLines, ("age", Mapped("@age"))]));

        Assert.Equal(
            new RecordError("pets/1.xml", null, "pet.age: 'old' is not an integer; pet.person_id: 'P9' matches no person record"),
            Assert.Single(result.Errors));
    }

    [Fact]
    public void AValueThatFailsInAByKeyChildFailsItsParentsTopLevelRecordNamingWhereItIs()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/><person id="P2"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1" age="old"/><pet id="D2" owner="P2" age="3"/>"""));

        var result = Extract(data, Person(), Pet([.. PetLines, ("age", Mapped("@age"))]));

        Assert.Equal(["P2"], result.Records.Select(person => person.GetString("person_id")));
        Assert.Equal(new RecordError("people/a.xml", "pet.age", "'old' is not an integer (in pets/1.xml)"), Assert.Single(result.Errors));
    }

    [Fact]
    public void AByKeyChildGoesWithAParentThatFailsWithoutAnErrorOfItsOwn()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1" age="ten"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1"/>"""));

        var result = Extract(data, Person(), Pet(PetLines));

        Assert.Empty(result.Records);
        Assert.Equal(new RecordError("people/a.xml", "age", "'ten' is not an integer"), Assert.Single(result.Errors));
    }

    [Fact]
    public void AByKeyChildOfAKeyReadTwiceGoesWithItsCopies()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("people/b.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1"/>"""));

        var result = Extract(data, Person(), Pet(PetLines));

        Assert.Empty(result.Records);
        Assert.Equal(
            new RecordError("people/a.xml", "person_id", "'P1' appears in 2 records (people/a.xml, people/b.xml), and person repeats once, so none of them is read"),
            Assert.Single(result.Errors));
    }

    [Fact]
    public void AByKeyChildsDataFileThatIsNotXmlIsOneErrorAndTheOtherFilesAreRead()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", "<pets")
            .With("pets/2.xml", PetsFile("""<pet id="D2" owner="P1"/>"""));

        var result = Extract(data, Person(), Pet(PetLines));

        Assert.Equal([("P1", [("D2", "P1", "pets/2.xml")])], result.Records.Select(person => (person.GetString("person_id"), PetsOf(person))));
        var error = Assert.Single(result.Errors);
        Assert.Equal(("pets/1.xml", null), (error.DataFile, error.Column));
    }

    [Fact]
    public void AByKeyChildsLinesCountInTheGapListWhetherOrNotItsRecordsWereAttached()
    {
        using var data = new DataDirectory()
            .With("people/a.xml", PeopleFile("""<person id="P1"/>"""))
            .With("pets/1.xml", PetsFile("""<pet id="D1" owner="P1"/><pet id="D2" owner="P9"/>"""));

        var result = Extract(data, Person(), Pet([.. PetLines, ("age", Mapped("@age"))]));

        Assert.Contains(new EmptyColumn("pet.age", Records: 2, Empty: 2), result.Gaps.FoundNothing);
        Assert.DoesNotContain("pet.person_id", result.Gaps.Undecided);
    }

    [Fact]
    public void AByKeyChildJoiningAParentThatAccumulatesStopsTheExtraction()
    {
        var result = TryLoad(Person("accumulate"), Pet(PetLines));

        AssertStopped(
            result,
            "ExtractionFile.Invalid",
            "tables.pet.record.join is 'by_key', but person repeats accumulate, so a key may name several of its records; a by_key child joins a table that repeats once");
    }

    [Fact]
    public void AByKeyChildJoiningAParentWithoutAPrimaryKeyStopsTheExtraction()
    {
        var result = TryLoad(
            Table("ward", """{ "file": "people", "select": "/p:people/p:ward" }""", [("ward_id", Mapped("@id"))]),
            Table("bed", """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:bed" }""", [("bed_id", Mapped("@id")), ("ward_id", Mapped("@ward"))]));

        AssertStopped(result, "ExtractionFile.Invalid", "tables.bed.record.join is 'by_key', but ward has no primary key for it to join on");
    }

    [Fact]
    public void EveryReasonAByKeyJoinIsRefusedIsReported()
    {
        var result = TryLoad(
            Table("ward", """{ "file": "people", "select": "/p:people/p:ward" }""", [("ward_id", Mapped("@id"))]).Replace(
                "\"columns\"",
                "\"repeats\": \"accumulate\", \"columns\"",
                StringComparison.Ordinal),
            Table("bed", """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:bed" }""", [("bed_id", Mapped("@id")), ("ward_id", Mapped("@ward"))]));

        Assert.True(result.IsError, "the extraction ran");
        Assert.Equal(
            [
                "tables.bed.record.join is 'by_key', but ward repeats accumulate, so a key may name several of its records; a by_key child joins a table that repeats once",
                "tables.bed.record.join is 'by_key', but ward has no primary key for it to join on",
            ],
            result.Errors.Select(error => error.Description));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AByKeyChildJoiningAChildTableStopsTheExtraction(bool petByKey)
    {
        var result = TryLoad(
            Person(),
            petByKey ? Pet(PetLines) : Table("pet", """{ "join": "nested", "select": "p:pet" }""", [("pet_id", Mapped("@id"))]),
            Table("toy", """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:toy" }""", [("toy_id", Mapped("@id")), ("pet_id", Mapped("@pet"))]));

        AssertStopped(result, "ExtractionFile.Unsupported", "tables.toy.record.join is 'by_key', but pet is a child table itself; a by_key child joins a top-level table");
    }

    [Fact]
    public void AByKeyChildWhoseForeignKeyIsNotItsParentsPrimaryKeyStopsTheExtraction()
    {
        var result = TryLoad(
            Person(),
            Table("tag", """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:tag" }""", [("tag", Mapped("@id")), ("nickname", Mapped("@nickname"))]));

        AssertStopped(
            result,
            "ExtractionFile.Unsupported",
            "tables.tag.record.join is 'by_key', but tag's foreign key references nickname of person, not its primary key (person_id)");
    }

    [Fact]
    public void AByKeyChildWithTwoForeignKeysToItsParentStopsTheExtraction()
    {
        var result = TryLoad(
            Person(),
            Table(
                "friendship",
                """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:friendship" }""",
                [("person_id", Mapped("@a")), ("friend_id", Mapped("@b"))]));

        AssertStopped(
            result,
            "ExtractionFile.Unsupported",
            "tables.friendship.record.join is 'by_key', but friendship has 2 foreign keys to person; a by_key child is joined on one");
    }

    [Fact]
    public void AByKeyChildWithoutAFileStopsTheExtraction()
    {
        var result = TryLoad(Person(), Table("pet", """{ "join": "by_key", "select": "/p:pets/p:pet" }""", PetLines));

        AssertStopped(
            result,
            "ExtractionFile.Invalid",
            "tables.pet.record needs a 'file': a by_key child is read on its own, from one of the extraction file's file kinds");
    }

    [Theory]
    [InlineData("pet", "person_id", "is required by the target schema, so it needs a mapped line; it has none")]
    [InlineData("visit", "person_id", "is the key visit is joined to its parent on, so it needs a mapped line; it has none")]
    public void AByKeyChildWithoutALineForItsKeyStopsTheExtraction(string table, string column, string reason)
    {
        var idColumn = $"{table}_id";
        var result = TryLoad(
            Person(),
            Table(table, $$"""{ "join": "by_key", "file": "pets", "select": "/p:pets/p:{{table}}" }""", [(idColumn, Mapped("@id"))]));

        AssertStopped(result, "ExtractionFile.RequiredColumnNotMapped", $"tables.{table}.columns.{column} {reason}");
    }

    [Fact]
    public void AByKeyChildsKeyWithANoSourceLineStopsTheExtraction()
    {
        var result = TryLoad(
            Person(),
            Table(
                "visit",
                """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:visit" }""",
                [("visit_id", Mapped("@id")), ("person_id", """{ "decision": "no_source" }""")]));

        AssertStopped(
            result,
            "ExtractionFile.RequiredColumnNotMapped",
            "tables.visit.columns.person_id is the key visit is joined to its parent on, so it needs a mapped line; it has decision 'no_source'");
    }

    private static List<(string?, string?, string)> PetsOf(ExtractedRecord person) =>
    [
        .. person.Children.Select(pet =>
        {
            Assert.Equal("pet", pet.Table);
            return (pet.GetString("pet_id"), pet.GetString("person_id"), pet.DataFile);
        }),
    ];

    /// <summary>Asserts the extraction stopped with exactly one error, of <paramref name="code"/>, saying <paramref name="description"/>.</summary>
    private static void AssertStopped(ErrorOr<ExtractionResult> result, string code, string description)
    {
        Assert.True(result.IsError, "the extraction ran");
        var error = Assert.Single(result.Errors);
        Assert.Equal((code, description), (error.Code, error.Description));
    }

    private static ExtractionResult Extract(DataDirectory data, params string[] tables)
    {
        var result = TryExtract(data, tables);
        Assert.False(result.IsError, Describe(result));
        return result.Value;
    }

    private static ErrorOr<ExtractionResult> TryExtract(DataDirectory data, params string[] tables) =>
        Extractor.Extract(ExtractionFile.FromBytes(Encoding.UTF8.GetBytes(ExtractionFileText(tables))), Schema, data.Path, default);

    /// <summary>Runs an extraction file mapping <paramref name="tables"/> over no data: what its load checks say.</summary>
    private static ErrorOr<ExtractionResult> TryLoad(params string[] tables)
    {
        using var data = new DataDirectory();
        return TryExtract(data, tables);
    }

    /// <summary>
    /// An extraction file with two file kinds - <c>people</c>, every file in <c>people/</c>, and <c>pets</c>,
    /// every file in <c>pets/</c> - mapping <paramref name="tables"/>.
    /// </summary>
    private static string ExtractionFileText(string[] tables) => $$"""
        {
          "format_version": 1,
          "source": "test-source",
          "schema": "test-api@1",
          "files": {
            "people": { "reader": "xml", "name": "people/*.xml", "namespaces": { "p": "{{Namespace}}" } },
            "pets": { "reader": "xml", "name": "pets/*.xml", "namespaces": { "p": "{{Namespace}}" } }
          },
          "tables": { {{string.Join(", ", tables)}} }
        }
        """;

    /// <summary>The <c>person</c> table, its id and age mapped, read from the <c>people</c> files.</summary>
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

    /// <summary>The <c>pet</c> table, joined to its person by key, read from the <c>pets</c> files.</summary>
    private static string Pet(params (string Column, string Line)[] lines) =>
        Table("pet", """{ "join": "by_key", "file": "pets", "select": "/p:pets/p:pet" }""", lines);

    private static string Table(string table, string record, (string Column, string Line)[] lines) =>
        $$"""
        "{{table}}": { "record": {{record}}, "columns": { {{string.Join(", ", lines.Select(line => $"\"{line.Column}\": {line.Line}"))}} } }
        """;

    private static string Mapped(string select) => $$"""{ "decision": "mapped", "select": "{{select}}" }""";

    /// <summary>A data file of the <c>people</c> kind: <paramref name="elements"/> under a <c>&lt;people&gt;</c> root.</summary>
    private static string PeopleFile(string elements) =>
        $"""<?xml version="1.0" encoding="utf-8"?><people xmlns="{Namespace}">{elements}</people>""";

    /// <summary>A data file of the <c>pets</c> kind: <paramref name="elements"/> under a <c>&lt;pets&gt;</c> root.</summary>
    private static string PetsFile(string elements) =>
        $"""<?xml version="1.0" encoding="utf-8"?><pets xmlns="{Namespace}">{elements}</pets>""";

    private static string Describe<T>(ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => $"{error.Code}: {error.Description}")) : "no errors";
}
