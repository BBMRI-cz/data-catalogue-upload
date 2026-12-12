using System.Xml.Linq;
using ExtractionEngine.Files;

namespace ExtractionEngine.Reading;

/// <summary>
/// Reads a folder record: each mapped line's text - the folder's name, what a select finds in a file inside
/// it, the names of the files it holds - and, under it, the records of its nested children, each a folder
/// its globs find inside it. A file a line reads is the one file in the record's folder that the file kind's
/// name matches, ignoring case: when there is none, or several, or it does not parse, the line finds nothing.
/// </summary>
internal static class FolderRecordReader
{
    /// <summary>The record of <paramref name="table"/> that <paramref name="folder"/> is, with the records read under it.</summary>
    public static RawRecord Read(string dataDirectory, Folder folder, TablePlan table)
    {
        // A file is opened once for the record, however many lines read it.
        var files = new Dictionary<FileKindPlan, XDocument?>(ReferenceEqualityComparer.Instance);
        var values = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var column in table.Columns)
        {
            values[column.Field.Name] = column.Source switch
            {
                FolderName name => FolderNameAt(folder, name.Level),
                SelectInFile select => Document(folder, select.FileKind, files) is { } document
                    ? XmlRecordReader.Select(document, select.Select, select.FileKind.Namespaces)
                    : [],
                FileNames names => [.. names.Globs
                    .SelectMany(glob => FolderTree.Files(folder.Path, glob))
                    .Select(path => Path.GetRelativePath(folder.Path, path).Replace(Path.DirectorySeparatorChar, '/'))
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)],
                _ => throw new InvalidOperationException($"The load checks let through a line of folder record {table.Table.Name} that reads it as an item."),
            };
        }

        var children = new List<RawRecord>();
        foreach (var child in table.Children.Where(child => child.Join is JoinKind.Nested))
        {
            var globs = ((FolderRecords)child.Records).Globs;
            var folders = FolderTree.Named(dataDirectory, globs.SelectMany(glob => FolderTree.Folders(folder.Path, glob)));
            children.AddRange(folders.Select(found => Read(dataDirectory, found, child)));
        }

        return new RawRecord(table, values, children, folder);
    }

    // The folder's own name (0) or the folder's above it (1) - never one above the data directory, which the
    // load checks refuse.
    private static IReadOnlyList<string> FolderNameAt(Folder folder, int level)
    {
        var names = folder.Name.Split('/');
        return level < names.Length ? [names[^(level + 1)]] : [];
    }

    private static XDocument? Document(Folder folder, FileKindPlan fileKind, Dictionary<FileKindPlan, XDocument?> files)
    {
        if (!files.TryGetValue(fileKind, out var document))
        {
            // No file, or several - never a pick among them - leaves the lines that read it empty.
            var found = FolderTree.Files(folder.Path, fileKind.Glob).Take(2).ToList();
            document = found is [var path] ? XmlRecordReader.TryLoad(path) : null;
            files.Add(fileKind, document);
        }

        return document;
    }
}
