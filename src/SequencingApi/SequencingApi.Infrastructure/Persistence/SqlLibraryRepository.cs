using Microsoft.EntityFrameworkCore;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Application.Abstractions.Repositories;
using SequencingApi.Domain.Libraries;
using SequencingApi.Infrastructure.Mapping;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>EF Core implementation of <see cref="ILibraryRepository"/>.</summary>
internal sealed class SqlLibraryRepository : ILibraryRepository
{
    // A facility has a few dozen libraries, so one batch is normally the whole table.
    private const int BatchSize = 500;

    private readonly SequencingDbContext _context;

    public SqlLibraryRepository(SequencingDbContext context) => _context = context;

    public Task<IReadOnlyList<RecordReadError>> SaveLibrariesAsync(
        IReadOnlyList<LibraryAggregate> libraries,
        CancellationToken cancellationToken) =>
        IsolatedSave.SaveAsync(
            _context,
            libraries,
            BatchSize,
            batch => SaveBatchAsync(batch, cancellationToken),
            library => library.Id.Value);

    public async Task DeleteAllLibrariesAsync(CancellationToken cancellationToken)
    {
        await _context.Libraries.ExecuteDeleteAsync(cancellationToken);
        _context.ChangeTracker.Clear();
    }

    private async Task SaveBatchAsync(IReadOnlyList<LibraryAggregate> batch, CancellationToken cancellationToken)
    {
        var ids = batch.Select(library => library.Id.Value).ToList();
        await _context.Libraries.Where(library => ids.Contains(library.LibraryId)).ExecuteDeleteAsync(cancellationToken);

        _context.Libraries.AddRange(batch.Select(LibraryMapper.ToEntity));
        await _context.SaveChangesAsync(cancellationToken);
    }
}
