using System.Net;
using System.Security.Cryptography;
using System.Text.Json;
using BiobankApi.Application.Abstractions.Export;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// <c>GET /admin/extraction/gaps</c> over the real host: the gap list of the latest finished ingest that
/// ran the engine, which the Tool 1 student reads without starting a run - and the extraction file's hash
/// on <c>GET /admin/ingest</c>, which tells an operator which extraction file produced the data.
/// </summary>
public sealed class ExtractionGapsEndpointTests
{
    private static readonly string MmciExtractionFile = ExportDirectory.MmciExtractionFile;

    [Fact]
    public async Task AnEngineIngestServesItsGapListAndShowsTheExtractionFilesHash()
    {
        using var exports = new ExportDirectory().WithRecorded("02_sts_only.xml");
        using var factory = new BiobankWebApplicationFactory(new Dictionary<string, string>
        {
            ["BIOBANK_SOURCE"] = "extraction",
            ["BIOBANK_EXTRACTION_FILE"] = MmciExtractionFile,
            ["BIOBANK_DATA_PATH"] = exports.Path,
        });
        using var client = factory.CreateClientWithSchema();

        using var status = await AdminIngest.IngestAndWaitAsync(client);
        using var response = await client.GetAsync("/admin/extraction/gaps");

        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(MmciExtractionFile)));
        var run = status.RootElement.GetProperty("last_run");
        Assert.Equal(hash, run.GetProperty("extraction_file_hash").GetString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var gaps = body.RootElement;
        Assert.Equal(
            ["run_id", "finished_at", "source", "file_hash", "undecided", "found_nothing"],
            gaps.EnumerateObject().Select(property => property.Name));
        Assert.Equal(run.GetProperty("run_id").GetString(), gaps.GetProperty("run_id").GetString());
        Assert.Equal(run.GetProperty("finished_at").GetDateTimeOffset(), gaps.GetProperty("finished_at").GetDateTimeOffset());
        Assert.Equal("mmci", gaps.GetProperty("source").GetString());
        Assert.Equal(hash, gaps.GetProperty("file_hash").GetString());
        // MMCI's extraction file has a line for every column.
        Assert.Empty(gaps.GetProperty("undecided").EnumerateArray());

        // The export's patient lists no accession numbers; its one specimen fills every mapped column.
        var nothing = Assert.Single(gaps.GetProperty("found_nothing").EnumerateArray());
        Assert.Equal("patient.accession_numbers", nothing.GetProperty("column").GetString());
        Assert.Equal(1, nothing.GetProperty("records").GetInt32());
        Assert.Equal(1, nothing.GetProperty("empty").GetInt32());
    }

    [Fact]
    public async Task AnswersNotFoundBeforeAnyEngineIngest()
    {
        using var factory = new BiobankWebApplicationFactory(new HeldPatientExportSource(new ExportParseResult([], [], Extraction: null)));
        using var client = factory.CreateClientWithSchema();

        using var beforeAnyIngest = await client.GetAsync("/admin/extraction/gaps");
        using var status = await AdminIngest.IngestAndWaitAsync(client);
        using var afterAnIngestWithoutTheEngine = await client.GetAsync("/admin/extraction/gaps");

        Assert.Equal(HttpStatusCode.NotFound, beforeAnyIngest.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, afterAnIngestWithoutTheEngine.StatusCode);
    }
}
