using Microsoft.EntityFrameworkCore;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Application.Abstractions.Repositories;
using SequencingApi.Domain.Runs;
using SequencingApi.Infrastructure.Mapping;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="ISequencingRunRepository"/>.</summary>
internal sealed class SqlSequencingRunRepository : ISequencingRunRepository
{
    // Runs saved per transaction. Each carries a dozen or so run-samples, so this is several hundred
    // rows; larger = fewer round-trips, more memory held by the change tracker before each Clear().
    private const int BatchSize = 50;

    private readonly SequencingDbContext _context;

    public SqlSequencingRunRepository(SequencingDbContext context) => _context = context;

    public Task<IReadOnlyList<RecordReadError>> SaveRunsAsync(
        IReadOnlyList<SequencingRunAggregate> runs,
        CancellationToken cancellationToken) =>
        IsolatedSave.SaveAsync(
            _context,
            runs,
            BatchSize,
            batch => SaveBatchAsync(batch, cancellationToken),
            run => run.Id.Value);

    /// <summary>Clear the whole run aggregate — every table it owns, children first.</summary>
    /// <remarks>
    /// Explicit per table rather than leaning on the cascade: the delete is issued in SQL without
    /// loading anything, so what runs is whatever the database enforces, and the cascade is a
    /// PostgreSQL behaviour the suite's SQLite need not share.
    /// </remarks>
    public async Task DeleteAllRunsAsync(CancellationToken cancellationToken)
    {
        await _context.QualityMetrics.ExecuteDeleteAsync(cancellationToken);
        await _context.Analyses.ExecuteDeleteAsync(cancellationToken);
        await _context.RunSamples.ExecuteDeleteAsync(cancellationToken);
        await _context.SequencingRuns.ExecuteDeleteAsync(cancellationToken);
        _context.ChangeTracker.Clear();
    }

    // Delete-then-insert per run, run-samples and all, so a re-save never leaves stale or duplicate
    // children behind.
    private async Task SaveBatchAsync(IReadOnlyList<SequencingRunAggregate> batch, CancellationToken cancellationToken)
    {
        var ids = batch.Select(run => run.Id.Value).ToList();
        await _context.QualityMetrics.Where(quality => ids.Contains(quality.RunId)).ExecuteDeleteAsync(cancellationToken);
        await _context.Analyses.Where(analysis => ids.Contains(analysis.RunId)).ExecuteDeleteAsync(cancellationToken);
        await _context.RunSamples.Where(runSample => ids.Contains(runSample.RunId)).ExecuteDeleteAsync(cancellationToken);
        await _context.SequencingRuns.Where(run => ids.Contains(run.RunId)).ExecuteDeleteAsync(cancellationToken);

        _context.SequencingRuns.AddRange(batch.Select(SequencingRunMapper.ToEntity));
        await _context.SaveChangesAsync(cancellationToken);
    }
}
