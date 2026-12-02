using ErrorOr;

namespace ExtractionEngine;

/// <summary>
/// The file port: where an API gets the extraction file it runs, loaded once per ingest. Its stand-in,
/// <see cref="ExtractionFileOnDisk"/>, reads a path; the approval tool will supply the approved file
/// through another implementation.
/// </summary>
public interface IExtractionFileProvider
{
    /// <summary>The extraction file, or why it cannot be had - which fails the ingest before anything is read.</summary>
    ErrorOr<ExtractionFile> Load();
}
