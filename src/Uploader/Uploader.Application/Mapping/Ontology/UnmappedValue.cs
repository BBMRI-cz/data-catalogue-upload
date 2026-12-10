namespace Uploader.Application.Mapping;

/// <summary>
/// A source value the resolver could not fill its field from - neither a live term nor answered with
/// one by the mapping file or a code rule: its <see cref="Key"/>, and the <see cref="Hints"/> that
/// ride beside the key and are never part of it. It carries no identifier and no record.
/// </summary>
public sealed record UnmappedValue(UnmappedKey Key, TermHints Hints);
