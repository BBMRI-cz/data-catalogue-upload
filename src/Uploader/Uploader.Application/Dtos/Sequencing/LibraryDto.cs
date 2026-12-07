namespace Uploader.Application.Dtos;

/// <summary>
/// The library a run-sample was prepared with: its preparation fields and the genes it was enriched
/// for, where a trailing star marks a fully covered gene.
/// </summary>
public sealed record LibraryDto
{
    public int? InputAmount { get; init; }
    public string? LibraryPrepKit { get; init; }
    public bool? PcrFree { get; init; }
    public string? TargetEnrichmentKit { get; init; }
    public bool? UmiPresent { get; init; }
    public int? IntendedInsertSize { get; init; }
    public int? IntendedReadLength { get; init; }
    public IReadOnlyList<string>? Genes { get; init; }
}
