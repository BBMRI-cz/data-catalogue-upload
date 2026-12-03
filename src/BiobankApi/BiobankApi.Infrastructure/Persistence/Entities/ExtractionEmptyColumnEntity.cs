namespace BiobankApi.Infrastructure.Persistence.Entities;

/// <summary>
/// EF row for the <c>extraction_empty_column</c> table: one mapped line that found no value in any record of
/// its table during an engine ingest - an entry of the gap list's <c>found_nothing</c>.
/// </summary>
public sealed class ExtractionEmptyColumnEntity
{
    public long Id { get; set; }

    public string IngestRunId { get; set; } = default!;

    /// <summary>
    /// Zero-based position in <c>found_nothing</c>. Load-bearing: the list is in the target schema's order, and
    /// a database returns rows in no particular order.
    /// </summary>
    public int Position { get; set; }

    /// <summary>The column, as <c>table.column</c>.</summary>
    public string Column { get; set; } = default!;

    /// <summary>How many records the column's table read.</summary>
    public int Records { get; set; }

    /// <summary>How many of them left the column empty.</summary>
    public int Empty { get; set; }
}
