using System.Security.Cryptography;
using System.Text;

namespace ExtractionEngine;

/// <summary>
/// A loaded extraction file: its text, and the sha256 of the bytes it was read from, which the
/// extraction result carries so an ingest can say which extraction file produced its data. Built only
/// from the bytes, so the hash always belongs to the text.
/// </summary>
public sealed class ExtractionFile
{
    private ExtractionFile(string text, string sha256)
    {
        Text = text;
        Sha256 = sha256;
    }

    /// <summary>The extraction file's JSON.</summary>
    public string Text { get; }

    /// <summary>The sha256 of the file's bytes, as lowercase hex.</summary>
    public string Sha256 { get; }

    /// <summary>Reads an extraction file from its bytes, as UTF-8 with or without a byte order mark.</summary>
    public static ExtractionFile FromBytes(ReadOnlySpan<byte> bytes)
    {
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var text = Encoding.UTF8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);
        return new ExtractionFile(text, sha256);
    }
}
