using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc.Testing;
using SequencingApi.Web.Endpoints;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// The read side over HTTP, against the real ingest, repositories, reader and mappers on SQLite. The
/// host ingests <see cref="SequencingFixtures.Corpus"/> through the held data source first, so what is
/// served is what was actually stored, and the expected values come from aggregates built here rather
/// than from the MMCI reader.
/// </summary>
public sealed class SequencingEndpointTests : IClassFixture<HeldCorpusHost>
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly HttpClient _client;

    public SequencingEndpointTests(HeldCorpusHost host) => _client = host.Client;

    [Fact]
    public async Task GroupsTheRunSamplesByPseudonymOneSampleEachOrderedByRun()
    {
        // 2029/5678 and 5678-29 are one number written two ways, so both pseudonyms are its samples.
        var body = await Get("/sequencing?predictive_number=2029/5678");

        Assert.Equal("2029/5678", body.PredictiveNumber);
        Assert.Equal(["p0001", "p0002"], body.Samples.Select(sample => sample.PseudonymizedPredictiveNumber));

        var p0001 = body.Samples[0];
        Assert.Equal(
            [SequencingFixtures.NextSeqRunId, SequencingFixtures.MiSeqRunId],
            p0001.RunSamples.Select(runSample => runSample.RunId));
        Assert.Equal([SequencingFixtures.NextSeqRunId], body.Samples[1].RunSamples.Select(runSample => runSample.RunId));
    }

    [Theory]
    [InlineData("2029%2F5678")]     // the biobank
    [InlineData("2029_5678_DNA")]   // a NextSeq sample sheet
    [InlineData("5678-29")]         // an older MiSeq sample sheet
    [InlineData("29-5678")]
    public async Task FindsTheNumberWhateverFormItIsAskedIn(string predictiveNumber)
    {
        var body = await Get("/sequencing?predictive_number=" + predictiveNumber);

        Assert.Equal(["p0001", "p0002"], body.Samples.Select(sample => sample.PseudonymizedPredictiveNumber));
    }

    [Fact]
    public async Task FindsANumberWithNoNormalizedFormVerbatim()
    {
        var body = await Get("/sequencing?predictive_number=ST12-23");

        var sample = Assert.Single(body.Samples);
        Assert.Equal("p0003", sample.PseudonymizedPredictiveNumber);
        Assert.Equal([SequencingFixtures.MiSeqRunId], sample.RunSamples.Select(runSample => runSample.RunId));
    }

    [Fact]
    public async Task ServesTheRunsOwnMetadataBesideEachRunSample()
    {
        var runSamples = (await Get("/sequencing?predictive_number=2029/5678")).Samples[0].RunSamples;

        var miSeq = Assert.Single(runSamples, runSample => runSample.RunId == SequencingFixtures.MiSeqRunId);
        Assert.Equal(new DateOnly(2024, 1, 4), miSeq.RunDate);
        Assert.Equal("Illumina", miSeq.Platform);
        Assert.Equal("M02340", miSeq.InstrumentId);
        Assert.Equal("000000000-LCBRW", miSeq.FlowcellId);
        Assert.Equal(1, miSeq.LaneCount);
        Assert.Equal("complete-runs", miSeq.SourceClass);
        Assert.Equal("HyperCap-EP-240103", miSeq.ExperimentName);
        Assert.Equal(94.7, miSeq.PercentageQ30);
        Assert.Equal(26_901_812L, miSeq.ClusterCountPassingFilter);
        Assert.Null(miSeq.PercentageClustersPassingFilter);

        // The lane count is the run's own, not counted from a sample's files.
        var nextSeq = Assert.Single(runSamples, runSample => runSample.RunId == SequencingFixtures.NextSeqRunId);
        Assert.Equal(4, nextSeq.LaneCount);
        Assert.Equal(87.14986, nextSeq.PercentageClustersPassingFilter);
        Assert.Equal(233.356873, nextSeq.ClusterDensity);
        Assert.Equal(112.832085, nextSeq.EstimatedYield);
        Assert.Equal("CompletedAsPlanned", nextSeq.CompletionStatus);
        Assert.Equal("Flowcell temperature out of range", nextSeq.ErrorDescription);
    }

    [Fact]
    public async Task ServesTheLinkedLibraryWithItsGenes()
    {
        var runSamples = (await Get("/sequencing?predictive_number=2029/5678")).Samples[0].RunSamples;

        var library = Assert.Single(runSamples, runSample => runSample.RunId == SequencingFixtures.MiSeqRunId).Library;

        Assert.NotNull(library);
        Assert.Equal(250, library!.InputAmount);
        Assert.Equal("KAPA HyperPlus", library.LibraryPrepKit);
        Assert.False(library.PcrFree);
        Assert.Equal("KAPA HyperCap", library.TargetEnrichmentKit);
        Assert.True(library.UmiPresent);
        Assert.Equal(350, library.IntendedInsertSize);
        Assert.Equal(151, library.IntendedReadLength);

        // The star is the table's, and the uploader reads it to place the gene.
        Assert.Equal(["BRCA1*", "BRCA2", "TP53"], library.Genes);
    }

    [Fact]
    public async Task ARunSampleWithNoLibraryOrAnUnstoredOneIsServedNone()
    {
        var body = await Get("/sequencing?predictive_number=2029/5678");

        var unlinked = Assert.Single(body.Samples[0].RunSamples, runSample => runSample.RunId == SequencingFixtures.NextSeqRunId);
        Assert.Null(unlinked.Library);

        // Linked by id to a library the source did not hold - legal, since there is no foreign key.
        var dangling = Assert.Single(body.Samples[1].RunSamples);
        Assert.Null(dangling.Library);
    }

    [Fact]
    public async Task ServesTheAnalysisWithItsFileRolesEachOnceAndItsQuality()
    {
        var runSamples = (await Get("/sequencing?predictive_number=2029/5678")).Samples[0].RunSamples;

        var analysis = Assert.Single(runSamples, runSample => runSample.RunId == SequencingFixtures.MiSeqRunId).Analysis;

        Assert.NotNull(analysis);

        Assert.Equal("NextGENe", analysis!.PipelineName);
        Assert.Equal("GRCh37", analysis.ReferenceGenome);
        Assert.Equal(["bam", "bam_index", "vcf_filtered"], analysis.FileRoles);
        Assert.Equal(640.32, analysis.Quality!.MedianReadDepth);
        Assert.Equal(151, analysis.Quality.ObservedReadLength);
    }

    [Fact]
    public async Task ARunSampleHasAtMostOneAnalysis()
    {
        var body = await Get("/sequencing?predictive_number=2029/5678");

        var notAnalysed = Assert.Single(body.Samples[0].RunSamples, runSample => runSample.RunId == SequencingFixtures.NextSeqRunId);
        Assert.Null(notAnalysed.Analysis);

        // An analysis that reported no quality and no outputs is still the one analysis.
        var bare = Assert.Single(body.Samples[1].RunSamples).Analysis;
        Assert.NotNull(bare);
        Assert.Equal("NextGENe", bare!.PipelineName);
        Assert.Empty(bare.FileRoles);
        Assert.Null(bare.Quality);
    }

    [Fact]
    public async Task NoneOfTheRemovedFieldsIsServed()
    {
        using var response = await _client.GetAsync("/sequencing?predictive_number=2029/5678");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        var served = PropertyNames(document.RootElement).ToHashSet(StringComparer.Ordinal);

        // Checked on the wire rather than on the response records, which would not show a key the
        // serializer added.
        string[] removed =
        [
            "id_scheme", "instrument_model", "assay", "workflow", "sample_index", "sample_type", "files",
            "analysis_type", "panel_id", "name", "abbreviation", "vendor", "catalogue_code",
            "target_regions_ref", "run_number", "chemistry", "reagent_kit", "reads",

            // #152's names, renamed to the model's: the pseudonym, the run-samples, the library with its
            // genes on it, and the one analysis.
            "sample_id", "runs", "library_preparation", "panel", "analyses",
        ];
        Assert.All(removed, field => Assert.DoesNotContain(field, served));

        // ...while the ones the uploader reads are all there.
        Assert.Contains("pseudonymized_predictive_number", served);
        Assert.Contains("run_samples", served);
        Assert.Contains("lane_count", served);
        Assert.Contains("library", served);
        Assert.Contains("genes", served);
        Assert.Contains("analysis", served);
        Assert.Contains("file_roles", served);
    }

    [Fact]
    public async Task ARunSampleWithNoMappingEntryIsNeverServed()
    {
        // p0009 is stored - /summary counts it - but no number reaches it, not even its own pseudonym.
        var body = await Get("/sequencing?predictive_number=p0009");

        Assert.Empty(body.Samples);
    }

    [Fact]
    public async Task AMappingEntryWithNoSampleFolderIsAnEmptyAnswer()
    {
        var body = await Get("/sequencing?predictive_number=2030/1");

        Assert.Empty(body.Samples);
    }

    [Fact]
    public async Task AnUnknownPredictiveNumberIsAnEmptyAnswerRatherThanANotFound()
    {
        // The uploader's gateway calls EnsureSuccessStatusCode, so a 404 would throw there. "This
        // patient has no sequencing" is the normal case, not an error.
        using var response = await _client.GetAsync("/sequencing?predictive_number=no-such-number");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<SequencingResponse>(JsonOptions, default);
        Assert.Empty(body!.Samples);
    }

    [Theory]
    [InlineData("/sequencing")]
    [InlineData("/sequencing?predictive_number=")]
    public async Task AMissingPredictiveNumberIsRejected(string path)
    {
        // A malformed request must not read like a well-formed one with nothing to return.
        using var response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task ServesTheCorpusSummary()
    {
        var summary = await _client.GetFromJsonAsync<SummaryResponse>("/summary", JsonOptions);

        Assert.Equal(
            new SummaryResponse(
                SampleCount: 4,                     // p0001, p0002, p0003, p0009 - the unmapped one too
                SamplesWithAnalysis: 2,             // p0001, p0002
                ResequencedSampleCount: 1,          // p0001, in both runs
                RunSampleCount: 5,
                RunCount: 2,
                LibraryCount: 1,
                SamplesWithUnresolvedLibrary: 2,    // p0003 has none; p0002's is not stored
                MappingEntryCount: 4,               // p0004 included, though no folder carries it
                FirstRunDate: new DateOnly(2024, 1, 2),
                LastRunDate: new DateOnly(2024, 1, 4)),
            summary);
    }

    private async Task<SequencingResponse> Get(string path)
    {
        using var response = await _client.GetAsync(path);

        response.EnsureSuccessStatusCode();
        return (await response.Content.ReadFromJsonAsync<SequencingResponse>(JsonOptions, default))!;
    }

    private static IEnumerable<string> PropertyNames(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .SelectMany(property => PropertyNames(property.Value).Prepend(property.Name)),
        JsonValueKind.Array => element.EnumerateArray().SelectMany(PropertyNames),
        _ => [],
    };
}

/// <summary>
/// One host with <see cref="SequencingFixtures.Corpus"/> already ingested, shared by the whole test
/// class. These tests only read, so ingesting per test would cost time and prove nothing.
/// </summary>
public sealed class HeldCorpusHost : IAsyncLifetime
{
    private readonly TempSqliteFile _database = new();
    private WebApplicationFactory<Program>? _rootFactory;

    public HttpClient Client { get; private set; } = default!;

    public async Task InitializeAsync()
    {
        _rootFactory = new WebApplicationFactory<Program>();
        var source = new HeldSequencingDataSource(records: SequencingFixtures.Corpus());
        Client = SqliteWebHost.Configure(_rootFactory, _database.Path, source: source).CreateClient();

        var ingest = await AdminIngest.IngestAndWaitAsync(Client);
        Assert.Null(ingest.Failure);
        Assert.Equal(0, ingest.ErrorCount);
    }

    public Task DisposeAsync()
    {
        Client?.Dispose();
        _rootFactory?.Dispose();
        _database.Dispose();
        return Task.CompletedTask;
    }
}
