using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.MappingFiles;
using Xunit;

namespace Uploader.IntegrationTests;

/// <summary>
/// The mapping file the host registers: the one at <c>UPLOADER_MAPPING_FILE</c>, read from disk afresh
/// at every load, so a change merged and pulled reaches the next sync without a restart.
/// </summary>
public sealed class MappingFileOnDiskTests : IDisposable
{
    private readonly string _directory = Path.Join(Path.GetTempPath(), $"mapping-file-{Guid.NewGuid():N}");

    public MappingFileOnDiskTests() => Directory.CreateDirectory(_directory);

    public void Dispose() => Directory.Delete(_directory, recursive: true);

    [Fact]
    public async Task AMissingFileCannotBeLoadedAndSaysWhere()
    {
        var path = Path.Join(_directory, "mmci.json");

        var loaded = await new MappingFileOnDisk(path).LoadAsync(default);

        var error = Assert.Single(loaded.Errors);
        Assert.Equal("MappingFile.Missing", error.Code);
        Assert.Equal($"mapping file not found: {path}", error.Description);
    }

    [Fact]
    public async Task TheFileIsReadAfreshAtEveryLoad()
    {
        var path = Path.Join(_directory, "mmci.json");
        var provider = new MappingFileOnDisk(path);
        await File.WriteAllTextAsync(path, Json("""[ { "values": ["female"], "decision": "term", "term": "assigned female at birth" } ]"""));
        var before = (await provider.LoadAsync(default)).Value;

        await File.WriteAllTextAsync(path, Json("""[ { "values": ["female", "f"], "decision": "term", "term": "assigned female at birth" } ]"""));
        var after = (await provider.LoadAsync(default)).Value;

        Assert.Equal(MappingAnswer.NotFound, before.Lookup(OntologyFields.GenderAtBirth, "f", TermContext.Empty));
        Assert.Equal(MappingAnswer.Mapped("assigned female at birth"), after.Lookup(OntologyFields.GenderAtBirth, "f", TermContext.Empty));
        Assert.NotEqual(before.Sha256, after.Sha256);
    }

    /// <summary>A file on disk is checked like any other, and every problem it has is handed back.</summary>
    [Fact]
    public async Task AFileThatFailsItsChecksCannotBeLoaded()
    {
        var path = Path.Join(_directory, "mmci.json");
        await File.WriteAllTextAsync(path, """{ "format_version": 2, "source": "mmci", "fields": {} }""");

        var loaded = await new MappingFileOnDisk(path).LoadAsync(default);

        Assert.Equal("format_version is 2, but the uploader reads format version 1", Assert.Single(loaded.Errors).Description);
    }

    private static string Json(string genderEntries) =>
        $$"""{ "format_version": 1, "source": "mmci", "fields": { "Personal.genderAtBirth": {{genderEntries}} } }""";
}
