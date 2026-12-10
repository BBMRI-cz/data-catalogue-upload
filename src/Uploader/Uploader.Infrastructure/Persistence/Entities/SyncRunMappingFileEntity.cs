namespace Uploader.Infrastructure.Persistence.Entities;

/// <summary>
/// EF row for the <c>sync_run_mapping_file</c> table: the mapping file a sync run resolved its terms
/// through. One row per run that loaded the file, keyed on the run; a run that stopped before loading
/// it - or one recorded before the mapping file existed - has none.
/// </summary>
public sealed class SyncRunMappingFileEntity
{
    public string SyncRunId { get; set; } = default!;

    /// <summary>The sha256 of the mapping file's bytes.</summary>
    public string FileHash { get; set; } = default!;

    /// <summary>The mapping file's <c>source</c>.</summary>
    public string Source { get; set; } = default!;
}
