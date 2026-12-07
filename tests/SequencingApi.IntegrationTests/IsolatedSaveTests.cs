using SequencingApi.Infrastructure.Persistence;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// The save loop all three repositories share: a failing batch is retried record by record so one bad
/// record is reported rather than fatal, and cancellation is never mistaken for a bad record.
/// </summary>
public sealed class IsolatedSaveTests : IDisposable
{
    private readonly SqliteDatabase _db = new();

    public void Dispose() => _db.Dispose();

    [Fact]
    public async Task AFailingBatchIsRetriedRecordByRecordAndOnlyTheBadRecordIsReported()
    {
        await using var context = _db.NewContext();
        var saved = new List<string>();

        var failures = await IsolatedSave.SaveAsync(
            context,
            ["a", "bad", "c", "d"],
            batchSize: 3,
            batch =>
            {
                if (batch.Contains("bad"))
                {
                    throw new InvalidOperationException("refused");
                }

                saved.AddRange(batch);
                return Task.CompletedTask;
            },
            record => record);

        Assert.Equal(["a", "c", "d"], saved);
        var failure = Assert.Single(failures);
        Assert.Equal(("bad", "refused"), (failure.Reference, failure.Reason));
    }

    [Fact]
    public async Task CancellationPropagatesInsteadOfBeingReportedAsRecordFailures()
    {
        // The loop catches broadly so one bad record cannot abort a run. Cancellation must be the
        // exception: caught, it would be retried per record, fail again, and come back as invented
        // record failures while the run looked completed rather than cancelled.
        await using var context = _db.NewContext();
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SqlSequencingRunRepository(context)
                .SaveRunsAsync([SequencingFixtures.MiSeqRun()], cancelled.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SqlLibraryRepository(context)
                .SaveLibrariesAsync([SequencingFixtures.HyperCap()], cancelled.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => new SqlPredictiveMappingRepository(context)
                .SaveMappingsAsync([SequencingFixtures.Mapping("p0001", "2029/5678")], cancelled.Token));
    }
}
