using Uploader.Application.Mapping;
using Uploader.Infrastructure.MappingFiles;

namespace Uploader.IntegrationTests;

/// <summary>The repository's own <c>mapping-files/mmci.json</c>, copied next to the test assembly.</summary>
internal static class MmciMappingFile
{
    public static readonly string Path = System.IO.Path.Join(AppContext.BaseDirectory, "TestData", "MappingFiles", "mmci.json");

    /// <summary>The file, loaded by the real parser; a test fails here if it does not load.</summary>
    public static MappingFile Load()
    {
        var loaded = MappingFileParser.Parse(File.ReadAllBytes(Path));
        return loaded.IsError
            ? throw new InvalidOperationException(string.Join("; ", loaded.Errors.Select(error => error.Description)))
            : loaded.Value;
    }
}
