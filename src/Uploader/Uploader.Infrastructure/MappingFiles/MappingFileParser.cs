using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ErrorOr;
using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;

namespace Uploader.Infrastructure.MappingFiles;

/// <summary>
/// Loads a mapping file from its bytes into the <see cref="MappingFile"/> a run resolves terms through,
/// checking it once its <c>format_version</c> is the one the uploader reads. First its shape, against the
/// mapping file's JSON Schema (<see cref="MappingFileSchema"/>) - the fields the uploader looks up, a
/// <c>sample_type</c> on exactly the four material-code fields, a term or an <c>about</c> as the
/// decision needs, no whitespace around a value, no unknown property anywhere; a file of the wrong shape
/// stops there. Then what a schema cannot say: no value listed twice under one field and sample type,
/// so there is never a question of which entry wins. Each stage reports every problem at once, each
/// with the path to where it sits. Terms are not checked against the live lists here - the resolver
/// checks every answer it uses. Nothing here touches the disk, so the approval tool's provider can
/// parse what it fetches the same way.
/// </summary>
public static class MappingFileParser
{
    /// <summary>The one version of the mapping file format the uploader reads.</summary>
    public const int FormatVersion = 1;

    private const string TermDecision = "term";

    private static readonly JsonDocumentOptions DocumentOptions = new() { AllowDuplicateProperties = false };

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    // The schema allows exactly these field names, so every name the file holds is one of them.
    private static readonly Dictionary<string, OntologyField> Fields =
        OntologyFields.LookedUp.ToDictionary(field => field.ToString(), StringComparer.Ordinal);

    /// <summary>
    /// The mapping file <paramref name="bytes"/> hold - UTF-8, with or without a byte order mark - with
    /// the sha256 of those bytes as its identity, or every problem that stops it loading.
    /// </summary>
    public static ErrorOr<MappingFile> Parse(ReadOnlySpan<byte> bytes)
    {
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes));
        var text = Encoding.UTF8.GetString(bytes.StartsWith(Encoding.UTF8.Preamble) ? bytes[Encoding.UTF8.Preamble.Length..] : bytes);

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(text, DocumentOptions);
        }
        catch (JsonException exception)
        {
            return Error.Validation(MappingFileErrorCodes.InvalidJson, $"the mapping file is not valid JSON: {exception.Message}");
        }

        using (document)
        {
            if (OtherFormatVersion(document.RootElement) is { } otherVersion)
            {
                return otherVersion;
            }

            var shapeErrors = MappingFileSchema.Check(document.RootElement);
            if (shapeErrors.Count > 0)
            {
                return shapeErrors;
            }

            var file = document.RootElement.Deserialize<FileDocument>(SerializerOptions)
                ?? throw new InvalidOperationException("The JSON Schema let through a mapping file that is not an object.");

            var duplicates = Duplicates(file);
            return duplicates.Count > 0 ? duplicates : new MappingFile(file.Source, sha256, Entries(file));
        }
    }

    // A file written in another version of the format may have another shape, so its version is checked
    // before its shape: which version the uploader reads is what its writer needs to hear. A file without
    // one is left to the JSON Schema, which requires it.
    private static Error? OtherFormatVersion(JsonElement file) =>
        file.ValueKind == JsonValueKind.Object
        && file.TryGetProperty("format_version", out var version)
        && !(version.ValueKind == JsonValueKind.Number && version.TryGetInt32(out var number) && number == FormatVersion)
            ? Error.Validation(
                MappingFileErrorCodes.FormatVersion,
                $"format_version is {(version.ValueKind == JsonValueKind.String ? $"'{version.GetString()}'" : version.GetRawText())}, but the uploader reads format version {FormatVersion}")
            : null;

    /// <summary>
    /// Every value listed a second time under one field and sample type - across entries or within one -
    /// naming where it is listed again and where it was listed first.
    /// </summary>
    private static List<Error> Duplicates(FileDocument file)
    {
        var errors = new List<Error>();
        foreach (var (field, entries) in file.Fields)
        {
            var listed = new Dictionary<(string? SampleType, string Value), string>();
            for (var entry = 0; entry < entries.Count; entry++)
            {
                for (var index = 0; index < entries[entry].Values.Count; index++)
                {
                    var value = entries[entry].Values[index];
                    var path = $"{MappingFilePath.Entry(field, entry)}.values[{index}]";
                    if (!listed.TryAdd((entries[entry].SampleType, value), path))
                    {
                        var under = entries[entry].SampleType is { } sampleType ? $"{field} for {sampleType}" : field;
                        errors.Add(Error.Validation(
                            MappingFileErrorCodes.DuplicateValue,
                            $"{path}: '{value}' is already listed under {under}, at {listed[(entries[entry].SampleType, value)]}"));
                    }
                }
            }
        }

        return errors;
    }

    private static IEnumerable<MappingFileEntry> Entries(FileDocument file) =>
        from field in file.Fields
        from entry in field.Value
        select new MappingFileEntry(
            Fields.TryGetValue(field.Key, out var ontologyField)
                ? ontologyField
                : throw new InvalidOperationException($"The JSON Schema let through the field '{field.Key}', which the uploader does not look up."),
            entry.SampleType is { } sampleType ? TermContext.Material(sampleType) : TermContext.Empty,
            entry.Values,
            entry.Decision == TermDecision ? MappingAnswer.Mapped(entry.Term!) : MappingAnswer.NoTerm);

    // The file as the JSON Schema has already shaped it. `$schema`, `format_version` and every `about` are
    // not read: the first two are checked above, and an explanation never changes what is published.
    private sealed record FileDocument(string Source, Dictionary<string, List<EntryDocument>> Fields);

    private sealed record EntryDocument(string? SampleType, List<string> Values, string Decision, string? Term);
}
