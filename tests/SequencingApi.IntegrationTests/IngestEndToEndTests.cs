using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using SequencingApi.Application.Features.Ingest;
using SequencingApi.Web.Endpoints;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// The whole pipeline over the real <c>TestData</c> tree and the real repositories (on SQLite, not
/// fakes): an ingest started by <c>POST /admin/ingest</c> reads the tree through the MMCI reader,
/// persists it, and what was stored is then served back over HTTP.
/// </summary>
/// <remarks>
/// The Quartz <c>IngestionJob</c> dispatches the identical <see cref="IngestRecordsCommand"/> through
/// the same runner; <see cref="ScheduledIngestTests"/> covers that path. What the read side does with
/// stored rows is <see cref="SequencingEndpointTests"/>' business; this class checks what the reader
/// makes of the tree survives the trip.
/// </remarks>
public sealed class IngestEndToEndTests : IClassFixture<IngestedSequencingHost>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly HttpClient _ingested;

    public IngestEndToEndTests(IngestedSequencingHost host) => _ingested = host.Client;

    [Fact]
    public async Task IngestStoresTheWholeTreeAndServesASampleBack()
    {
        // 4-21 is p0001 in the mapping table: the pseudonym names the sample folder, the real number
        // is what the patient API knows and therefore what the uploader asks with.
        var body = await GetSequencing(_ingested, "4-21");

        var sample = Assert.Single(body.Samples);
        Assert.Equal("p0001", sample.PseudonymizedPredictiveNumber);

        // Sequenced three times - the resequencing the fixture tree exists to cover.
        Assert.Equal(
            ["240102_NB552710_0064_AHG7L", "240104_M02340_0399_LCBRW", "240430_M02340_0412_ABCDE"],
            sample.RunSamples.Select(runSample => runSample.RunId));

        var analysed = Assert.Single(sample.RunSamples, runSample => runSample.RunId == "240104_M02340_0399_LCBRW");
        Assert.Equal(new DateOnly(2024, 1, 4), analysed.RunDate);
        Assert.Equal("Illumina", analysed.Platform);
        Assert.Equal("M02340", analysed.InstrumentId);
        Assert.Equal(1, analysed.LaneCount);

        // The parameters file names the 2024 HyperCap row, back-filled from the older table version.
        Assert.Equal(["BRCA1", "BRCA2", "TP53"], analysed.Library!.Genes);
        Assert.Equal(250, analysed.Library.InputAmount);

        var analysis = analysed.Analysis;
        Assert.NotNull(analysis);
        Assert.Equal("NextGENe", analysis.PipelineName);

        // Each role the folder holds once, in path order - Reports/ sorts before the BAM. The
        // settings and statistics files beside the reports give no role.
        Assert.Equal(
            ["coverage_report", "variant_report", "vcf", "vcf_filtered", "summary_report", "bam", "bam_index"],
            analysis.FileRoles);

        // 640,32 as the coverage report states it — the fractional depth survives the round trip
        // through the database and the wire, rather than being rounded on the way in.
        Assert.Equal(640.32, analysis.Quality!.MedianReadDepth!.Value, precision: 2);

        // The NextSeq run's lane count is the run's own four, read from its RunInfo.
        Assert.Equal(4, Assert.Single(sample.RunSamples, runSample => runSample.RunId == "240102_NB552710_0064_AHG7L").LaneCount);
    }

    /// <summary>
    /// Every run is served, MammaPrint included, together with what a consumer needs to tell the kinds
    /// apart: the subtype folder the run was filed under and the operator's experiment name.
    /// </summary>
    [Fact]
    public async Task ServesEachRunsSourceClassAndExperimentName()
    {
        var runSamples = Assert.Single((await GetSequencing(_ingested, "4-21")).Samples).RunSamples;

        var analysed = Assert.Single(runSamples, runSample => runSample.RunId == "240104_M02340_0399_LCBRW");
        Assert.Equal("complete-runs", analysed.SourceClass);
        Assert.Equal("HyperCap-EP-240103", analysed.ExperimentName);

        var nextSeq = Assert.Single(runSamples, runSample => runSample.RunId == "240102_NB552710_0064_AHG7L");
        Assert.Equal("nextseq", nextSeq.SourceClass);

        // A MammaPrint run filed under complete-runs: only its experiment name gives it away.
        var mammaPrint = Assert.Single(runSamples, runSample => runSample.RunId == "240430_M02340_0412_ABCDE");
        Assert.Equal("MP_18_2024", mammaPrint.ExperimentName);
    }

    /// <summary>
    /// The two instrument families' incompatible spellings of "clusters passing filter" stay in their
    /// own fields: MiSeq states an absolute count in <c>GenerateFASTQRunStatistics.xml</c>, NextSeq a
    /// percentage in <c>RunCompletionStatus.xml</c>. Sharing a field would make 87 read as 87 clusters.
    /// </summary>
    [Fact]
    public async Task ServesTheRunClusterStatisticsPerInstrumentFamily()
    {
        var runSamples = Assert.Single((await GetSequencing(_ingested, "4-21")).Samples).RunSamples;

        var miSeq = Assert.Single(runSamples, runSample => runSample.RunId == "240104_M02340_0399_LCBRW");
        Assert.Equal(26_901_812L, miSeq.ClusterCountPassingFilter);
        Assert.Null(miSeq.PercentageClustersPassingFilter);

        var nextSeq = Assert.Single(runSamples, runSample => runSample.RunId == "240102_NB552710_0064_AHG7L");
        Assert.Equal(87.14986, nextSeq.PercentageClustersPassingFilter!.Value, precision: 5);
        Assert.Equal(233.356873, nextSeq.ClusterDensity!.Value, precision: 6);
        Assert.Equal(112.832085, nextSeq.EstimatedYield!.Value, precision: 6);
        Assert.Equal("CompletedAsPlanned", nextSeq.CompletionStatus);
        Assert.Null(nextSeq.ClusterCountPassingFilter);

        // "None" is the control software's way of saying nothing went wrong, not a description.
        Assert.Null(nextSeq.ErrorDescription);
    }

    [Theory]
    [InlineData("2021%2F4")]
    [InlineData("2021_4_DNA")]
    public async Task FindsTheSampleWhateverFormThePredictiveNumberIsAskedIn(string predictiveNumber)
    {
        // The mapping table holds 4-21; the patient API writes the same number as 2021/4, and that is
        // the form the uploader asks with.
        var body = await GetSequencing(_ingested, predictiveNumber);

        Assert.Equal("p0001", Assert.Single(body.Samples).PseudonymizedPredictiveNumber);
    }

    [Fact]
    public async Task IngestingTwiceIsIdempotentAndDoesNotDuplicateChildren()
    {
        using var database = new TempSqliteFile();
        using var rootFactory = new WebApplicationFactory<Program>();
        using var client = SqliteWebHost.Configure(rootFactory, database.Path).CreateClient();

        var first = await AdminIngest.IngestAndWaitAsync(client);
        var second = await AdminIngest.IngestAndWaitAsync(client);

        // The scheduled job runs weekly over a tree that mostly has not changed, so a second run must
        // land on exactly the same numbers.
        Assert.Equal(first.IngestedRuns, second.IngestedRuns);
        Assert.Equal(first.IngestedRunSamples, second.IngestedRunSamples);
        Assert.Equal(first.IngestedLibraries, second.IngestedLibraries);
        Assert.Equal(first.IngestedMappingEntries, second.IngestedMappingEntries);
        Assert.Equal(first.ErrorCount, second.ErrorCount);

        // The repositories delete-then-insert, and a broken cascade only shows as duplicated children
        // on the second save - which the ingest's own counts would never reveal.
        var summary = await client.GetFromJsonAsync<SummaryResponse>("/summary", JsonOptions);
        Assert.Equal(5, summary!.SampleCount);   // p0001, p0002, p0003, p0009, p0050
        Assert.Equal(7, summary.RunSampleCount);
        Assert.Equal(3, summary.RunCount);
        Assert.Equal(2, summary.LibraryCount);
        Assert.Equal(3, summary.MappingEntryCount);
        Assert.Equal(1, summary.ResequencedSampleCount);   // p0001, in three runs

        var sample = Assert.Single((await GetSequencing(client, "4-21")).Samples);
        Assert.Equal(3, sample.RunSamples.Count);
        Assert.NotNull(Assert.Single(sample.RunSamples, runSample => runSample.RunId == "240104_M02340_0399_LCBRW").Analysis);
    }

    /// <summary>
    /// A run that leaves the source must leave the database with it. Saving alone only ever adds and
    /// replaces, so before the ingest cleared first, a withdrawn run kept its run-samples indefinitely
    /// — served by <c>GET /sequencing</c> as though still real, with the ingest reporting only what it
    /// had read and nothing about what it had not.
    /// </summary>
    [Fact]
    public async Task ARunWithdrawnFromTheSourceIsRemovedOnTheNextIngest()
    {
        // A copy, because this test mutates the tree and the fixture is shared and stays as committed.
        var tree = Directory.CreateTempSubdirectory().FullName;
        try
        {
            CopyDirectory(Path.Join(SqliteWebHost.TestDataPath, "Runs"), tree);

            using var database = new TempSqliteFile();
            using var rootFactory = new WebApplicationFactory<Program>();
            using var client = SqliteWebHost.Configure(rootFactory, database.Path, tree).CreateClient();

            var before = await AdminIngest.IngestAndWaitAsync(client);
            Assert.Equal(3, before.IngestedRuns);
            Assert.Single((await GetSequencing(client, "84-21")).Samples);

            // p0050 is sequenced only in this run, so withdrawing it withdraws that sample entirely.
            Directory.Delete(Path.Join(tree, "2024", "MiSEQ", "complete-runs", "240430_M02340_0412_ABCDE"), recursive: true);
            Directory.Delete(Path.Join(tree, "2024", "MiSEQ", "mamma-print", "240430_M02340_0412_ABCDE"), recursive: true);

            var after = await AdminIngest.IngestAndWaitAsync(client);
            Assert.Equal(2, after.IngestedRuns);

            // The database is a copy of the source, not the union of every source it has ever seen.
            var summary = await client.GetFromJsonAsync<SummaryResponse>("/summary", JsonOptions);
            Assert.Equal(2, summary!.RunCount);
            Assert.Equal(4, summary.SampleCount);

            // p0050's mapping entry is still there, but nothing is sequenced under it any more.
            Assert.Empty((await GetSequencing(client, "84-21")).Samples);

            // ...and the sample that survives keeps only the runs that still exist.
            var resequenced = Assert.Single((await GetSequencing(client, "4-21")).Samples);
            Assert.Equal(2, resequenced.RunSamples.Count);
            Assert.DoesNotContain(resequenced.RunSamples, runSample => runSample.RunId == "240430_M02340_0412_ABCDE");
        }
        finally
        {
            Directory.Delete(tree, recursive: true);
        }
    }

    private static async Task<SequencingResponse> GetSequencing(HttpClient client, string predictiveNumber) =>
        (await client.GetFromJsonAsync<SequencingResponse>(
            "/sequencing?predictive_number=" + predictiveNumber,
            JsonOptions))!;

    private static void CopyDirectory(string source, string destination)
    {
        Directory.CreateDirectory(destination);

        foreach (var directory in Directory.GetDirectories(source, "*", SearchOption.AllDirectories))
        {
            Directory.CreateDirectory(Path.Join(destination, Path.GetRelativePath(source, directory)));
        }

        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            File.Copy(file, Path.Join(destination, Path.GetRelativePath(source, file)));
        }
    }
}

/// <summary>
/// One host with the <c>TestData</c> tree already ingested, shared by the read-only tests. Ingestion
/// is idempotent and those tests only read, so re-walking the source tree per test would cost time and
/// prove nothing.
/// </summary>
public sealed class IngestedSequencingHost : IAsyncLifetime
{
    private readonly TempSqliteFile _database = new();
    private WebApplicationFactory<Program>? _rootFactory;

    public HttpClient Client { get; private set; } = default!;

    public async Task InitializeAsync()
    {
        _rootFactory = new WebApplicationFactory<Program>();
        Client = SqliteWebHost.Configure(_rootFactory, _database.Path).CreateClient();

        var ingest = await AdminIngest.IngestAndWaitAsync(Client);
        Assert.Null(ingest.Failure);
    }

    public Task DisposeAsync()
    {
        Client?.Dispose();
        _rootFactory?.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }
}
