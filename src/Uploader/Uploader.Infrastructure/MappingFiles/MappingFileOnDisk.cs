using ErrorOr;
using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;

namespace Uploader.Infrastructure.MappingFiles;

/// <summary>
/// The mapping file port's stand-in until the approval tool exists: the mapping file at a path on disk
/// - <c>UPLOADER_MAPPING_FILE</c>, the checkout's <c>mapping-files/mmci.json</c> - read afresh on every
/// <see cref="LoadAsync"/> and never cached, so a change merged and pulled reaches the next sync without
/// a restart.
/// </summary>
public sealed class MappingFileOnDisk : IMappingFileProvider
{
    private readonly string _path;

    public MappingFileOnDisk(string path) => _path = path;

    public async Task<ErrorOr<MappingFile>> LoadAsync(CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return Error.Failure(MappingFileErrorCodes.Missing, $"mapping file not found: {_path}");
        }

        byte[] bytes;
        try
        {
            bytes = await File.ReadAllBytesAsync(_path, cancellationToken);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return Error.Failure(MappingFileErrorCodes.Unreadable, $"mapping file could not be read: {_path}: {exception.Message}");
        }

        return MappingFileParser.Parse(bytes);
    }
}
