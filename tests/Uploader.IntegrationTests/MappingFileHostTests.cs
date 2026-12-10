using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Uploader.Application.Abstractions;
using Uploader.Infrastructure.MappingFiles;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// The mapping file over the real host: it is the one <c>UPLOADER_MAPPING_FILE</c> names, the host
/// refuses to start without one, and <c>GET /admin/sync</c> says which file a run published with - or,
/// for a run that could not load it, why not.
/// </summary>
public sealed class MappingFileHostTests
{
    [Fact]
    public void TheHostReadsTheMappingFileFromDisk()
    {
        using var factory = new UploaderWebApplicationFactory(new HeldSourceDataGateway());

        Assert.IsType<MappingFileOnDisk>(factory.Services.GetRequiredService<IMappingFileProvider>());
    }

    /// <summary>
    /// With no mapping file every value would go unmapped and every published term would be erased at
    /// the next save, so the host stops at startup and names the setting it is missing.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void TheHostWithoutAMappingFileFailsAtStartup(string? mappingFile)
    {
        using var factory = new UploaderWebApplicationFactory(
            new HeldSourceDataGateway(),
            new Dictionary<string, string?> { ["UPLOADER_MAPPING_FILE"] = mappingFile });

        var exception = Assert.Throws<InvalidOperationException>(() => factory.Services);

        Assert.Contains("UPLOADER_MAPPING_FILE", exception.Message, StringComparison.Ordinal);
    }

    /// <summary>The run names the file it published with: its source, and the sha256 of the bytes it read.</summary>
    [Fact]
    public async Task ARunReportsTheMappingFileItPublishedWith()
    {
        using var factory = new UploaderWebApplicationFactory(new HeldSourceDataGateway());
        using var client = factory.CreateClientWithSchema();

        using var status = await AdminSync.SyncAndWaitAsync(client);

        var run = status.RootElement.GetProperty("last_run");
        Assert.Equal(JsonValueKind.Null, run.GetProperty("failure").ValueKind);
        Assert.Equal("mmci", run.GetProperty("mapping_file_source").GetString());
        Assert.Equal(
            Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(MmciMappingFile.Path))),
            run.GetProperty("mapping_file_hash").GetString());
    }

    /// <summary>
    /// The file is read at every sync rather than at startup, so a missing one fails the run - before
    /// the biobank is asked for a single patient - and the run says why, and names no mapping file.
    /// </summary>
    [Fact]
    public async Task ARunWhoseMappingFileIsMissingStopsBeforeAnyPatientAndSaysWhy()
    {
        var path = Path.Join(Path.GetTempPath(), $"mapping-file-{Guid.NewGuid():N}.json");
        var source = new HeldSourceDataGateway();
        using var factory = new UploaderWebApplicationFactory(
            source,
            new Dictionary<string, string?> { ["UPLOADER_MAPPING_FILE"] = path });
        using var client = factory.CreateClientWithSchema();

        using var status = await AdminSync.SyncAndWaitAsync(client);

        var run = status.RootElement.GetProperty("last_run");
        Assert.Equal($"Cannot load the mapping file: mapping file not found: {path}", run.GetProperty("failure").GetString());
        Assert.Equal(JsonValueKind.Null, run.GetProperty("mapping_file_hash").ValueKind);
        Assert.Equal(JsonValueKind.Null, run.GetProperty("mapping_file_source").ValueKind);
        Assert.Equal(0, source.Fetches);
    }
}
