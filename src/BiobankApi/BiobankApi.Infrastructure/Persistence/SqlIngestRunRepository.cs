using BiobankApi.Application.Abstractions.Repositories;
using BiobankApi.Application.Features.Ingest;
using BiobankApi.Infrastructure.Mapping;
using BiobankApi.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace BiobankApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IIngestRunRepository"/>.</summary>
internal sealed class SqlIngestRunRepository : IIngestRunRepository
{
    private readonly BiobankDbContext _context;
    private readonly TimeProvider _timeProvider;

    public SqlIngestRunRepository(BiobankDbContext context, TimeProvider timeProvider)
    {
        _context = context;
        _timeProvider = timeProvider;
    }

    public async Task StartAsync(string runId, CancellationToken cancellationToken)
    {
        _context.IngestRuns.Add(new IngestRunEntity { Id = runId, StartedAt = _timeProvider.GetUtcNow() });
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task FinishAsync(string runId, IngestExportsCommandResult result, CancellationToken cancellationToken)
    {
        var run = await FindStartedAsync(runId, cancellationToken);
        run.FinishedAt = _timeProvider.GetUtcNow();
        IngestRunMapper.ApplyResult(run, result);
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task FailAsync(string runId, string failure, CancellationToken cancellationToken)
    {
        var run = await FindStartedAsync(runId, cancellationToken);
        run.FinishedAt = _timeProvider.GetUtcNow();
        run.Failure = failure;
        await _context.SaveChangesAsync(cancellationToken);
    }

    public async Task<IngestRun?> GetLatestAsync(CancellationToken cancellationToken)
    {
        // ponytail: picked in memory because SQLite, the test engine, cannot ORDER BY a
        // DateTimeOffset. Only the ids and start times are read, never the errors, so this stays
        // cheap at one ingest a week; order in SQL (via a sortable column) if that ever changes.
        var starts = await _context.IngestRuns
            .AsNoTracking()
            .Select(run => new { run.Id, run.StartedAt })
            .ToListAsync(cancellationToken);
        return await ReadAsync(starts.MaxBy(run => run.StartedAt)?.Id, cancellationToken);
    }

    public async Task<IngestRun?> GetLatestWithGapsAsync(CancellationToken cancellationToken)
    {
        // Picked in memory too, for the same reason as GetLatestAsync.
        var finishes = await _context.IngestRuns
            .AsNoTracking()
            .Where(run => run.FinishedAt != null && run.Extraction != null)
            .Select(run => new { run.Id, run.FinishedAt })
            .ToListAsync(cancellationToken);
        return await ReadAsync(finishes.MaxBy(run => run.FinishedAt)?.Id, cancellationToken);
    }

    private async Task<IngestRun?> ReadAsync(string? runId, CancellationToken cancellationToken)
    {
        if (runId is null)
        {
            return null;
        }

        var entity = await _context.IngestRuns
            .AsNoTracking()
            .Include(run => run.Extraction).ThenInclude(extraction => extraction!.UndecidedColumns)
            .Include(run => run.Extraction).ThenInclude(extraction => extraction!.EmptyColumns)
            .AsSplitQuery()
            .SingleAsync(run => run.Id == runId, cancellationToken);
        return IngestRunMapper.ToRun(entity);
    }

    private async Task<IngestRunEntity> FindStartedAsync(string runId, CancellationToken cancellationToken) =>
        await _context.IngestRuns.FindAsync([runId], cancellationToken)
            ?? throw new InvalidOperationException($"Ingest run {runId} finished without being started.");
}
