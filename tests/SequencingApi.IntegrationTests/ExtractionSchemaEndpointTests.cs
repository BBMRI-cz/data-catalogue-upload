using System.Net;
using SequencingApi.Infrastructure.Persistence;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// <c>GET /admin/extraction/schema</c> over the real host: the Tool 1 student's tools, or an operator,
/// read the schema the running API was built with, byte for byte.
/// </summary>
public sealed class ExtractionSchemaEndpointTests : IClassFixture<SequencingWebApplicationFactory>
{
    private readonly HttpClient _client;

    public ExtractionSchemaEndpointTests(SequencingWebApplicationFactory factory) => _client = factory.CreateClient();

    [Fact]
    public async Task ServesTheEmbeddedSchemaUnchangedAsJson()
    {
        using var response = await _client.GetAsync("/admin/extraction/schema");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(EmbeddedSchemaBytes(), await response.Content.ReadAsByteArrayAsync());
    }

    // Read straight from the assembly rather than through the code that serves it.
    private static byte[] EmbeddedSchemaBytes()
    {
        using var stream = typeof(SequencingDbContext).Assembly.GetManifestResourceStream("sequencing-api.schema.json")
            ?? throw new InvalidOperationException("the schema is not embedded");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
