using SequencingApi.Application.Abstractions.DataSource;

namespace SequencingApi.Application.Features.Ingest;

/// <summary>
/// The result of an <see cref="IngestRecordsCommand"/>: how much was persisted per aggregate root,
/// and everything the reader had to say about the source, so an inconsistency is reported rather
/// than silently dropped.
/// </summary>
/// <param name="IngestedRuns">Sequencing runs persisted.</param>
/// <param name="IngestedRunSamples">Run-samples persisted with those runs — a sample sequenced in
/// several runs counts once per run.</param>
/// <param name="IngestedLibraries">Libraries persisted.</param>
/// <param name="IngestedMappingEntries">Entries of the pseudonymizer's mapping persisted.</param>
/// <param name="ErrorCount">
/// The length of <paramref name="Errors"/>, and nothing more. Deliberately not called a failure
/// count: the entries are raised at whatever granularity the problem occurred — a file, a sample
/// folder, a run-sample, a run folder, or one aggregate that would not persist — and most of them
/// describe records that were ingested anyway. It is therefore not comparable with the counts above
/// and never sums with them.
/// </param>
/// <param name="Errors">One entry per problem, naming what it is about and the reason.</param>
public sealed record IngestRecordsCommandResult(
    int IngestedRuns,
    int IngestedRunSamples,
    int IngestedLibraries,
    int IngestedMappingEntries,
    int ErrorCount,
    IReadOnlyList<RecordReadError> Errors);
