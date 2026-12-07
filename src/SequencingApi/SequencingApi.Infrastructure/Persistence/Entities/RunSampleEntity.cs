namespace SequencingApi.Infrastructure.Persistence.Entities;

/// <summary>
/// EF Core persistence row for the <c>run_sample</c> table: one sample folder in one run, keyed on
/// (<see cref="RunId"/>, <see cref="PseudonymizedPredictiveNumber"/>).
/// </summary>
public class RunSampleEntity
{
    /// <summary>The owning run - a foreign key, since the run-sample is part of the run's aggregate.</summary>
    public string RunId { get; set; } = default!;

    /// <summary>
    /// The sample folder's name. Indexed but deliberately <b>not</b> a foreign key to
    /// <c>predictive_mapping</c>: mapping entries are their own aggregate, and a folder with no entry
    /// is still stored.
    /// </summary>
    public string PseudonymizedPredictiveNumber { get; set; } = default!;

    /// <summary>Whatever the source wrote about the library, for the matcher; unbounded text.</summary>
    public string? LibraryClue { get; set; }

    /// <summary>
    /// The matched library. Indexed but not a foreign key, for the same reason - libraries are their
    /// own aggregate, saved independently. Null when nothing matched, which is common.
    /// </summary>
    public string? LibraryId { get; set; }

    /// <summary>The run-sample's analysis; null when it has none.</summary>
    public AnalysisEntity? Analysis { get; set; }
}
