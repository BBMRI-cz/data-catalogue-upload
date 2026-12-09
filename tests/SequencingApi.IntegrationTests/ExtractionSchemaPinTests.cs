using System.Text.Json;
using ExtractionEngine.Schema;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using SequencingApi.Infrastructure.Extraction;
using SequencingApi.Infrastructure.Persistence;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// Pins the target schema sequencing_api publishes for extraction files (<c>sequencing-api</c>, embedded
/// in Infrastructure) to the EF Core model and the domain enums, so the schema and the tables cannot drift
/// apart: a column added, renamed, retyped or made optional fails here until the schema says so too.
/// </summary>
public sealed class ExtractionSchemaPinTests
{
    // The run log records what an ingest did; it is not data an extraction file fills.
    private static readonly string[] NotExtracted = ["ingest_run"];

    // Stored, but computed by the API from what an extraction file reads, so no file fills them: the
    // matcher's link to a library, a library's own key, the lookup form of a predictive number, and the
    // roles an analysis works out from its file names.
    private static readonly string[] Computed =
    [
        "run_sample.library_id",
        "library.library_id",
        "predictive_mapping.normalized_predictive_number",
        "analysis.file_roles",
    ];

    private static readonly TargetSchema Schema = SequencingExtractionSchema.LoadEmbedded().Schema;

    [Fact]
    public void IsSequencingApiVersionOne()
    {
        Assert.Equal("sequencing-api", Schema.Name);
        Assert.Equal(1, Schema.Version);
    }

    [Fact]
    public void HasATableForEveryTableTheDatabaseStoresButTheRunLog()
    {
        var stored = ModelTables().Select(entity => entity.GetTableName()!).Order(StringComparer.Ordinal);

        Assert.Equal(stored, Schema.Tables.Select(table => table.Name).Order(StringComparer.Ordinal));
        Assert.Equal(
            ["sequencing_run", "run_sample", "analysis", "quality_metrics", "library", "predictive_mapping"],
            Schema.Tables.Select(table => table.Name));
    }

    [Fact]
    public void LeavesOutExactlyTheStoredColumnsTheApiComputes()
    {
        // Each is still a stored column - a renamed or dropped one would otherwise leave this list
        // excusing a column that no longer exists - and none of them is in the schema.
        foreach (var column in Computed)
        {
            var (table, name) = Split(column);
            Assert.Contains(name, ModelTable(table).GetProperties().Select(ColumnName));
            Assert.DoesNotContain(name, Fields(table).Select(field => field.Name));
        }
    }

    [Fact]
    public void HasEachAnalysisFileNamesAsAListOfStrings()
    {
        var fileNames = Fields("analysis").Single(field => field.Name == "file_names");

        Assert.Equal(FieldType.List, fileNames.Type);
        Assert.Equal(FieldType.String, fileNames.ItemType);
        Assert.False(fileNames.Required);
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void HasEveryStoredColumnButTheComputedOnesInSnakeCaseWithItsType(string table)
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
        // No stored column is an enum today - the one domain enum, FileRole, reaches the database only
        // through the computed file_roles - so every column has no categories until one is.
        foreach (var column in StoredColumns(table))
        {
            var field = Fields(table).Single(candidate => candidate.Name == column.Name);
            var enumType = Nullable.GetUnderlyingType(column.Property.ClrType) ?? column.Property.ClrType;

            IEnumerable<string> expected = enumType.IsEnum
                ? Enum.GetNames(enumType).Select(name => JsonNamingPolicy.SnakeCaseLower.ConvertName(name))
                : [];

            Assert.Equal(expected, field.Categories);
        }
    }

    [Theory]
    [MemberData(nameof(TableNames))]
    public void HasTheStoredPrimaryKeyUnlessTheApiComputesIt(string table)
    {
        // A library is keyed on the id it computes from its name and start date, so the schema gives it no
        // primary key at all.
        var key = ModelTable(table).FindPrimaryKey()!;
        IEnumerable<string> expected = key.Properties.Any(property => IsComputed(table, property))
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
    public void NestsTheRunsTablesUnderTheRunAndLeavesTheOtherTwoAtTheTop()
    {
        Assert.Equal(["sequencing_run.run_id"], ParentKeys("run_sample"));
        Assert.Equal(
            ["run_sample.run_id", "run_sample.pseudonymized_predictive_number"],
            ParentKeys("analysis"));
        Assert.Equal(
            ["analysis.run_id", "analysis.pseudonymized_predictive_number"],
            ParentKeys("quality_metrics"));

        Assert.Empty(SchemaTable("sequencing_run").ForeignKeys);
        Assert.Empty(SchemaTable("library").ForeignKeys);
        Assert.Empty(SchemaTable("predictive_mapping").ForeignKeys);
        Assert.Empty(SchemaTable("library").PrimaryKey);

        static IEnumerable<string> ParentKeys(string table)
        {
            var key = Assert.Single(SchemaTable(table).ForeignKeys);
            Assert.Equal(key.ReferencedFields, key.Fields);
            return key.ReferencedFields.Select(field => $"{key.ReferencedTable}.{field}");
        }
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
            _ when type == typeof(double) => "number",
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
            .Where(property => !IsComputed(table, property))
            .Select(property => (ColumnName(property), property));

    private static bool IsComputed(string table, IReadOnlyProperty property) =>
        Computed.Contains($"{table}.{ColumnName(property)}");

    private static (string Table, string Column) Split(string column) =>
        (column[..column.IndexOf('.')], column[(column.IndexOf('.') + 1)..]);

    private static string ColumnName(IReadOnlyProperty property) =>
        JsonNamingPolicy.SnakeCaseLower.ConvertName(property.GetColumnName());

    private static IEntityType ModelTable(string table) =>
        ModelTables().Single(entity => entity.GetTableName() == table);

    private static IEnumerable<IEntityType> ModelTables() =>
        StoredModel.GetEntityTypes().Where(entity => !NotExtracted.Contains(entity.GetTableName()));

    private static readonly IModel StoredModel = BuildModel();

    private static IModel BuildModel()
    {
        // The model sequencing_api runs on in production; building it opens no connection.
        var options = new DbContextOptionsBuilder<SequencingDbContext>().UseNpgsql("Host=unused").Options;
        using var context = new SequencingDbContext(options);
        return context.GetService<IDesignTimeModel>().Model;
    }
}
