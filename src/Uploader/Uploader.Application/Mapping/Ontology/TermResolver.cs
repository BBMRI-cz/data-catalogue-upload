using Uploader.Application.Abstractions;

namespace Uploader.Application.Mapping;

/// <summary>
/// The one place a source value becomes an ontology term. It runs while a payload is built, so before
/// the payload's fingerprint: a mapping that starts answering changes the row, the row's fingerprint
/// and therefore what the next run re-sends. Resolving after the fingerprint - leaving it to the
/// gateway's term check - fingerprinted a value the catalogue never received.
/// <para>
/// For each value, in order:
/// </para>
/// <list type="number">
/// <item>A value that is already an exact term of the field's live list is used as is.</item>
/// <item>Otherwise the mapping file is asked. A term it answers is used only if it is itself live, and
/// the value is unmapped otherwise; a "no term" answer leaves the field out on purpose.</item>
/// <item>Otherwise the <see cref="CodeRules"/> are asked - the ICD-10 dot and the gene star - with
/// the same two checks, so a file entry overrides a rule.</item>
/// <item>Anything else leaves the field out and records the value as unmapped.</item>
/// </list>
/// <para>
/// Built once per run from that run's term lists and mapping file, so it does no I/O. See
/// <c>docs/ontology-mapping.md</c>.
/// </para>
/// </summary>
public sealed class TermResolver
{
    private readonly TermLists _terms;
    private readonly MappingFile _mapping;

    public TermResolver(TermLists terms, MappingFile mapping)
    {
        _terms = terms;
        _mapping = mapping;
    }

    /// <summary>
    /// The term <paramref name="value"/> stands for in <paramref name="field"/>, or null to leave the
    /// field out. A value the source did not fill is simply absent, not unmapped.
    /// </summary>
    public string? Resolve(OntologyField field, string? value, ICollection<UnmappedValue> misses) =>
        Resolve(field, value, TermContext.Empty, TermHints.Empty, misses);

    /// <summary>
    /// <see cref="Resolve(OntologyField, string?, ICollection{UnmappedValue})"/> for a value whose
    /// meaning depends on where it came from: the mapping file is asked about the value in
    /// <paramref name="context"/>, and a miss is recorded with it. A value that is already a live term
    /// is used as is whatever its context. <paramref name="hints"/> are never looked up; they only
    /// ride beside a miss, for whoever maps it.
    /// </summary>
    public string? Resolve(
        OntologyField field,
        string? value,
        TermContext context,
        TermHints hints,
        ICollection<UnmappedValue> misses)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (_terms.Contains(field, value))
        {
            return value;
        }

        var answer = Answer(field, value, context);
        if (answer.Outcome == MappingOutcome.NoTerm)
        {
            return null;
        }

        if (answer is { Outcome: MappingOutcome.Term, Term: { } term } && _terms.Contains(field, term))
        {
            return term;
        }

        misses.Add(new UnmappedValue(new UnmappedKey(field, value, context), hints));
        return null;
    }

    /// <summary>
    /// An array field, resolved element by element and then de-duplicated and ordered, so two
    /// spellings of one term are one entry and the row's fingerprint does not follow the source's
    /// order. Nothing resolved is an empty list.
    /// <para>
    /// The array is one row, so a value it holds twice - two samples with one diagnosis, two files
    /// with one role - is resolved once and, when it misses, recorded once: the unmapped list counts
    /// the rows that hold a value, not its repeats.
    /// </para>
    /// </summary>
    public IReadOnlyList<string> ResolveAll(
        OntologyField field,
        IEnumerable<string?> values,
        ICollection<UnmappedValue> misses) =>
    [
        .. values
            .Distinct(StringComparer.Ordinal)
            .Select(value => Resolve(field, value, misses))
            .OfType<string>()
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>
    /// Why a miss missed, for its warning: the mapping file or a code rule answered a term the live
    /// list does not have, or neither had an answer - so whoever reads it knows whether to fix an
    /// entry or add one. Asked once per distinct miss, by the key alone, as the value was looked up
    /// when it missed.
    /// </summary>
    public string Explain(UnmappedKey key)
    {
        if (_mapping.Lookup(key.Field, key.Value, key.Context) is { Outcome: MappingOutcome.Term, Term: { } term })
        {
            return $"the mapping file answers '{term}', which is not a live term";
        }

        return CodeRules.Lookup(key.Field, key.Value) is { Outcome: MappingOutcome.Term, Term: { } computed }
            ? $"a code rule answers '{computed}', which is not a live term"
            : "it is not a live term and neither the mapping file nor a code rule has an answer for it";
    }

    /// <summary>The mapping file's answer, or the code rules' when the file has none.</summary>
    private MappingAnswer Answer(OntologyField field, string value, TermContext context)
    {
        var answer = _mapping.Lookup(field, value, context);
        return answer.Outcome == MappingOutcome.NotFound ? CodeRules.Lookup(field, value) : answer;
    }
}
