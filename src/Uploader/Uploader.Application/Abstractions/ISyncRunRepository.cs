using Uploader.Application.Features.Sync;

namespace Uploader.Application.Abstractions;

/// <summary>Persistence of sync-run summaries.</summary>
public interface ISyncRunRepository
{
    /// <summary>
    /// Record a run as it starts, so one that never finishes still shows up - as unfinished.
    /// </summary>
    Task StartAsync(string runId, CancellationToken cancellationToken);

    /// <summary>
    /// Record the mapping file the started run loaded, as it loads it, so a run cut short still says
    /// which mappings it published with. A run that never loads one records none.
    /// </summary>
    Task RecordMappingFileAsync(string runId, MappingFileIdentity mappingFile, CancellationToken cancellationToken);

    /// <summary>Record the started run as finished, with its summary counts.</summary>
    Task FinishAsync(RunCatalogueSyncCommandResult result, CancellationToken cancellationToken);

    /// <summary>The most recently started run, or null before the first one.</summary>
    Task<SyncRun?> GetLatestAsync(CancellationToken cancellationToken);
}
