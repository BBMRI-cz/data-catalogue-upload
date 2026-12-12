namespace ExtractionEngine.UnitTests;

/// <summary>A throwaway data directory: the files an extraction reads, deleted on dispose.</summary>
internal sealed class DataDirectory : IDisposable
{
    public DataDirectory() => Path = Directory.CreateTempSubdirectory("extraction-").FullName;

    public string Path { get; }

    /// <summary>Writes <paramref name="content"/> to <paramref name="name"/>, a path relative to the directory.</summary>
    public DataDirectory With(string name, string content)
    {
        var path = System.IO.Path.Join(Path, name);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return this;
    }

    /// <summary>Makes the folder <paramref name="name"/>, a path relative to the directory, with the folders above it.</summary>
    public DataDirectory WithFolder(string name)
    {
        Directory.CreateDirectory(System.IO.Path.Join(Path, name));
        return this;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
