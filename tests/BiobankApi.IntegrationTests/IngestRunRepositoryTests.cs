using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Features.Ingest;
using BiobankApi.Infrastructure.Persistence;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// The <c>ingest_run</c> table is what <c>GET /admin/ingest</c> reports from, so an ingest has to
/// be readable from the moment it starts, and its outcome - counts, per-record errors, or the reason
/// it could not run at all - has to land on the same row and survive a restart.
/// </summary>
public sealed class IngestRunRepositoryTests
{
    private static readonly DateTimeOffset Started = new(2026, 10, 25, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task BeforeTheFirstIngestThereIsNothingToReport()
    {
        using var db = new SqliteDatabase();

        var latest = await new SqlIngestRunRepository(db.NewContext(), TimeProvider.System).GetLatestAsync(default);

        Assert.Null(latest);
    }

    [Fact]
    public async Task AStartedIngestReadsBackAsUnfinished()
    {
        using var db = new SqliteDatabase();
        var clock = new SettableClock(Started);
        await new SqlIngestRunRepository(db.NewContext(), clock).StartAsync("run-1", default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), clock).GetLatestAsync(default);

        Assert.NotNull(latest);
        Assert.Equal("run-1", latest.RunId);
        Assert.Equal(Started, latest.StartedAt);
        Assert.Null(latest.FinishedAt);
        Assert.Null(latest.Failure);
        Assert.Empty(latest.Errors);
    }

    [Fact]
    public async Task AFinishedIngestKeepsItsStartAndCarriesItsCountsAndEveryError()
    {
        using var db = new SqliteDatabase();
        var clock = new SettableClock(Started);
        var repository = new SqlIngestRunRepository(db.NewContext(), clock);
        await repository.StartAsync("run-1", default);

        clock.Now = Started.AddMinutes(40);
        ExportParseError[] errors =
        [
            new("xml", "export_1.xml", "missing patient id"),
            new("xml", "P7", "birth year out of range"),
        ];
        await repository.FinishAsync("run-1", new IngestExportsCommandResult(Ingested: 3, Failed: 2, errors, Extraction: null), default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), clock).GetLatestAsync(default);

        Assert.NotNull(latest);
        Assert.Equal(Started, latest.StartedAt);
        Assert.Equal(Started.AddMinutes(40), latest.FinishedAt);
        Assert.Null(latest.Failure);
        Assert.Equal(3, latest.Ingested);
        Assert.Equal(2, latest.Failed);
        Assert.Equal(errors, latest.Errors);
        Assert.Null(latest.Extraction);
    }

    [Fact]
    public async Task AnEngineIngestKeepsTheExtractionFileHashAndTheGapList()
    {
        using var db = new SqliteDatabase();
        var clock = new SettableClock(Started);
        var repository = new SqlIngestRunRepository(db.NewContext(), clock);
        await repository.StartAsync("run-1", default);
        await repository.FinishAsync("run-1", new IngestExportsCommandResult(3, 0, [], Engine("mmci")), default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), clock).GetLatestAsync(default);

        AssertEngine("mmci", latest!.Extraction);
    }

    [Fact]
    public async Task TheLatestGapListIsTheLastFinishedIngestThatRecordedOne()
    {
        using var db = new SqliteDatabase();
        var clock = new SettableClock(Started);
        var repository = new SqlIngestRunRepository(db.NewContext(), clock);
        await repository.StartAsync("engine-older", default);
        await repository.FinishAsync("engine-older", new IngestExportsCommandResult(1, 0, [], Engine("older")), default);
        clock.Now = Started.AddMinutes(1);
        await repository.StartAsync("engine-newer", default);
        clock.Now = Started.AddMinutes(2);
        await repository.FinishAsync("engine-newer", new IngestExportsCommandResult(1, 0, [], Engine("newer")), default);
        clock.Now = Started.AddMinutes(3);
        await repository.StartAsync("xml", default);
        await repository.FinishAsync("xml", new IngestExportsCommandResult(1, 0, [], Extraction: null), default);
        await repository.StartAsync("failed", default);
        await repository.FailAsync("failed", "extraction file not found: /extraction-files/mmci.json", default);
        await repository.StartAsync("unfinished", default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), clock).GetLatestWithGapsAsync(default);

        Assert.Equal("engine-newer", latest!.RunId);
        Assert.Equal(Started.AddMinutes(2), latest.FinishedAt);
        AssertEngine("newer", latest.Extraction);
    }

    [Fact]
    public async Task ThereIsNoGapListBeforeAnEngineIngestFinishes()
    {
        using var db = new SqliteDatabase();
        var repository = new SqlIngestRunRepository(db.NewContext(), TimeProvider.System);
        await repository.StartAsync("xml", default);
        await repository.FinishAsync("xml", new IngestExportsCommandResult(1, 0, [], Extraction: null), default);
        await repository.StartAsync("engine", default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), TimeProvider.System).GetLatestWithGapsAsync(default);

        Assert.Null(latest);
    }

    [Fact]
    public async Task AnEngineIngestThatLeftNoGapsHasAnEmptyGapListNotNone()
    {
        // No gap rows at all - only the extraction row says this was an engine ingest.
        using var db = new SqliteDatabase();
        var repository = new SqlIngestRunRepository(db.NewContext(), TimeProvider.System);
        await repository.StartAsync("engine", default);
        var extraction = new ExtractionReport(
            "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
            "mmci",
            new ExtractionGaps([], []));
        await repository.FinishAsync("engine", new IngestExportsCommandResult(1, 0, [], extraction), default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), TimeProvider.System).GetLatestWithGapsAsync(default);

        Assert.Equal("engine", latest!.RunId);
        Assert.NotNull(latest.Extraction);
        Assert.Equal("mmci", latest.Extraction.Source);
        Assert.Empty(latest.Extraction.Gaps.Undecided);
        Assert.Empty(latest.Extraction.Gaps.FoundNothing);
    }

    [Fact]
    public async Task AnIngestThatCouldNotRunCarriesTheReason()
    {
        using var db = new SqliteDatabase();
        var clock = new SettableClock(Started);
        var repository = new SqlIngestRunRepository(db.NewContext(), clock);
        await repository.StartAsync("run-1", default);

        clock.Now = Started.AddSeconds(1);
        await repository.FailAsync("run-1", "export directory not found: /data/exports", default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), clock).GetLatestAsync(default);

        Assert.NotNull(latest);
        Assert.Equal(Started, latest.StartedAt);
        Assert.Equal(Started.AddSeconds(1), latest.FinishedAt);
        Assert.Equal("export directory not found: /data/exports", latest.Failure);
        Assert.Equal(0, latest.Ingested);
        Assert.Empty(latest.Errors);
    }

    [Fact]
    public async Task TheLatestIsTheLastToStartNotTheLastToFinish()
    {
        using var db = new SqliteDatabase();
        var clock = new SettableClock(Started);
        var repository = new SqlIngestRunRepository(db.NewContext(), clock);
        await repository.StartAsync("older", default);
        clock.Now = Started.AddMinutes(1);
        await repository.StartAsync("newer", default);
        clock.Now = Started.AddMinutes(2);
        await repository.FinishAsync("older", new IngestExportsCommandResult(0, 0, [], Extraction: null), default);

        var latest = await new SqlIngestRunRepository(db.NewContext(), clock).GetLatestAsync(default);

        Assert.Equal("newer", latest!.RunId);
        Assert.Null(latest.FinishedAt);
    }

    private static ExtractionReport Engine(string source) => new(
        "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08",
        source,
        new ExtractionGaps(
            ["tissue_sample.material_type", "tissue_sample.biopsy"],
            [new ExtractionEmptyColumn("patient.accession_numbers", Records: 12, Empty: 12)]));

    private static void AssertEngine(string source, ExtractionReport? extraction)
    {
        Assert.NotNull(extraction);
        Assert.Equal("9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", extraction.FileHash);
        Assert.Equal(source, extraction.Source);
        Assert.Equal(["tissue_sample.material_type", "tissue_sample.biopsy"], extraction.Gaps.Undecided);
        Assert.Equal([new ExtractionEmptyColumn("patient.accession_numbers", Records: 12, Empty: 12)], extraction.Gaps.FoundNothing);
    }
}
