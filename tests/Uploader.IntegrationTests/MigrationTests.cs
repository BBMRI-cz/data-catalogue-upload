using Microsoft.EntityFrameworkCore;
using Uploader.Application.Abstractions;
using Uploader.Application.Features.Sync;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.Persistence;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// The deployed uploader builds its schema from the migrations (<c>RUN_MIGRATIONS</c>), while every
/// other test here builds it from the model. These close that gap: a model change without its
/// migration, or a migration that does not create what the repositories write, fails here rather than
/// on the server.
/// </summary>
public sealed class MigrationTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 25, 2, 0, 0, TimeSpan.Zero);

    [Fact]
    public void TheMigrationsMatchTheModel()
    {
        using var context = new UploaderDbContext(
            new DbContextOptionsBuilder<UploaderDbContext>().UseNpgsql("Host=unused").Options);

        Assert.False(context.Database.HasPendingModelChanges(), "The uploader model has changes no migration applies.");
    }

    [Fact]
    public async Task TheMigratedSchemaHoldsTheUnmappedList()
    {
        using var db = new SqliteDatabase();
        var key = new UnmappedKey(OntologyFields.StorageConditions, "9", TermContext.Material("tissue"));
        var hints = TermHints.Material("Unknown tissue");

        await new SqlUnmappedValueRepository(db.NewMigratedContext(), new SettableClock(Now))
            .ReplaceAsync("run-1", new Dictionary<UnmappedKey, UnmappedTally> { [key] = new(hints, 3) }, default);

        var entry = Assert.Single(
            await new SqlUnmappedValueRepository(db.NewMigratedContext(), TimeProvider.System).GetAllAsync(default));
        Assert.Equal(new UnmappedListEntry(key, hints, 3, Now), entry);
    }

    /// <summary>
    /// Before the label became a hint it was part of the stored context, so a row from then is keyed
    /// on something no run writes any more. The migration empties the list rather than mix the two
    /// keys; the next clean run refills it.
    /// </summary>
    [Fact]
    public async Task TheLabelMigrationEmptiesTheUnmappedList()
    {
        using var db = new SqliteDatabase();
        const string labelledContext = """{"sampleType":"tissue","label":"Unknown tissue"}""";
        using (var before = db.NewContextMigratedTo("AddSyncRunUnmappedCount"))
        {
            await before.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO unmapped_value (Field, Value, Context, Count, FirstSeenAt, LastRunId)
                VALUES ('Biospecimens.storageConditions', '9', {labelledContext}, 3, {Now}, 'run-1')
                """);
        }

        var entries = await new SqlUnmappedValueRepository(db.NewMigratedContext(), TimeProvider.System)
            .GetAllAsync(default);

        Assert.Empty(entries);
    }

    [Fact]
    public async Task TheMigratedSchemaHoldsTheRunsUnmappedCount()
    {
        using var db = new SqliteDatabase();
        var runs = new SyncRunRepository(db.NewMigratedContext(), new SettableClock(Now));
        await runs.StartAsync("run-1", default);
        await runs.FinishAsync(new RunCatalogueSyncCommandResult("run-1") { Unmapped = 4 }, default);

        var latest = await new SyncRunRepository(db.NewMigratedContext(), TimeProvider.System).GetLatestAsync(default);

        Assert.Equal(4, latest!.Unmapped);
    }

    [Fact]
    public async Task TheMigratedSchemaHoldsTheRunsMappingFile()
    {
        using var db = new SqliteDatabase();
        var runs = new SyncRunRepository(db.NewMigratedContext(), new SettableClock(Now));
        await runs.StartAsync("run-1", default);
        await runs.RecordMappingFileAsync("run-1", new MappingFileIdentity("mmci", "5e1f"), default);
        await runs.FinishAsync(new RunCatalogueSyncCommandResult("run-1"), default);

        var latest = await new SyncRunRepository(db.NewMigratedContext(), TimeProvider.System).GetLatestAsync(default);

        Assert.Equal(new MappingFileIdentity("mmci", "5e1f"), latest!.MappingFile);
    }
}
