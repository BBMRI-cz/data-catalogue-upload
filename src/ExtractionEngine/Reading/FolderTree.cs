using ExtractionEngine.Files;

namespace ExtractionEngine.Reading;

/// <summary>A folder of the data directory: where it is on disk, and its path relative to the data directory.</summary>
/// <param name="Name">Its path relative to the data directory, with '/' between folders, as records and errors name it.</param>
internal sealed record Folder(string Path, string Name)
{
    /// <summary>The folder <paramref name="path"/>, named relative to <paramref name="dataDirectory"/>.</summary>
    public static Folder At(string dataDirectory, string path) =>
        new(path, System.IO.Path.GetRelativePath(dataDirectory, path).Replace(System.IO.Path.DirectorySeparatorChar, '/'));
}

/// <summary>
/// Finds what a <see cref="PathGlob"/> matches under a directory, one level at a time: at each level the
/// folders - and at the last, for <see cref="Files"/>, the files - whose name fits that level's pattern,
/// ignoring case. A glob never reaches deeper than its levels.
/// </summary>
internal static class FolderTree
{
    // Hidden entries (a name starting with '.') are skipped, as the data files of a file kind are.
    private static readonly EnumerationOptions Options = new()
    {
        MatchCasing = MatchCasing.CaseInsensitive,
        MatchType = MatchType.Simple,
        RecurseSubdirectories = false,
    };

    /// <summary>The folders under <paramref name="directory"/> whose path fits <paramref name="glob"/>; <c>.</c> is the directory itself.</summary>
    public static IEnumerable<string> Folders(string directory, PathGlob glob) =>
        glob.Levels.Count == 0 ? [directory] : Walk(directory, glob).SelectMany(parent => Directory.EnumerateDirectories(parent, glob.Levels[^1], Options));

    /// <summary>The files - not folders - under <paramref name="directory"/> whose path fits <paramref name="glob"/>.</summary>
    public static IEnumerable<string> Files(string directory, PathGlob glob) =>
        Walk(directory, glob).SelectMany(parent => Directory.EnumerateFiles(parent, glob.Levels[^1], Options));

    /// <summary>
    /// The folders at <paramref name="paths"/> - what several globs found - each once, as a folder two globs
    /// find is one record, named relative to <paramref name="dataDirectory"/> and sorted ordinally by name.
    /// </summary>
    public static List<Folder> Named(string dataDirectory, IEnumerable<string> paths) =>
    [
        .. paths.Distinct(StringComparer.Ordinal)
            .Select(path => Folder.At(dataDirectory, path))
            .OrderBy(folder => folder.Name, StringComparer.Ordinal),
    ];

    // The folders that fit every level of the glob but its last.
    private static IEnumerable<string> Walk(string directory, PathGlob glob)
    {
        IEnumerable<string> parents = [directory];
        foreach (var level in glob.Levels.Take(glob.Levels.Count - 1))
        {
            parents = parents.SelectMany(parent => Directory.EnumerateDirectories(parent, level, Options));
        }

        return parents;
    }
}
