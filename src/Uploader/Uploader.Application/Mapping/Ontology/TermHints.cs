namespace Uploader.Application.Mapping;

/// <summary>
/// What helps a person map a value without being part of its key: today the biobank API's English
/// meaning of a material code (<c>Malignant tumour (RNAlater)</c>), for whoever maps it without the
/// biobank's code book to hand. Nothing is ever looked up by a hint, so hints ride beside an
/// <see cref="UnmappedValue"/>'s <see cref="UnmappedKey"/> and never in it - a reworded label is the
/// same value with a new hint, and a hint can be added without touching any key.
/// </summary>
public sealed record TermHints
{
    public static TermHints Empty { get; } = new();

    /// <summary>The biobank API's label for a material code, or null for a code it does not know.</summary>
    public string? Label { get; private init; }

    /// <summary>The hints for a biobank material code.</summary>
    public static TermHints Material(string? label) => new() { Label = label };

    /// <summary>For a log line: nothing when there are no hints, the ones that are set otherwise.</summary>
    public override string ToString() => this == Empty ? string.Empty : $"label: {Label}";
}
