using Microsoft.EntityFrameworkCore;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Application.Abstractions.Repositories;
using SequencingApi.Domain.PredictiveMappings;
using SequencingApi.Infrastructure.Mapping;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="IPredictiveMappingRepository"/>.</summary>
internal sealed class SqlPredictiveMappingRepository : IPredictiveMappingRepository
{
    // Entries saved per transaction; the mapping runs to thousands of entries.
    private const int BatchSize = 500;

    private readonly SequencingDbContext _context;

    public SqlPredictiveMappingRepository(SequencingDbContext context) => _context = context;

    public Task<IReadOnlyList<RecordReadError>> SaveMappingsAsync(
        IReadOnlyList<PredictiveMappingAggregate> mappings,
        CancellationToken cancellationToken) =>
        IsolatedSave.SaveAsync(
            _context,
            mappings,
            BatchSize,
            batch => SaveBatchAsync(batch, cancellationToken),
            mapping => mapping.PseudonymizedPredictiveNumber.Value);

    public async Task DeleteAllMappingsAsync(CancellationToken cancellationToken)
    {
        await _context.PredictiveMappings.ExecuteDeleteAsync(cancellationToken);
        _context.ChangeTracker.Clear();
    }

    private async Task SaveBatchAsync(IReadOnlyList<PredictiveMappingAggregate> batch, CancellationToken cancellationToken)
    {
        var ids = batch.Select(mapping => mapping.PseudonymizedPredictiveNumber.Value).ToList();
        await _context.PredictiveMappings
            .Where(mapping => ids.Contains(mapping.PseudonymizedPredictiveNumber))
            .ExecuteDeleteAsync(cancellationToken);

        _context.PredictiveMappings.AddRange(batch.Select(PredictiveMappingMapper.ToEntity));
        await _context.SaveChangesAsync(cancellationToken);
    }
}
