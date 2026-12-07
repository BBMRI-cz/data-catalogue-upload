using ErrorOr;
using Mediator;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Application.Abstractions.Repositories;

namespace SequencingApi.Application.Features.Ingest;

/// <summary>
/// Command backing the ingestion entrypoint: read the data source and persist the records that
/// validate. Returns an <see cref="IngestRecordsCommandResult"/> reporting failures, not just a count.
/// </summary>
public sealed record IngestRecordsCommand : ICommand<ErrorOr<IngestRecordsCommandResult>>;

internal sealed class IngestRecordsCommandHandler
    : ICommandHandler<IngestRecordsCommand, ErrorOr<IngestRecordsCommandResult>>
{
    private readonly ISequencingDataSource _source;
    private readonly ISequencingRunRepository _runs;
    private readonly ILibraryRepository _libraries;
    private readonly IPredictiveMappingRepository _mappings;
    private readonly IIngestRunRepository _ingests;

    public IngestRecordsCommandHandler(
        ISequencingDataSource source,
        ISequencingRunRepository runs,
        ILibraryRepository libraries,
        IPredictiveMappingRepository mappings,
        IIngestRunRepository ingests)
    {
        _source = source;
        _runs = runs;
        _libraries = libraries;
        _mappings = mappings;
        _ingests = ingests;
    }

    public async ValueTask<ErrorOr<IngestRecordsCommandResult>> Handle(
        IngestRecordsCommand command,
        CancellationToken cancellationToken)
    {
        // Recorded before any work, so an ingest cut short still shows up - as unfinished.
        var ingestId = Guid.NewGuid().ToString();
        await _ingests.StartAsync(ingestId, cancellationToken);

        var read = _source.ReadRecords(cancellationToken);
        if (read.IsError)
        {
            await _ingests.FailAsync(ingestId, read.Errors[0].Description, cancellationToken);
            return read.Errors;
        }

        var result = read.Value;

        // The source is walked in full every time, so what it no longer holds is genuinely gone —
        // and saving alone only ever adds and replaces, which would serve a withdrawn run or library
        // for ever. Clearing first makes the database a copy of the source rather than the union of
        // every source it has ever seen.
        //
        // Deliberately after the read, never before: ReadRecords fails on a missing root directory
        // or an unreadable mapping table, and doing this first would turn either into an emptied
        // database. The window it does leave is the save itself — a process killed midway leaves a
        // partial database where it used to leave a stale one. Acceptable while the ingest is
        // weekly and re-runnable; the fix if that changes is one transaction spanning both, at the
        // cost of the per-batch isolation that keeps one bad record from rolling back the run.
        await _libraries.DeleteAllLibrariesAsync(cancellationToken);
        await _mappings.DeleteAllMappingsAsync(cancellationToken);
        await _runs.DeleteAllRunsAsync(cancellationToken);

        // Saved dependency-first for readability only: the aggregates reference each other by id with
        // no foreign keys, precisely so ingest order is never load-bearing.
        var libraryErrors = await _libraries.SaveLibrariesAsync(result.Libraries, cancellationToken);
        var mappingErrors = await _mappings.SaveMappingsAsync(result.PredictiveMappings, cancellationToken);
        var runErrors = await _runs.SaveRunsAsync(result.Runs, cancellationToken);

        // A run that failed to persist takes its run-samples with it.
        var failedRuns = runErrors.Select(error => error.Reference).ToHashSet(StringComparer.Ordinal);
        var savedRuns = result.Runs.Where(run => !failedRuns.Contains(run.Id.Value)).ToList();

        // Read problems and per-record persistence failures are both reported, not fatal.
        var errors = result.Errors.Concat(libraryErrors).Concat(mappingErrors).Concat(runErrors).ToList();
        var ingest = new IngestRecordsCommandResult(
            IngestedRuns: savedRuns.Count,
            IngestedRunSamples: savedRuns.Sum(run => run.RunSamples.Count),
            IngestedLibraries: result.Libraries.Count - libraryErrors.Count,
            IngestedMappingEntries: result.PredictiveMappings.Count - mappingErrors.Count,
            ErrorCount: errors.Count,
            Errors: errors);
        await _ingests.FinishAsync(ingestId, ingest, cancellationToken);
        return ingest;
    }
}
