using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain.Runs;
using SequencingApi.Web.Endpoints;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// The <c>/summary</c> cases the shared corpus cannot show, each over a host of its own. Its counters
/// are computed in SQL on every call, so a test is the only thing between a mis-written query and a
/// wrong number; the corpus's own summary is asserted in <see cref="SequencingEndpointTests"/>.
/// </summary>
public sealed class SummaryEndpointTests
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    [Fact]
    public async Task AnEmptyDatabaseSummarisesToZeroesAndNoDates()
    {
        using var database = new TempSqliteFile();
        using var root = new WebApplicationFactory<Program>();
        using var client = SqliteWebHost.Configure(root, database.Path, source: new HeldSequencingDataSource())
            .CreateClient();

        var summary = await client.GetFromJsonAsync<SummaryResponse>("/summary", JsonOptions);

        Assert.Equal(new SummaryResponse(0, 0, 0, 0, 0, 0, 0, 0, FirstRunDate: null, LastRunDate: null), summary);
    }

    [Fact]
    public async Task AnUndatedRunIsCountedWithoutHidingTheOthersDates()
    {
        var undated = SequencingRunAggregate.Create("230101_N0000000_0000_0000000000").Value;
        var dated = SequencingRunAggregate.Create("240104_M02340_0399_LCBRW", runDate: new DateOnly(2024, 1, 4)).Value;
        var source = new HeldSequencingDataSource(records: new RecordReadResult([undated, dated], [], [], []));

        using var database = new TempSqliteFile();
        using var root = new WebApplicationFactory<Program>();
        using var client = SqliteWebHost.Configure(root, database.Path, source: source).CreateClient();
        Assert.Null((await AdminIngest.IngestAndWaitAsync(client)).Failure);

        var summary = await client.GetFromJsonAsync<SummaryResponse>("/summary", JsonOptions);

        Assert.Equal(2, summary!.RunCount);
        Assert.Equal(new DateOnly(2024, 1, 4), summary.FirstRunDate);
        Assert.Equal(new DateOnly(2024, 1, 4), summary.LastRunDate);
    }
}
