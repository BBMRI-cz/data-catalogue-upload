using System.Collections.Frozen;
using Uploader.Application.Abstractions;

namespace Uploader.Application.Mapping;

/// <summary>
/// The mapping file as a run loaded it: which file it is - its <see cref="Source"/> and the
/// <see cref="Sha256"/> of its bytes, which the run log records - and its entries, answering a lookup
/// by field, value and context with a term, "no term" or not found.
/// <para>
/// The uploader's code decides each field's key; the file only supplies the answers. A served value is
/// trimmed of surrounding whitespace and then compared exactly, case and all, so the value an entry
/// lists is the value the source serves, as the unmapped list shows it. Nothing matches by wildcard:
/// a value no entry lists is not found. A term answer must still be a live term of the field's list,
/// which the resolver checks.
/// </para>
/// <para>
/// Built by <c>MappingFileParser</c>, which has already refused a value listed twice under one field
/// and context with the path to each; a test builds one from its entries directly.
/// </para>
/// </summary>
public sealed class MappingFile
{
    private readonly FrozenDictionary<(OntologyField Field, TermContext Context, string Value), MappingAnswer> _answers;

    /// <summary>The file's <c>source</c>: whose values it maps, such as <c>mmci</c>.</summary>
    public string Source { get; }

    /// <summary>The sha256 of the file's bytes, as lowercase hex: which mappings a run published with.</summary>
    public string Sha256 { get; }

    /// <exception cref="InvalidOperationException">Two entries list one value under one field and context.</exception>
    public MappingFile(string source, string sha256, IEnumerable<MappingFileEntry> entries)
    {
        Source = source;
        Sha256 = sha256;

        var answers = new Dictionary<(OntologyField, TermContext, string), MappingAnswer>();
        foreach (var entry in entries)
        {
            foreach (var value in entry.Values)
            {
                if (!answers.TryAdd((entry.Field, entry.Context, value), entry.Answer))
                {
                    throw new InvalidOperationException(
                        $"The mapping file lists '{value}' twice under {entry.Field} ({entry.Context}).");
                }
            }
        }

        _answers = answers.ToFrozenDictionary();
    }

    /// <summary>What the file says <paramref name="value"/> means in <paramref name="field"/>, in <paramref name="context"/>.</summary>
    public MappingAnswer Lookup(OntologyField field, string value, TermContext context) =>
        _answers.TryGetValue((field, context, value.Trim()), out var answer) ? answer : MappingAnswer.NotFound;
}

/// <summary>
/// One entry of the mapping file: the <see cref="Values"/> it decides on, under its field and its
/// context - the sample type, for a material-code field - and the one <see cref="Answer"/> they share,
/// a term or "no term". The entry's <c>about</c> explains the decision to a reviewer and is never read,
/// so it is not here.
/// </summary>
public sealed record MappingFileEntry(
    OntologyField Field,
    TermContext Context,
    IReadOnlyList<string> Values,
    MappingAnswer Answer);
