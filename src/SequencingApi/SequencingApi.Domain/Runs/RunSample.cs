using ErrorOr;
using SequencingApi.Domain.Common;

namespace SequencingApi.Domain.Runs;

/// <summary>
/// One sample as it was sequenced in one run: the sample folder a run holds, the library it was
/// prepared with, and the analysis of its reads where one exists.
/// </summary>
/// <remarks>
/// Identified within its run by its <see cref="Common.PseudonymizedPredictiveNumber"/> - the sample
/// folder's name - so the same folder cannot be stored twice in one run. A sample sequenced in several
/// runs is several run-samples carrying the same pseudonym; nothing groups them but that value.
/// <para>
/// That identity is <em>local to the owning run</em>: entity equality compares type and id only, so
/// the same sample's run-samples in two runs compare equal. That is correct inside the aggregate
/// boundary and wrong outside it.
/// </para>
/// <para>
/// The pseudonym and the library are references to other aggregates
/// (<see cref="PredictiveMappings.PredictiveMappingAggregate"/>, <see cref="Libraries.LibraryAggregate"/>)
/// by id only, so a run-sample with no mapping entry, or whose library is not stored, is still stored.
/// </para>
/// </remarks>
public sealed class RunSample : Entity<PseudonymizedPredictiveNumber>
{
    // Private, so Create is the only way to make one: nothing reads one back from storage, because
    // the readers project rows straight into the Application's read models.
    private RunSample()
    {
    }

    /// <summary>The sample folder's name - the same value as the entity id, named for what it is.</summary>
    public PseudonymizedPredictiveNumber PseudonymizedPredictiveNumber => Id;

    /// <summary>
    /// Whatever the source wrote about this run-sample's library, for a facility's matcher to search:
    /// at MMCI the whole analysis parameters file. Unbounded text; null when the source wrote nothing.
    /// </summary>
    public string? LibraryClue { get; init; }

    /// <summary>
    /// The library this run-sample was prepared with, as the facility's matcher decided during ingest.
    /// Null when nothing matched - an ordinary state, not an error.
    /// </summary>
    public LibraryId? LibraryId { get; init; }

    /// <summary>
    /// The analysis of these reads, or null for the sources that stop at raw reads and analyse
    /// elsewhere, which is a large share of the corpus.
    /// </summary>
    public Analysis? Analysis { get; init; }

    public static ErrorOr<RunSample> Create(
        string pseudonymizedPredictiveNumber,
        string? libraryClue = null,
        LibraryId? libraryId = null,
        Analysis? analysis = null)
    {
        // Trimmed but not case-folded: the pseudonym is opaque, and another facility's may be
        // case-significant.
        if (Normalize.Text(pseudonymizedPredictiveNumber) is not { } cleanPseudonym)
        {
            return Error.Validation(
                "RunSample.PseudonymizedPredictiveNumber",
                "pseudonymized_predictive_number must not be empty");
        }

        return new RunSample
        {
            Id = new PseudonymizedPredictiveNumber(cleanPseudonym),

            // Kept as written, not trimmed: it is text for a matcher to search, and only "nothing at
            // all" is worth folding into an absent value.
            LibraryClue = string.IsNullOrWhiteSpace(libraryClue) ? null : libraryClue,
            LibraryId = libraryId,
            Analysis = analysis,
        };
    }
}
