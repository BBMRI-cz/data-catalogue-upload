using Xunit;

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

    /// <summary>
    /// MMCI's extraction file broken in two ways its load checks catch: written for <c>biobank-api@2</c>,
    /// and mapping a column <c>patient</c> the target schema does not have instead of the required <c>patient_id</c>.
    /// </summary>
    public static string InvalidMmciExtractionFile() =>
        File.ReadAllText(MmciExtractionFile)
            .Replace("\"biobank-api@1\"", "\"biobank-api@2\"", StringComparison.Ordinal)
            .Replace("\"patient_id\": {", "\"patient\": {", StringComparison.Ordinal);

    /// <summary>
    /// MMCI's extraction file with its patients read <c>once</c> rather than accumulated: a patient id that
    /// recurs across exports is refused.
    /// </summary>
    public static string MmciExtractionFileReadingPatientsOnce()
    {
        var text = File.ReadAllText(MmciExtractionFile);
        const string Accumulate = "\"repeats\": \"accumulate\"";
        Assert.Contains(Accumulate, text, StringComparison.Ordinal);
        return text.Replace(Accumulate, "\"repeats\": \"once\"", StringComparison.Ordinal);
    }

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
