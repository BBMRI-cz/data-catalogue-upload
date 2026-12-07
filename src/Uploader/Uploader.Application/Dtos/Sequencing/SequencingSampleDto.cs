namespace Uploader.Application.Dtos;

/// <summary>
/// One sequenced sample: the run-samples of one pseudonymized predictive number. A predictive number is
/// not unique, so several may come back.
/// </summary>
public sealed record SequencingSampleDto
{
    /// <summary>The sample folder's name (<c>mmci_predictive_&lt;uuid&gt;</c>); a pseudonym, never the real number.</summary>
    public string? PseudonymizedPredictiveNumber { get; init; }

    public IReadOnlyList<RunSampleDto>? RunSamples { get; init; }
}
