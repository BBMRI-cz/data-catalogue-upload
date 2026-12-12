using ErrorOr;
using ExtractionEngine.Files;

namespace ExtractionEngine.Reading;

/// <summary>One data file of a file kind.</summary>
/// <param name="Path">Where it is on disk.</param>
/// <param name="Name">Its path relative to the data directory, with '/' between directories, as errors name it.</param>
internal sealed record DataFile(string Path, string Name);

/// <summary>Finds the data files a file kind's name glob matches, in the file kind's order.</summary>
internal static class DataFiles
{
    // Matched regardless of case: the exports are named `.XML` on the biobank host and `.xml` elsewhere.
    private static readonly EnumerationOptions Options = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        RecurseSubdirectories = false,
    };

    /// <summary>
    /// The file kind's data files sorted ordinally by name, or an error when its directory is missing or no
    /// file matches - the extraction would otherwise look like a successful read of nothing.
    /// </summary>
    public static ErrorOr<IReadOnlyList<DataFile>> Find(string dataDirectory, FileKindPlan fileKind)
    {
        // The load checks keep wildcards out of the glob's directory.
        var levels = fileKind.Glob.Levels;
        var directory = Path.Join(dataDirectory, string.Join('/', levels.Take(levels.Count - 1)));
        if (!Directory.Exists(directory))
        {
            return Error.Failure(ExtractionErrorCodes.DirectoryMissing, $"files.{fileKind.Name}: directory not found: {directory}");
        }

        var files = Directory.EnumerateFiles(directory, levels[^1], Options)
            .Select(path => new DataFile(path, Path.GetRelativePath(dataDirectory, path).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToList();

        return files.Count > 0
            ? files
            : Error.Failure(ExtractionErrorCodes.NoDataFiles, $"files.{fileKind.Name}: no data file matches '{fileKind.Glob.Text}' in {dataDirectory}");
    }
}
