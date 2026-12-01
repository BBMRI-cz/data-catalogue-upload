using BiobankApi.Infrastructure.Extraction;
using Xunit;

namespace BiobankApi.UnitTests;

/// <summary>
/// The schema loads when the host is built, and one that does not load stops it there: the file ships in
/// the assembly, so a broken one is a broken build, never an API that serves without a schema.
/// </summary>
public sealed class BiobankExtractionSchemaTests
{
    [Fact]
    public void TheEmbeddedSchemaLoads()
    {
        var schema = BiobankExtractionSchema.LoadEmbedded();

        Assert.Equal("biobank-api", schema.Schema.Name);
        Assert.StartsWith("{", schema.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void ASchemaThatDoesNotLoadThrowsWithEveryReason()
    {
        const string broken = """
            {
              "name": "biobank-api",
              "version": 1,
              "tables": { "patient": { "fields": [ { "name": "patient_id", "type": "number" } ] } }
            }
            """;

        var exception = Assert.Throws<InvalidOperationException>(() => BiobankExtractionSchema.Load(broken));

        Assert.Contains("tables.patient has no $schema", exception.Message, StringComparison.Ordinal);
        Assert.Contains("has type 'number'", exception.Message, StringComparison.Ordinal);
    }
}
