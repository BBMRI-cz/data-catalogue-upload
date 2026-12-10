namespace Uploader.Application.Abstractions;

/// <summary>
/// One recorded sync run as <see cref="ISyncRunRepository"/> reads it back. A null
/// <see cref="FinishedAt"/> means the run is still going or never finished; a null
/// <see cref="MappingFile"/>, that it stopped before loading the mapping file.
/// </summary>
public sealed record SyncRun(
    string RunId,
    DateTimeOffset StartedAt,
    DateTimeOffset? FinishedAt,
    string? Failure,
    int Scanned,
    int Changed,
    int Uploaded,
    int Deleted,
    int Skipped,
    int Failed,
    int SourceUnavailable,
    int Unmapped,
    MappingFileIdentity? MappingFile);

/// <summary>
/// Which mapping file a run resolved its terms through: the file's <c>source</c>, and the sha256 of its
/// bytes as lowercase hex - so which mappings the run published with.
/// </summary>
public sealed record MappingFileIdentity(string Source, string Hash);
