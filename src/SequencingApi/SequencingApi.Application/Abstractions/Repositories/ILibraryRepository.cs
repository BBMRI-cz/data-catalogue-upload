using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain.Libraries;

namespace SequencingApi.Application.Abstractions.Repositories;

/// <summary>Persistence port for the <see cref="LibraryAggregate"/> root (implemented by the db layer).</summary>
public interface ILibraryRepository
{
    /// <summary>
    /// Persist libraries idempotently (delete-then-insert per library id). Returns one
    /// <see cref="RecordReadError"/> per library that failed to persist, so the caller can report it
    /// rather than aborting.
    /// </summary>
    Task<IReadOnlyList<RecordReadError>> SaveLibrariesAsync(
        IReadOnlyList<LibraryAggregate> libraries,
        CancellationToken cancellationToken);

    /// <summary>
    /// Remove every stored library. The library-side counterpart to
    /// <see cref="ISequencingRunRepository.DeleteAllRunsAsync"/>; see there for why it exists.
    /// </summary>
    Task DeleteAllLibrariesAsync(CancellationToken cancellationToken);
}
