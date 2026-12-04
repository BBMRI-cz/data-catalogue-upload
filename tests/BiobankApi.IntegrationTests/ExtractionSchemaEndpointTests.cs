using System.Net;
using BiobankApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.Mvc.Testing;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// <c>GET /admin/extraction/schema</c> over the real host: the Tool 1 student's tools, or an operator,
/// read the schema the running API was built with, byte for byte.
/// </summary>
public sealed class ExtractionSchemaEndpointTests
{
    [Fact]
    public async Task ServesTheEmbeddedSchemaUnchangedAsJson()
    {
        using var baseFactory = new WebApplicationFactory<Program>();
        using var factory = baseFactory.WithWebHostBuilder(builder => builder
            .UseSetting("DisableScheduler", "true")
            .UseSetting("BIOBANK_EXTRACTION_FILE", ExportDirectory.MmciExtractionFile));
        using var client = factory.CreateClient();

        using var response = await client.GetAsync("/admin/extraction/schema");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(EmbeddedSchemaBytes(), await response.Content.ReadAsByteArrayAsync());
    }

    // Read straight from the assembly rather than through the code that serves it.
    private static byte[] EmbeddedSchemaBytes()
    {
        using var stream = typeof(BiobankDbContext).Assembly.GetManifestResourceStream("biobank-api.schema.json")
            ?? throw new InvalidOperationException("the schema is not embedded");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
