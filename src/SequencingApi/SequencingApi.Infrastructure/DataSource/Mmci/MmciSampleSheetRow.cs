namespace SequencingApi.Infrastructure.DataSource.Mmci;

/// <summary>
/// One <c>[Data]</c> row of a sample sheet: a sample the run was set up to sequence.
/// </summary>
/// <remarks>
/// What the sheet <em>intended</em>, which is not the same as what the run produced — the folder tree
/// is the source of truth for that. The rows are kept only to reconcile the two: a sample the sheet
/// lists twice, or one it lists that has no folder, is reported.
/// </remarks>
/// <param name="SampleId">The pseudonymized predictive number, matching a <c>Samples/</c> folder name.</param>
internal sealed record MmciSampleSheetRow(string SampleId);
