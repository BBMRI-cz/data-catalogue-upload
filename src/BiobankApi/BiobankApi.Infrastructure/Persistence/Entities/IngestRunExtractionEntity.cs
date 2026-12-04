namespace BiobankApi.Infrastructure.Persistence.Entities;

/// <summary>
/// EF row for the <c>ingest_run_extraction</c> table: the extraction file an engine ingest ran, and the
/// gap list it left. One row per engine ingest, keyed on the run. An ingest that ran no extraction file -
/// one that failed before the engine ran, or one recorded before the engine became the only reader - has
/// none, while an engine ingest that left no gaps still has its row.
/// </summary>
public sealed class IngestRunExtractionEntity
{
    public string IngestRunId { get; set; } = default!;

    /// <summary>The sha256 of the extraction file.</summary>
    public string FileHash { get; set; } = default!;

    /// <summary>The extraction file's <c>source</c>.</summary>
    public string Source { get; set; } = default!;

    /// <summary>The gap list's <c>undecided</c>, ordered by <see cref="ExtractionUndecidedColumnEntity.Position"/>.</summary>
    public List<ExtractionUndecidedColumnEntity> UndecidedColumns { get; set; } = [];

    /// <summary>The gap list's <c>found_nothing</c>, ordered by <see cref="ExtractionEmptyColumnEntity.Position"/>.</summary>
    public List<ExtractionEmptyColumnEntity> EmptyColumns { get; set; } = [];
}
