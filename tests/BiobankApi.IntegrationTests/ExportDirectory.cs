namespace BiobankApi.IntegrationTests;

/// <summary>
/// A throwaway export directory, deleted on dispose: recorded exports copied in, or exports written for
/// the test - so a reader sees exactly the files a test means, and no other test's.
/// </summary>
internal sealed class ExportDirectory : IDisposable
{
    /// <summary>The recorded exports in <c>TestData/Exports</c>, copied next to the test assembly.</summary>
    public static readonly string RecordedExports = System.IO.Path.Join(AppContext.BaseDirectory, "TestData", "Exports");

    /// <summary>MMCI's extraction file, copied from <c>extraction-files/</c> next to the test assembly.</summary>
    public static readonly string MmciExtractionFile = System.IO.Path.Join(AppContext.BaseDirectory, "TestData", "ExtractionFiles", "mmci.json");

    public string Path { get; } = Directory.CreateTempSubdirectory("exports-").FullName;

    public ExportDirectory WithRecorded(string export)
    {
        File.Copy(System.IO.Path.Join(RecordedExports, export), System.IO.Path.Join(Path, export));
        return this;
    }

    public ExportDirectory With(string name, string xml)
    {
        File.WriteAllText(System.IO.Path.Join(Path, name), xml);
        return this;
    }

    public void Dispose() => Directory.Delete(Path, recursive: true);
}
