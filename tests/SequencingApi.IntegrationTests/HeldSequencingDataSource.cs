using ErrorOr;
using SequencingApi.Application.Abstractions.DataSource;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// A data source that answers with ready-made aggregates — nothing at all unless a test gives it
/// some — and whose answer a test can hold back, so an ingest stays in progress for exactly as long
/// as the test needs it to.
/// </summary>
/// <remarks>
/// This is how the HTTP tests feed the host: the ingest stores exactly <see cref="Records"/>, so what
/// is served afterwards can be checked against aggregates the test built itself, without the MMCI
/// reader in between.
/// </remarks>
internal sealed class HeldSequencingDataSource : ISequencingDataSource
{
    private readonly ManualResetEventSlim _released;
    private readonly TaskCompletionSource _reading = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _reads;

    public HeldSequencingDataSource(bool held = false, RecordReadResult? records = null)
    {
        _released = new ManualResetEventSlim(initialState: !held);
        Records = records ?? new RecordReadResult([], [], [], []);
    }

    public string Name => "held";

    /// <summary>What the next ingest reads; a test changes it to change the source between ingests.</summary>
    public RecordReadResult Records { get; set; }

    /// <summary>How many times an ingest read the source.</summary>
    public int Reads => _reads;

    /// <summary>Completes once an ingest starts reading - by then its run is recorded as started.</summary>
    public Task Reading => _reading.Task;

    public void Release() => _released.Set();

    public ErrorOr<RecordReadResult> ReadRecords(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _reads);
        _reading.TrySetResult();
        _released.Wait(TimeSpan.FromSeconds(30), cancellationToken);
        return Records;
    }
}
