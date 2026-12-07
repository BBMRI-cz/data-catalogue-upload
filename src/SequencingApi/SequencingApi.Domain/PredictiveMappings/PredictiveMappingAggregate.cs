using ErrorOr;
using SequencingApi.Domain.Common;

namespace SequencingApi.Domain.PredictiveMappings;

/// <summary>
/// One entry of the pseudonymizer's mapping: a <see cref="PseudonymizedPredictiveNumber"/> and the
/// real predictive number it replaced, stored as read.
/// </summary>
/// <remarks>
/// The only route from a run-sample to the real predictive number - the one the patient API serves as
/// a sample's <c>predictive_number</c>, and therefore the only thing that lets the two services be
/// joined. Run-samples point to their entry by the pseudonym, with no foreign key: an entry with no
/// sample folder is still stored, and a sample folder with no entry is stored but never found by a
/// lookup.
/// <para>
/// The sequencing service holds no patient or clinical data; the predictive number is only a pointer
/// into the patient API.
/// </para>
/// </remarks>
public sealed class PredictiveMappingAggregate : AggregateRoot<PseudonymizedPredictiveNumber>
{
    // Private, so Create is the only way to make one: nothing reads one back from storage, because
    // the readers project rows straight into the Application's read models.
    private PredictiveMappingAggregate()
    {
    }

    /// <summary>The pseudonym - the same value as the entity id, named for what it is.</summary>
    public PseudonymizedPredictiveNumber PseudonymizedPredictiveNumber => Id;

    /// <summary>The real predictive number, as the mapping writes it.</summary>
    public required string PredictiveNumber { get; init; }

    /// <summary>
    /// <see cref="PredictiveNumber"/> in its canonical <c>year-number</c> form, or null when it has no
    /// recognisable one. The number is written differently by every party that handles it - the
    /// biobank as <c>2029/5678</c>, a NextSeq sample sheet as <c>2029_5678_DNA</c>, an older MiSeq one
    /// as <c>5678-29</c> - so this, not the raw text, is what a lookup has to compare.
    /// </summary>
    public string? NormalizedPredictiveNumber => Normalize.PredictiveNumber(PredictiveNumber);

    public static ErrorOr<PredictiveMappingAggregate> Create(
        string pseudonymizedPredictiveNumber,
        string predictiveNumber)
    {
        // Trimmed but not case-folded: the pseudonym is opaque, and another facility's may be
        // case-significant.
        if (Normalize.Text(pseudonymizedPredictiveNumber) is not { } cleanPseudonym)
        {
            return Error.Validation(
                "PredictiveMapping.PseudonymizedPredictiveNumber",
                "pseudonymized_predictive_number must not be empty");
        }

        if (Normalize.Text(predictiveNumber) is not { } cleanPredictiveNumber)
        {
            return Error.Validation(
                "PredictiveMapping.PredictiveNumber",
                $"predictive_number must not be empty for {cleanPseudonym}");
        }

        return new PredictiveMappingAggregate
        {
            Id = new PseudonymizedPredictiveNumber(cleanPseudonym),
            PredictiveNumber = cleanPredictiveNumber,
        };
    }
}
