using Microsoft.EntityFrameworkCore;
using SequencingApi.Application.Abstractions.DataSource;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>
/// The save loop every repository shares: records are saved in batches, each its own transaction,
/// and a batch that fails is retried one record at a time, so one bad record cannot roll back the
/// ingest and is reported rather than fatal.
/// </summary>
internal static class IsolatedSave
{
    private const string SourceName = "persistence";

    /// <param name="saveBatch">Saves one batch, delete-then-insert on the batch's ids.</param>
    /// <param name="reference">What a failure is reported against - the record's id.</param>
    public static async Task<IReadOnlyList<RecordReadError>> SaveAsync<TRecord>(
        DbContext context,
        IReadOnlyList<TRecord> records,
        int batchSize,
        Func<IReadOnlyList<TRecord>, Task> saveBatch,
        Func<TRecord, string> reference)
    {
        var failures = new List<RecordReadError>();
        foreach (var batch in records.Chunk(batchSize))
        {
            try
            {
                await saveBatch(batch);
            }
            // Deliberately broad - whatever went wrong with one record must not abort the run - but
            // never cancellation: that is the caller stopping us, not a bad record, and swallowing
            // it would turn a cancelled run into a list of bogus per-record failures.
            catch (Exception batchException) when (batchException is not OperationCanceledException)
            {
                context.ChangeTracker.Clear();
                foreach (var record in batch)
                {
                    try
                    {
                        await saveBatch([record]);
                    }
                    catch (Exception exception) when (exception is not OperationCanceledException)
                    {
                        failures.Add(new RecordReadError(SourceName, reference(record), exception.Message));
                    }

                    context.ChangeTracker.Clear();
                }
            }

            context.ChangeTracker.Clear();
        }

        return failures;
    }
}
