namespace SequencingApi.Infrastructure.Persistence.Entities;

/// <summary>EF Core persistence row for the <c>library</c> table (the library aggregate root).</summary>
public class LibraryEntity
{
    public string LibraryId { get; set; } = default!;

    public string Name { get; set; } = default!;
    public string? Abbreviation { get; set; }
    public string? MatchText { get; set; }
    public DateOnly? AvailableFrom { get; set; }
    public DateOnly? AvailableTo { get; set; }

    /// <summary>The covered gene list, stored as a JSON column (as <c>patient.AccessionNumbers</c> is).</summary>
    public List<string> Genes { get; set; } = [];

    public int? InputAmount { get; set; }
    public string? LibraryPrepKit { get; set; }
    public bool? PcrFree { get; set; }
    public string? TargetEnrichmentKit { get; set; }
    public bool? UmiPresent { get; set; }
    public int? IntendedInsertSize { get; set; }
    public int? IntendedReadLength { get; set; }
}
