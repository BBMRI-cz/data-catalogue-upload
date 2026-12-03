using System.Text.Json;
using BiobankApi.Domain;
using BiobankApi.Infrastructure.Extraction;
using BiobankApi.Infrastructure.Persistence;
using ExtractionEngine.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// Pins the target schema biobank_api publishes for extraction files (<c>biobank-api</c>, embedded in
/// Infrastructure) to the EF Core model and the domain enums, so the schema and the tables cannot drift
/// apart: a column added, renamed, retyped or made optional fails here until the schema says so too.
/// </summary>
public sealed class ExtractionSchemaPinTests
{
    // The run log - an ingest, and what its extraction file ran and left undone - records what an ingest
    // did; it is not data an extraction file fills.
    private static readonly string[] NotExtracted =
        ["ingest_run", "ingest_run_extraction", "extraction_undecided_column", "extraction_empty_column"];

    private static readonly string[] ChildTables = ["tissue_sample", "serum_sample", "genome_sample", "diagnostic_specimen"];

    private static readonly TargetSchema Schema = BiobankExtractionSchema.LoadEmbedded().Schema;

    [Fact]
    public void IsBiobankApiVersionOne()
    {
        Assert.Equal("biobank-api", Schema.Name);
        Assert.Equal(1, Schema.Version);
    }

    [Fact]
    public void HasATableForEveryTableTheDatabaseStoresButTheRunLog()
    {
        var stored = ModelTables().Select(entity => entity.GetTableName()!).Order(StringComparer.Ordinal);

        Assert.Equal(stored, Schema.Tables.Select(table => table.Name).Order(StringComparer.Ordinal));
        Assert.Equal(["patient", "tissue_sample", "serum_sample", "genome_sample", "diagnostic_specimen"], Schema.Tables.Select(table => table.Name));
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void HasEveryStoredColumnInSnakeCaseWithItsTypeButNoSurrogateId(string table)
    {
        var expected = StoredColumns(table)
            .Select(column => $"{column.Name}: {TypeOf(column.Property)}")
            .Order(StringComparer.Ordinal);

        var actual = Fields(table)
            .Select(field => $"{field.Name}: {Describe(field)}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void RequiresExactlyTheColumnsTheDatabaseCannotLeaveEmpty(string table)
    {
        // A list is stored as JSON text that is never null, but an empty list is a list with no values,
        // so a list column is never required.
        var expected = StoredColumns(table)
            .Where(column => !column.Property.IsNullable && TypeOf(column.Property) != "list of string")
            .Select(column => column.Name)
            .Order(StringComparer.Ordinal);

        var actual = Fields(table).Where(field => field.Required).Select(field => field.Name).Order(StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void ListsAsCategoriesExactlyTheValuesOfTheDomainEnums(string table)
    {
        foreach (var column in StoredColumns(table))
        {
            var field = Fields(table).Single(candidate => candidate.Name == column.Name);
            var enumType = Nullable.GetUnderlyingType(column.Property.ClrType) ?? column.Property.ClrType;

            IEnumerable<string> expected = enumType.IsEnum
                ? Enum.GetNames(enumType).Select(name => name.ToLowerInvariant())
                : [];

            Assert.Equal(expected, field.Categories);
        }
    }

    [Fact]
    public void ListsSexAndRetrievedAsTheDomainSpellsThem()
    {
        Assert.Equal(["male", "female"], Fields("patient").Single(field => field.Name == "sex").Categories);
        Assert.Equal(
            Enum.GetNames<Sex>().Select(name => name.ToLowerInvariant()),
            Fields("patient").Single(field => field.Name == "sex").Categories);

        foreach (var table in ChildTables)
        {
            Assert.Equal(["operational", "unknown"], Fields(table).Single(field => field.Name == "retrieved").Categories);
            Assert.Equal(
                Enum.GetNames<Retrieved>().Select(name => name.ToLowerInvariant()),
                Fields(table).Single(field => field.Name == "retrieved").Categories);
        }
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void HasTheStoredPrimaryKeyUnlessItIsASurrogateId(string table)
    {
        // A sample or specimen has a surrogate id because its own id spans several rows (one per
        // biopsy x predictive number), so the schema gives it no primary key at all.
        var key = ModelTable(table).FindPrimaryKey()!;
        IEnumerable<string> expected = key.Properties.Any(IsSurrogate)
            ? []
            : key.Properties.Select(ColumnName);

        Assert.Equal(expected, SchemaTable(table).PrimaryKey);
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void HasTheStoredForeignKeys(string table)
    {
        var expected = ModelTable(table).GetForeignKeys()
            .Select(key => $"{string.Join(",", key.Properties.Select(ColumnName))} -> "
                + $"{key.PrincipalEntityType.GetTableName()}.{string.Join(",", key.PrincipalKey.Properties.Select(ColumnName))}")
            .Order(StringComparer.Ordinal);

        var actual = SchemaTable(table).ForeignKeys
            .Select(key => $"{string.Join(",", key.Fields)} -> {key.ReferencedTable}.{string.Join(",", key.ReferencedFields)}")
            .Order(StringComparer.Ordinal);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void GivesEveryChildTableThePatientAsItsParent()
    {
        foreach (var table in ChildTables)
        {
            var key = Assert.Single(SchemaTable(table).ForeignKeys);
            Assert.Equal(["patient_id"], key.Fields);
            Assert.Equal("patient", key.ReferencedTable);
            Assert.Equal(["patient_id"], key.ReferencedFields);
            Assert.Empty(SchemaTable(table).PrimaryKey);
        }

        Assert.Equal(["patient_id"], SchemaTable("patient").PrimaryKey);
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void DescribesEveryColumnInOneSentence(string table)
    {
        foreach (var field in Fields(table))
        {
            var description = field.Description;
            Assert.False(string.IsNullOrWhiteSpace(description), $"{table}.{field.Name} has no description");
            Assert.True(char.IsUpper(description[0]), $"{table}.{field.Name}: '{description}' does not start a sentence");
            Assert.EndsWith(".", description, StringComparison.Ordinal);
            Assert.DoesNotContain(". ", description, StringComparison.Ordinal);
        }
    }

    public static TheoryData<string> TableNames() =>
        new(ModelTables().Select(entity => entity.GetTableName()!));

    private static string Describe(SchemaField field) => field.Type switch
    {
        FieldType.List => $"list of {field.ItemType!.Value.ToString().ToLowerInvariant()}",
        var type => type.ToString().ToLowerInvariant(),
    };

    /// <summary>The Table Schema type a column of this CLR type is published as.</summary>
    private static string TypeOf(IProperty property)
    {
        var type = Nullable.GetUnderlyingType(property.ClrType) ?? property.ClrType;
        return type switch
        {
            _ when type == typeof(string) || type.IsEnum => "string",
            _ when type == typeof(int) || type == typeof(long) => "integer",
            _ when type == typeof(bool) => "boolean",
            _ when type == typeof(DateOnly) => "date",
            _ when type == typeof(DateTime) => "datetime",
            _ when type == typeof(List<string>) => "list of string",
            _ => throw new InvalidOperationException($"no schema type for {type.Name} ({property.Name})"),
        };
    }

    private static IReadOnlyList<SchemaField> Fields(string table) => SchemaTable(table).Fields;

    private static SchemaTable SchemaTable(string table) =>
        Schema.Tables.SingleOrDefault(candidate => candidate.Name == table)
        ?? throw new InvalidOperationException($"the schema has no table '{table}'");

    private static IEnumerable<(string Name, IProperty Property)> StoredColumns(string table) =>
        ModelTable(table).GetProperties()
            .Where(property => !IsSurrogate(property))
            .Select(property => (ColumnName(property), property));

    // A surrogate id is a primary key the database generates; a key the source supplies (patient_id) is data.
    private static bool IsSurrogate(IReadOnlyProperty property) =>
        property.IsPrimaryKey() && property.ValueGenerated != ValueGenerated.Never;

    private static string ColumnName(IReadOnlyProperty property) =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(property.GetColumnName());

    private static IEntityType ModelTable(string table) =>
        ModelTables().Single(entity => entity.GetTableName() == table);

    private static IEnumerable<IEntityType> ModelTables() =>
        StoredModel.GetEntityTypes().Where(entity => !NotExtracted.Contains(entity.GetTableName()));

    private static readonly IModel StoredModel = BuildModel();

    private static IModel BuildModel()
    {
        // The model biobank_api runs on in production; building it opens no connection.
        var options = new DbContextOptionsBuilder<BiobankDbContext>().UseNpgsql("Host=unused").Options;
        using var context = new BiobankDbContext(options);
        return context.GetService<IDesignTimeModel>().Model;
    }
}
