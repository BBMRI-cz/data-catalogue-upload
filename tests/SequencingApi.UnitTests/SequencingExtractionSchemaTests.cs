using SequencingApi.Infrastructure.Extraction;
using Xunit;

namespace SequencingApi.UnitTests;

/// <summary>
/// The schema loads when the host is built, and one that does not load stops it there: the file ships in
/// the assembly, so a broken one is a broken build, never an API that serves without a schema.
/// </summary>
public sealed class SequencingExtractionSchemaTests
{
    [Fact]
    public void TheEmbeddedSchemaLoads()
    {
        var schema = SequencingExtractionSchema.LoadEmbedded();

        Assert.Equal("sequencing-api", schema.Schema.Name);
        Assert.StartsWith("{", schema.Json, StringComparison.Ordinal);
    }

    [Fact]
    public void ASchemaThatDoesNotLoadThrowsWithEveryReason()
    {
        const string broken = """
            {
              "name": "sequencing-api",
              "version": 1,
              "tables": { "sequencing_run": { "fields": [ { "name": "run_id", "type": "time" } ] } }
            }
            """;

        var exception = Assert.Throws<InvalidOperationException>(() => SequencingExtractionSchema.Load(broken));

        Assert.Contains("tables.sequencing_run has no $schema", exception.Message, StringComparison.Ordinal);
        Assert.Contains("has type 'time'", exception.Message, StringComparison.Ordinal);
    }
}
