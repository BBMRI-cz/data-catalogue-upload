using ErrorOr;
using Uploader.Application.Mapping;

namespace Uploader.Application.Abstractions;

/// <summary>
/// Where a run gets the mapping file - the reviewed answers that translate a source value into an
/// ontology term. A run loads it once, before its first patient, and every lookup after that is in
/// memory.
/// <para>
/// Its one implementation, <c>MappingFileOnDisk</c>, reads <c>mapping-files/mmci.json</c> from the
/// uploader's checkout, fresh at every sync, so a merged change reaches the catalogue with a
/// <c>git pull</c>. The approval tool will supply the approved file through another implementation;
/// see <c>docs/ontology-mapping.md</c>.
/// </para>
/// </summary>
public interface IMappingFileProvider
{
    /// <summary>
    /// The mapping file as it stands now, or every reason it cannot be had - which ends the run before
    /// its first patient.
    /// </summary>
    Task<ErrorOr<MappingFile>> LoadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// What a value is looked up with besides its field: one source value can stand for different terms
/// in different settings, so the lookup key is the field, the value and its whole context - exactly
/// what a mapping-file entry is keyed on. A biobank material code (<c>2</c>, <c>PS</c>) means one
/// thing on a tissue sample and another on a serum one, so the four material-code fields carry
/// <see cref="Material"/>; every other field carries <see cref="Empty"/>.
/// <para>
/// It holds the key and nothing else. What only helps a person map the value - the biobank's label
/// for a code - is a <see cref="Mapping.TermHints"/>, which rides beside an unmapped value and is
/// never looked up.
/// </para>
/// </summary>
public sealed record TermContext
{
    public static TermContext Empty { get; } = new();

    /// <summary>The biobank's sample type (<c>tissue</c>, <c>serum</c>, <c>genome</c>), which says which code list the code is from.</summary>
    public string? SampleType { get; private init; }

    /// <summary>The context of a biobank material code.</summary>
    public static TermContext Material(string? sampleType) => new() { SampleType = sampleType };

    /// <summary>For a log line: nothing for an empty context, the keys that are set otherwise.</summary>
    public override string ToString() => this == Empty ? string.Empty : $"sampleType: {SampleType}";
}

/// <summary>The three things a mapping can say about a value.</summary>
public enum MappingOutcome
{
    /// <summary>Nobody has decided what the value means, so it goes on the unmapped list.</summary>
    NotFound,

    /// <summary>Decided: the value has no term on purpose, and the field is left out.</summary>
    NoTerm,

    /// <summary>The value means <see cref="MappingAnswer.Term"/>.</summary>
    Term,
}

/// <summary>
/// One answer from the mapping file or a code rule. "No term" and not found both leave the field out
/// of the row, but only not found records the value as unmapped - so a deliberate empty is told apart
/// from a value nobody has looked at.
/// </summary>
public sealed record MappingAnswer
{
    private MappingAnswer(MappingOutcome outcome, string? term)
    {
        Outcome = outcome;
        Term = term;
    }

    public static MappingAnswer NotFound { get; } = new(MappingOutcome.NotFound, null);

    public static MappingAnswer NoTerm { get; } = new(MappingOutcome.NoTerm, null);

    public MappingOutcome Outcome { get; }

    /// <summary>The term, when <see cref="Outcome"/> is <see cref="MappingOutcome.Term"/>; null otherwise.</summary>
    public string? Term { get; }

    public static MappingAnswer Mapped(string term) => new(MappingOutcome.Term, term);
}
