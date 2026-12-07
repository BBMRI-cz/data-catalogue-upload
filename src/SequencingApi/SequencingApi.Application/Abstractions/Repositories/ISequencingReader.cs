namespace SequencingApi.Application.Abstractions.Repositories;

/// <summary>
/// Read-model port behind <c>GET /sequencing</c>: everything held for one real predictive number. A
/// <c>Reader</c>, not a <c>Repository</c>: it projects across the mapping, run and library aggregates
/// in SQL and never returns aggregates, so it deliberately does not go through the mappers.
/// </summary>
public interface ISequencingReader
{
    /// <summary>
    /// The run-samples of every pseudonym the mapping gives <paramref name="predictiveNumber"/>,
    /// grouped by pseudonym, each with its run, its linked library and its analysis. Empty when the
    /// number is unknown, blank, or maps only to pseudonyms with no run-sample.
    /// </summary>
    /// <remarks>
    /// The number is found by its normalized form, so any written form of it matches (the biobank's
    /// <c>2029/5678</c> finds a sample sheet's <c>2029_5678_DNA</c>); a number with no recognisable
    /// form has to match verbatim. A run-sample with no mapping entry is never reached.
    /// </remarks>
    Task<IReadOnlyList<SequencedSample>> GetByPredictiveNumberAsync(
        string predictiveNumber,
        CancellationToken cancellationToken);
}
