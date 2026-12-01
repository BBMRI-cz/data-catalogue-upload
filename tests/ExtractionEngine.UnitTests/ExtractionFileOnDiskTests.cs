using System.Security.Cryptography;
using System.Text;
using Xunit;

namespace ExtractionEngine.UnitTests;

/// <summary>
/// <see cref="ExtractionFileOnDisk"/>, the file port's stand-in: the extraction file's text and the
/// sha256 of its bytes, or why it cannot be had.
/// </summary>
public sealed class ExtractionFileOnDiskTests
{
    [Fact]
    public void LoadsTheTextAndTheSha256OfTheBytes()
    {
        using var data = new DataDirectory().With("mmci.json", """{ "source": "mmci" }""");
        var path = Path.Join(data.Path, "mmci.json");

        var file = new ExtractionFileOnDisk(path).Load();

        Assert.False(file.IsError);
        Assert.Equal("""{ "source": "mmci" }""", file.Value.Text);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path))), file.Value.Sha256);
    }

    [Fact]
    public void ReadsPastAByteOrderMarkButHashesIt()
    {
        byte[] bytes = [.. Encoding.UTF8.Preamble, .. Encoding.UTF8.GetBytes("{}")];

        var file = ExtractionFile.FromBytes(bytes);

        Assert.Equal("{}", file.Text);
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(bytes)), file.Sha256);
    }

    [Fact]
    public void AMissingFileIsAnError()
    {
        using var data = new DataDirectory();
        var path = Path.Join(data.Path, "missing.json");

        var file = new ExtractionFileOnDisk(path).Load();

        Assert.True(file.IsError);
        Assert.Equal("ExtractionFile.Missing", file.FirstError.Code);
        Assert.Equal($"extraction file not found: {path}", file.FirstError.Description);
    }
}
