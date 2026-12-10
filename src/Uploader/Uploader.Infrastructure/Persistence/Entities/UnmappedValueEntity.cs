namespace Uploader.Infrastructure.Persistence.Entities;

/// <summary>
/// EF row for the <c>unmapped_value</c> table: one value on the unmapped list, keyed on its field, its
/// value and its context. It holds no identifier and no record, only what a mapping-file entry would be
/// keyed on, the hints beside that key and how many catalogue rows held it.
/// </summary>
public sealed class UnmappedValueEntity
{
    /// <summary>The catalogue table and column, <c>Material.materialType</c>.</summary>
    public string Field { get; set; } = default!;

    /// <summary>The value exactly as the source served it.</summary>
    public string Value { get; set; } = default!;

    /// <summary>
    /// The context it was looked up in, as JSON holding the keys that are set - <c>{}</c> for none,
    /// <c>{"sampleType":"tissue"}</c> for a material code. It is part of the key and only ever read
    /// back whole, so it is one column rather than one per key.
    /// </summary>
    public string Context { get; set; } = default!;

    /// <summary>
    /// The biobank API's label for a material code, null when it knows none or the field has no
    /// code - a hint, not part of the key, so a reworded label updates this row rather than adding one.
    /// </summary>
    public string? Label { get; set; }

    /// <summary>Catalogue rows that held the value in <see cref="LastRunId"/>.</summary>
    public int Count { get; set; }

    public DateTimeOffset FirstSeenAt { get; set; }

    /// <summary>The run that last met the value, and whose count <see cref="Count"/> is.</summary>
    public string LastRunId { get; set; } = default!;
}
