using ErrorOr;
using ExtractionEngine.Files;

namespace ExtractionEngine.Reading;

/// <summary>One data file of an input.</summary>
/// <param name="Path">Where it is on disk.</param>
/// <param name="Name">Its path relative to the data directory, with '/' between directories, as errors name it.</param>
internal sealed record DataFile(string Path, string Name);

/// <summary>Finds the data files an input's glob matches, in the input's order.</summary>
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
    /// The input's data files sorted ordinally by name, or an error when its directory is missing or no
    /// file matches - the extraction would otherwise look like a successful read of nothing.
    /// </summary>
    public static ErrorOr<IReadOnlyList<DataFile>> Find(string dataDirectory, InputPlan input)
    {
        var directory = Path.Join(dataDirectory, input.Directory);
        if (!Directory.Exists(directory))
        {
            return Error.Failure(ExtractionErrorCodes.InputDirectoryMissing, $"input '{input.Name}': directory not found: {directory}");
        }

        var files = Directory.EnumerateFiles(directory, input.FilePattern, Options)
            .Select(path => new DataFile(path, Path.GetRelativePath(dataDirectory, path).Replace(Path.DirectorySeparatorChar, '/')))
            .OrderBy(file => file.Name, StringComparer.Ordinal)
            .ToList();

        return files.Count > 0
            ? files
            : Error.Failure(ExtractionErrorCodes.NoDataFiles, $"input '{input.Name}': no data file matches '{input.Glob}' in {dataDirectory}");
    }
}
