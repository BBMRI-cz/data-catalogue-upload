using Uploader.Application.Mapping;

namespace Uploader.Application.Abstractions;

/// <summary>
/// The unmapped list: every value the term resolver could not fill its field from, as the latest runs
/// left it, for the ontology-mapping student to propose mappings for. Like <c>sync_run</c> it is a log
/// each run writes rather than an aggregate, which is why it keeps the <c>Repository</c> name.
/// <para>
/// A value is keyed on its <see cref="UnmappedKey"/> - field, value and whole context, the mapping
/// table's own key - and carries its hints beside the key and the number of catalogue rows that held
/// it in the run that last met it. Hints are not part of the key: a value met again with other hints
/// keeps its one entry and takes the new hints. Nothing in it names a patient, a sample or a record.
/// </para>
/// </summary>
public interface IUnmappedValueRepository
{
    /// <summary>
    /// Makes the list this run's misses and nothing else, for a run that heard from every source: a
    /// value the run did not meet has left the sources and drops off, and one still present keeps the
    /// moment it was first seen.
    /// </summary>
    /// <param name="misses">Each distinct miss by its key, with what the run met of it.</param>
    Task ReplaceAsync(
        string runId,
        IReadOnlyDictionary<UnmappedKey, UnmappedTally> misses,
        CancellationToken cancellationToken);

    /// <summary>
    /// Adds this run's new misses and updates the count of those already listed, removing nothing, for
    /// a run a source did not answer: the values it would have served are hidden, not gone.
    /// </summary>
    /// <param name="misses">Each distinct miss by its key, with what the run met of it.</param>
    Task MergeAsync(
        string runId,
        IReadOnlyDictionary<UnmappedKey, UnmappedTally> misses,
        CancellationToken cancellationToken);

    /// <summary>The whole list, in no particular order.</summary>
    Task<IReadOnlyList<UnmappedListEntry>> GetAllAsync(CancellationToken cancellationToken);
}

/// <summary>
/// What one run met of an unmapped value: the hints it came with - the first row's, when rows
/// disagree - and the number of catalogue rows that held it.
/// </summary>
public sealed record UnmappedTally(TermHints Hints, int Rows);

/// <summary>
/// One value on the unmapped list as <see cref="IUnmappedValueRepository"/> reads it back: its key, the
/// hints the run that last met it carried, the number of catalogue rows that held it in that run, and
/// when a run first did.
/// </summary>
public sealed record UnmappedListEntry(UnmappedKey Key, TermHints Hints, int Count, DateTimeOffset FirstSeenAt);
