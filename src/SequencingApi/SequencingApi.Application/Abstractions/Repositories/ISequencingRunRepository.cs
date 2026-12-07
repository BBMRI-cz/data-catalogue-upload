using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain.Runs;

namespace SequencingApi.Application.Abstractions.Repositories;

/// <summary>
/// Persistence port for the <see cref="SequencingRunAggregate"/> root - a run with its run-samples,
/// their analyses and quality metrics (implemented by the db layer).
/// </summary>
/// <remarks>
/// One aggregate root, one repository, named after the root — not after the service. Nothing reads
/// runs back as aggregates: <c>GET /sequencing</c> is a projection across aggregates, served by
/// <see cref="ISequencingReader"/>.
/// </remarks>
public interface ISequencingRunRepository
{
    /// <summary>
    /// Persist runs idempotently (delete-then-insert per run id, run-samples and all), in batches so
    /// one bad record cannot roll back the whole ingest. Returns one <see cref="RecordReadError"/> per
    /// run that failed to persist, its <see cref="RecordReadError.Reference"/> the run id, so the caller
    /// can report it rather than aborting.
    /// </summary>
    Task<IReadOnlyList<RecordReadError>> SaveRunsAsync(
        IReadOnlyList<SequencingRunAggregate> runs,
        CancellationToken cancellationToken);

    /// <summary>
    /// Remove every stored run and everything hanging off it.
    /// </summary>
    /// <remarks>
    /// The counterpart to a source that is read in full every time: saving alone only ever adds and
    /// replaces, so a run withdrawn from the source would otherwise be served for ever. Called once
    /// per ingest, after the read has succeeded — never on a read that failed, or a source briefly
    /// unreadable would empty the database.
    /// </remarks>
    Task DeleteAllRunsAsync(CancellationToken cancellationToken);
}
