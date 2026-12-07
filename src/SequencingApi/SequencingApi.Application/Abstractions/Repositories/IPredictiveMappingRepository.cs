using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Domain.PredictiveMappings;

namespace SequencingApi.Application.Abstractions.Repositories;

/// <summary>
/// Persistence port for the <see cref="PredictiveMappingAggregate"/> root - the pseudonymizer's
/// mapping, one entry per row (implemented by the db layer).
/// </summary>
public interface IPredictiveMappingRepository
{
    /// <summary>
    /// Persist mapping entries idempotently (delete-then-insert per pseudonym), in batches so one bad
    /// entry cannot roll back the whole ingest. Returns one <see cref="RecordReadError"/> per entry that
    /// failed to persist, so the caller can report it rather than aborting.
    /// </summary>
    Task<IReadOnlyList<RecordReadError>> SaveMappingsAsync(
        IReadOnlyList<PredictiveMappingAggregate> mappings,
        CancellationToken cancellationToken);

    /// <summary>
    /// Remove every stored mapping entry. The mapping-side counterpart to
    /// <see cref="ISequencingRunRepository.DeleteAllRunsAsync"/>; see there for why it exists.
    /// </summary>
    Task DeleteAllMappingsAsync(CancellationToken cancellationToken);
}
