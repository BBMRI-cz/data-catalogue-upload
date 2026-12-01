using ErrorOr;

namespace ExtractionEngine;

/// <summary>
/// The file port's stand-in until the approval tool exists: the extraction file at a path on disk,
/// read afresh on every <see cref="Load"/>.
/// </summary>
public sealed class ExtractionFileOnDisk : IExtractionFileProvider
{
    private readonly string _path;

    public ExtractionFileOnDisk(string path) => _path = path;

    public ErrorOr<ExtractionFile> Load()
    {
        if (!File.Exists(_path))
        {
            return Error.Failure(ExtractionErrorCodes.FileMissing, $"extraction file not found: {_path}");
        }

        try
        {
            return ExtractionFile.FromBytes(File.ReadAllBytes(_path));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Error.Failure(ExtractionErrorCodes.FileUnreadable, $"extraction file could not be read: {_path}: {exception.Message}");
        }
    }
}
