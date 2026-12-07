namespace SequencingApi.Application.Abstractions.Repositories;

/// <summary>
/// Totals across everything ingested — the corpus-wide answer to "what do we have?".
/// </summary>
/// <remarks>
/// Every field is computed by aggregating the tables on demand; nothing here is denormalized into a
/// counter column. At this corpus size (thousands of run-samples, hundreds of runs) the grouping costs
/// far less than keeping derived columns honest would.
/// <para>
/// A "sample" here is a pseudonymized predictive number among the run-samples: there is no sample
/// table, and a sample sequenced in several runs is several run-samples carrying the same pseudonym.
/// </para>
/// <para>
/// Notably absent is the data report's "blocked, and by which reason" breakdown: it needs an upload
/// state and a blocking reason per sample, and the domain deliberately models neither. Adding them
/// is a domain change, not a persistence one.
/// </para>
/// </remarks>
/// <param name="SampleCount">Distinct pseudonymized predictive numbers among the run-samples.</param>
/// <param name="SamplesWithAnalysis">Samples where at least one run-sample was analysed, not just sequenced.</param>
/// <param name="ResequencedSampleCount">Samples sequenced in more than one run (a data-quality signal).</param>
/// <param name="RunSampleCount">Sequencing events — samples counted once per run they appear in.</param>
/// <param name="RunCount">Distinct runs known.</param>
/// <param name="LibraryCount">Libraries known.</param>
/// <param name="SamplesWithUnresolvedLibrary">Samples where no run-sample was linked to a library (a library-match failure).</param>
/// <param name="MappingEntryCount">Entries in the pseudonymizer's mapping, whether or not a sample folder carries them.</param>
/// <param name="FirstRunDate">Earliest dated run, or null when no run carries a date.</param>
/// <param name="LastRunDate">Latest dated run, or null when no run carries a date.</param>
public sealed record SequencingSummary(
    int SampleCount,
    int SamplesWithAnalysis,
    int ResequencedSampleCount,
    int RunSampleCount,
    int RunCount,
    int LibraryCount,
    int SamplesWithUnresolvedLibrary,
    int MappingEntryCount,
    DateOnly? FirstRunDate,
    DateOnly? LastRunDate);
