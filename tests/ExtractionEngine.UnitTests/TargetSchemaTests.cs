using ExtractionEngine.Schema;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// <see cref="TargetSchema.Parse"/>: a target schema - our wrapper around standard Frictionless Table
/// Schema v2 tables - read into the model the engine checks extraction files against, and every reason
/// such a file does not load.
/// </summary>
public sealed class TargetSchemaTests
{
    [Fact]
    public void ReadsTheWrapperAndEachFieldOfATable()
    {
        var result = TargetSchema.Parse("""
            {
              "name": "test-api",
              "version": 2,
              "tables": {
                "person": {
                  "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
                  "fields": [
                    {
                      "name": "person_id",
                      "type": "string",
                      "description": "The person's id.",
                      "constraints": { "required": true }
                    },
                    { "name": "age", "type": "integer" }
                  ]
                }
              }
            }
            """);

        Assert.False(result.IsError, Describe(result));
        Assert.Equal("test-api", result.Value.Name);
        Assert.Equal(2, result.Value.Version);
        var table = Assert.Single(result.Value.Tables);
        Assert.Equal("person", table.Name);
        Assert.Collection(
            table.Fields,
            id =>
            {
                Assert.Equal("person_id", id.Name);
                Assert.Equal(FieldType.String, id.Type);
                Assert.Equal("The person's id.", id.Description);
                Assert.True(id.Required);
            },
            age =>
            {
                Assert.Equal("age", age.Name);
                Assert.Equal(FieldType.Integer, age.Type);
                Assert.Null(age.Description);
                Assert.False(age.Required);
            });
    }

    [Theory]
    [InlineData("""{ "name": "c", "type": "string" }""", FieldType.String)]
    [InlineData("""{ "name": "c", "type": "integer" }""", FieldType.Integer)]
    [InlineData("""{ "name": "c", "type": "number" }""", FieldType.Number)]
    [InlineData("""{ "name": "c", "type": "boolean" }""", FieldType.Boolean)]
    [InlineData("""{ "name": "c", "type": "date" }""", FieldType.Date)]
    [InlineData("""{ "name": "c", "type": "datetime" }""", FieldType.DateTime)]
    public void ReadsEachSupportedScalarType(string field, FieldType expected)
    {
        var result = TargetSchema.Parse(OneTable(field));

        Assert.False(result.IsError, Describe(result));
        var read = Assert.Single(Assert.Single(result.Value.Tables).Fields);
        Assert.Equal(expected, read.Type);
        Assert.Null(read.ItemType);
    }

    [Fact]
    public void ReadsAListOfStrings()
    {
        var result = TargetSchema.Parse(OneTable("""{ "name": "aliases", "type": "list", "itemType": "string" }"""));

        Assert.False(result.IsError, Describe(result));
        var read = Assert.Single(Assert.Single(result.Value.Tables).Fields);
        Assert.Equal(FieldType.List, read.Type);
        Assert.Equal(FieldType.String, read.ItemType);
    }

    [Fact]
    public void ReadsAListWithoutAnItemTypeAsAListOfStringsAsTheStandardDoes()
    {
        var result = TargetSchema.Parse(OneTable("""{ "name": "aliases", "type": "list" }"""));

        Assert.False(result.IsError, Describe(result));
        Assert.Equal(FieldType.String, Assert.Single(Assert.Single(result.Value.Tables).Fields).ItemType);
    }

    [Fact]
    public void ReadsAStringsCategories()
    {
        var result = TargetSchema.Parse(OneTable("""{ "name": "sex", "type": "string", "categories": ["male", "female"] }"""));

        Assert.False(result.IsError, Describe(result));
        Assert.Equal(["male", "female"], Assert.Single(Assert.Single(result.Value.Tables).Fields).Categories);
    }

    [Fact]
    public void AFieldWithoutCategoriesAcceptsAnyValue()
    {
        var result = TargetSchema.Parse(OneTable("""{ "name": "sex", "type": "string" }"""));

        Assert.False(result.IsError, Describe(result));
        Assert.Empty(Assert.Single(Assert.Single(result.Value.Tables).Fields).Categories);
    }

    [Theory]
    [InlineData("\"person_id\"")]
    [InlineData("[\"person_id\"]")]
    public void ReadsThePrimaryKeyAsOneNameOrAList(string primaryKey)
    {
        var result = TargetSchema.Parse(Tables($$"""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ],
              "primaryKey": {{primaryKey}}
            }
            """));

        Assert.False(result.IsError, Describe(result));
        Assert.Equal(["person_id"], Assert.Single(result.Value.Tables).PrimaryKey);
    }

    [Fact]
    public void ReadsForeignKeysToAnotherTable()
    {
        var result = TargetSchema.Parse(Tables("""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ],
              "primaryKey": "person_id"
            },
            "visit": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" }, { "name": "visited_on", "type": "date" } ],
              "foreignKeys": [
                { "fields": "person_id", "reference": { "resource": "person", "fields": "person_id" } }
              ]
            }
            """));

        Assert.False(result.IsError, Describe(result));
        var person = result.Value.Tables[0];
        var visit = result.Value.Tables[1];
        Assert.Empty(person.ForeignKeys);
        Assert.Empty(visit.PrimaryKey);
        var key = Assert.Single(visit.ForeignKeys);
        Assert.Equal(["person_id"], key.Fields);
        Assert.Equal("person", key.ReferencedTable);
        Assert.Equal(["person_id"], key.ReferencedFields);
    }

    [Theory]
    [InlineData("""{ "name": "c", "type": "year" }""", "year")]
    [InlineData("""{ "name": "c", "type": "any" }""", "any")]
    [InlineData("""{ "name": "c", "type": "time" }""", "time")]
    [InlineData("""{ "name": "c", "type": "object" }""", "object")]
    [InlineData("""{ "name": "c", "type": "String" }""", "String")]
    [InlineData("""{ "name": "c", "type": "list", "itemType": "integer" }""", "integer")]
    [InlineData("""{ "name": "c" }""", "any")]
    public void AnUnsupportedTypeIsALoadError(string field, string mention)
    {
        AssertLoadError(OneTable(field), "Schema.UnsupportedType", mention);
    }

    [Theory]
    [InlineData("""{ "name": "c", "type": "string", "format": "email" }""", "fields[0]", "format")]
    [InlineData("""{ "name": "c", "type": "string", "title": "C" }""", "fields[0]", "title")]
    [InlineData("""{ "name": "c", "type": "list", "delimiter": ";" }""", "fields[0]", "delimiter")]
    [InlineData("""{ "name": "c", "type": "string", "constraints": { "enum": ["a"] } }""", "fields[0].constraints", "enum")]
    [InlineData("""{ "name": "c", "type": "integer", "constraints": { "minimum": 0 } }""", "fields[0].constraints", "minimum")]
    [InlineData("""{ "name": "c", "type": "string", "categories": ["a"], "categoriesOrdered": true }""", "fields[0]", "categoriesOrdered")]
    [InlineData("""{ "name": "c", "type": "string", "itemType": "string" }""", "fields[0]", "itemType")]
    [InlineData("""{ "name": "c", "type": "integer", "categories": ["1", "2"] }""", "fields[0]", "categories")]
    [InlineData("""{ "name": "c", "type": "list", "categories": ["a"] }""", "fields[0]", "categories")]
    [InlineData("""{ "name": "c", "type": "string", "categories": [{ "value": "a", "label": "A" }] }""", "fields[0]", "categories")]
    public void AnUnsupportedFieldPropertyIsALoadError(string field, string path, string property)
    {
        AssertLoadError(OneTable(field), "Schema.UnsupportedProperty", $"tables.person.{path}");
        AssertLoadError(OneTable(field), "Schema.UnsupportedProperty", property);
    }

    [Theory]
    [InlineData("\"missingValues\": [\"-\"]", "missingValues")]
    [InlineData("\"uniqueKeys\": [[\"person_id\"]]", "uniqueKeys")]
    [InlineData("\"fieldsMatch\": \"exact\"", "fieldsMatch")]
    [InlineData("\"name\": \"person\"", "name")]
    public void AnUnsupportedTablePropertyIsALoadError(string property, string mention)
    {
        var json = Tables($$"""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ],
              {{property}}
            }
            """);

        AssertLoadError(json, "Schema.UnsupportedProperty", $"tables.person has property '{mention}'");
    }

    [Fact]
    public void AnUnsupportedWrapperPropertyIsALoadError()
    {
        var json = """
            {
              "name": "test-api",
              "version": 1,
              "description": "Not read.",
              "tables": {
                "person": {
                  "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
                  "fields": [ { "name": "person_id", "type": "string" } ]
                }
              }
            }
            """;

        AssertLoadError(json, "Schema.UnsupportedProperty", "description");
    }

    [Fact]
    public void AnUnsupportedForeignKeyPropertyIsALoadError()
    {
        var json = Tables("""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ]
            },
            "visit": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ],
              "foreignKeys": [
                {
                  "fields": "person_id",
                  "reference": { "resource": "person", "fields": "person_id", "schema": "x" },
                  "on_delete": "cascade"
                }
              ]
            }
            """);

        AssertLoadError(json, "Schema.UnsupportedProperty", "tables.visit.foreignKeys[0] has property 'on_delete'");
        AssertLoadError(json, "Schema.UnsupportedProperty", "tables.visit.foreignKeys[0].reference has property 'schema'");
    }

    [Fact]
    public void ATableWithoutSchemaIsALoadErrorBecauseTheStandardReadsItAsVersionOne()
    {
        var json = Tables("""
            "person": { "fields": [ { "name": "person_id", "type": "string" } ] }
            """);

        AssertLoadError(json, "Schema.TableSchemaVersion", "tables.person");
    }

    [Theory]
    [InlineData("\"https://specs.frictionlessdata.io/schemas/table-schema.json\"")]
    [InlineData("\"https://datapackage.org/profiles/1.0/tableschema.json\"")]
    [InlineData("\"https://datapackage.org/profiles/2.0/tableschema.json/\"")]
    [InlineData("\"https://datapackage.org/profiles/2.1/tableschema.json\"")]
    [InlineData("2")]
    public void ATableWhoseSchemaIsNotVersionTwoIsALoadError(string profile)
    {
        var json = Tables($$"""
            "person": {
              "$schema": {{profile}},
              "fields": [ { "name": "person_id", "type": "string" } ]
            }
            """);

        AssertLoadError(json, "Schema.TableSchemaVersion", "tables.person");
    }

    [Theory]
    [InlineData("")]
    [InlineData("{ \"name\": ")]
    [InlineData("{ \"name\": \"a\" } trailing")]
    public void TextThatIsNotJsonIsALoadError(string json)
    {
        AssertLoadError(json, "Schema.InvalidJson", "not valid JSON");
    }

    [Theory]
    [InlineData("[]", "the schema")]
    [InlineData("""{ "version": 1, "tables": {} }""", "name")]
    [InlineData("""{ "name": "", "version": 1, "tables": {} }""", "name")]
    [InlineData("""{ "name": 3, "version": 1, "tables": {} }""", "name")]
    [InlineData("""{ "name": "a", "tables": {} }""", "version")]
    [InlineData("""{ "name": "a", "version": "1", "tables": {} }""", "version")]
    [InlineData("""{ "name": "a", "version": 0, "tables": {} }""", "version")]
    [InlineData("""{ "name": "a", "version": 1.5, "tables": {} }""", "version")]
    [InlineData("""{ "name": "a", "version": 1 }""", "tables")]
    [InlineData("""{ "name": "a", "version": 1, "tables": [] }""", "tables")]
    [InlineData("""{ "name": "a", "version": 1, "tables": {} }""", "tables")]
    [InlineData("""{ "name": "a", "version": 1, "tables": { "person": [] } }""", "tables.person")]
    public void AMalformedWrapperIsALoadError(string json, string mention)
    {
        AssertLoadError(json, "Schema.Invalid", mention);
    }

    [Theory]
    [InlineData("""{ "$schema": "https://datapackage.org/profiles/2.0/tableschema.json" }""", "tables.person")]
    [InlineData("""{ "$schema": "https://datapackage.org/profiles/2.0/tableschema.json", "fields": [] }""", "tables.person")]
    [InlineData("""{ "$schema": "https://datapackage.org/profiles/2.0/tableschema.json", "fields": {} }""", "tables.person")]
    [InlineData("""{ "$schema": "https://datapackage.org/profiles/2.0/tableschema.json", "fields": [ "c" ] }""", "tables.person.fields[0]")]
    public void ATableWithoutFieldsIsALoadError(string table, string mention)
    {
        AssertLoadError(Tables($"\"person\": {table}"), "Schema.Invalid", mention);
    }

    [Theory]
    [InlineData("""{ "type": "string" }""", "name")]
    [InlineData("""{ "name": "", "type": "string" }""", "name")]
    [InlineData("""{ "name": 1, "type": "string" }""", "name")]
    [InlineData("""{ "name": "c", "type": "string", "description": 1 }""", "description")]
    [InlineData("""{ "name": "c", "type": "string", "constraints": [] }""", "constraints")]
    [InlineData("""{ "name": "c", "type": "string", "constraints": { "required": "yes" } }""", "required")]
    public void AMalformedFieldIsALoadError(string field, string mention)
    {
        AssertLoadError(OneTable(field), "Schema.Invalid", mention);
    }

    [Fact]
    public void TwoFieldsOfOneNameAreALoadError()
    {
        var json = OneTable("""{ "name": "c", "type": "string" }""", """{ "name": "c", "type": "integer" }""");

        AssertLoadError(json, "Schema.Invalid", "tables.person.fields[1] repeats the name 'c'");
    }

    [Fact]
    public void TwoTablesOfOneNameAreALoadError()
    {
        var table = """
            { "$schema": "https://datapackage.org/profiles/2.0/tableschema.json", "fields": [ { "name": "c", "type": "string" } ] }
            """;

        AssertLoadError(Tables($"\"person\": {table}, \"person\": {table}"), "Schema.InvalidJson", "person");
    }

    [Theory]
    [InlineData("\"primaryKey\": \"nobody\"", "tables.person.primaryKey names 'nobody'")]
    [InlineData("\"primaryKey\": []", "tables.person.primaryKey")]
    [InlineData("\"primaryKey\": [1]", "tables.person.primaryKey")]
    public void APrimaryKeyNamingNoFieldIsALoadError(string primaryKey, string mention)
    {
        var json = Tables($$"""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ],
              {{primaryKey}}
            }
            """);

        AssertLoadError(json, "Schema.InvalidKey", mention);
    }

    [Theory]
    [InlineData(
        """{ "fields": "nobody", "reference": { "resource": "person", "fields": "person_id" } }""",
        "tables.visit.foreignKeys[0].fields names 'nobody'")]
    [InlineData(
        """{ "fields": "person_id", "reference": { "resource": "people", "fields": "person_id" } }""",
        "names table 'people'")]
    [InlineData(
        """{ "fields": "person_id", "reference": { "resource": "person", "fields": "id" } }""",
        "tables.visit.foreignKeys[0].reference.fields names 'id', which is not a field of table 'person'")]
    [InlineData(
        """{ "fields": ["person_id", "visited_on"], "reference": { "resource": "person", "fields": "person_id" } }""",
        "pairs 2 field(s) with 1")]
    [InlineData("""{ "fields": "person_id" }""", "tables.visit.foreignKeys[0]")]
    public void AForeignKeyThatDoesNotResolveIsALoadError(string foreignKey, string mention)
    {
        var json = Tables($$"""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" } ]
            },
            "visit": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" }, { "name": "visited_on", "type": "date" } ],
              "foreignKeys": [ {{foreignKey}} ]
            }
            """);

        AssertLoadError(json, "Schema.InvalidKey", mention);
    }

    [Fact]
    public void AKeyNamingAFieldThatFailedToLoadIsNotReportedAgain()
    {
        var json = Tables("""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "time" } ],
              "primaryKey": "person_id"
            }
            """);

        var result = TargetSchema.Parse(json);

        Assert.True(result.IsError, "the schema loaded");
        Assert.Equal("Schema.UnsupportedType", Assert.Single(result.Errors).Code);
    }

    [Fact]
    public void ReportsEveryLoadErrorNotOnlyTheFirst()
    {
        var result = TargetSchema.Parse(OneTable(
            """{ "name": "a", "type": "time" }""",
            """{ "name": "b", "type": "string" }""",
            """{ "name": "c", "type": "object" }"""));

        Assert.True(result.IsError, "the schema loaded");
        Assert.Equal(2, result.Errors.Count);
        Assert.Contains("tables.person.fields[0]", result.Errors[0].Description, StringComparison.Ordinal);
        Assert.Contains("tables.person.fields[2]", result.Errors[1].Description, StringComparison.Ordinal);
    }

    /// <summary>Asserts the schema does not load, with an error of this code whose reason mentions this text.</summary>
    private static void AssertLoadError(string json, string code, string mention)
    {
        var result = TargetSchema.Parse(json);

        Assert.True(result.IsError, "the schema loaded");
        Assert.True(
            result.Errors.Any(error => error.Code == code && error.Description.Contains(mention, StringComparison.Ordinal)),
            $"no {code} mentioning '{mention}' among:{Environment.NewLine}{Describe(result)}");
    }

    [Fact]
    public void ReadsAReferenceWithoutAResourceAsOneToItsOwnTableAsTheStandardDoes()
    {
        var json = Tables("""
            "person": {
              "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
              "fields": [ { "name": "person_id", "type": "string" }, { "name": "mother_id", "type": "string" } ],
              "foreignKeys": [ { "fields": "mother_id", "reference": { "fields": "person_id" } } ]
            }
            """);

        var result = TargetSchema.Parse(json);

        Assert.False(result.IsError, Describe(result));
        Assert.Equal("person", Assert.Single(Assert.Single(result.Value.Tables).ForeignKeys).ReferencedTable);
    }

    /// <summary>A valid schema holding one table, <c>person</c>, with the given fields.</summary>
    private static string OneTable(params string[] fields) => Tables($$"""
        "person": {
          "$schema": "https://datapackage.org/profiles/2.0/tableschema.json",
          "fields": [ {{string.Join(", ", fields)}} ]
        }
        """);

    /// <summary>A schema named <c>test-api</c>, version 1, whose <c>tables</c> object holds the given members.</summary>
    private static string Tables(string members) => $$"""
        {
          "name": "test-api",
          "version": 1,
          "tables": { {{members}} }
        }
        """;

    private static string Describe<T>(ErrorOr.ErrorOr<T> result) =>
        result.IsError ? string.Join(Environment.NewLine, result.Errors.Select(error => error.Description)) : "loaded";
}
