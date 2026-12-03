namespace BiobankApi.Infrastructure.Persistence.Entities;

/// <summary>
/// EF row for the <c>extraction_undecided_column</c> table: one target schema column an engine ingest's
/// extraction file has no line for - an entry of the gap list's <c>undecided</c>.
/// </summary>
public sealed class ExtractionUndecidedColumnEntity
{
    public long Id { get; set; }

    public string IngestRunId { get; set; } = default!;

    /// <summary>
    /// Zero-based position in <c>undecided</c>. Load-bearing: the list is in the target schema's order, and a
    /// database returns rows in no particular order.
    /// </summary>
    public int Position { get; set; }

    /// <summary>The column, as <c>table.column</c>.</summary>
    public string Column { get; set; } = default!;
}
