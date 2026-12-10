using System.Text;
using System.Text.Json.Nodes;
using Uploader.Application.Abstractions;
using Uploader.Application.Mapping;
using Uploader.Infrastructure.MappingFiles;

namespace Uploader.UnitTests;

/// <summary>
/// Mapping files for the tests, always loaded by the real parser. <see cref="Today"/> is the repository's
/// own <c>mapping-files/mmci.json</c>, embedded in this assembly so no test reads the disk - so a test that
/// expects one of today's answers fails when the file stops giving it. <see cref="TodayWith"/> adds entries
/// to that file, as a pull request would, and <see cref="Of"/> builds a file holding nothing but the
/// entries it is given.
/// </summary>
internal static class MappingFiles
{
    // Declared before the files built from it: static fields initialise in order.
    private static readonly byte[] TodaysBytes = ReadEmbedded("mmci.json");

    public static MappingFile Today { get; } = Parse(TodaysBytes);

    public static MappingFile Empty { get; } = Of();

    /// <summary>A file of nothing but <paramref name="entries"/>.</summary>
    public static MappingFile Of(params Entry[] entries) =>
        Parse(With(new JsonObject { ["format_version"] = 1, ["source"] = "test", ["fields"] = new JsonObject() }, entries));

    /// <summary>The repository's file with <paramref name="entries"/> added to it.</summary>
    public static MappingFile TodayWith(params Entry[] entries) =>
        Parse(With(JsonNode.Parse(TodaysBytes)!.AsObject(), entries));

    public static Entry Term(OntologyField field, string term, params string[] values) =>
        new(field, Json(sampleType: null, values, term));

    public static Entry NoTerm(OntologyField field, params string[] values) =>
        new(field, Json(sampleType: null, values, term: null));

    public static Entry MaterialTerm(OntologyField field, string sampleType, string term, params string[] codes) =>
        new(field, Json(sampleType, codes, term));

    public static Entry MaterialNoTerm(OntologyField field, string sampleType, params string[] codes) =>
        new(field, Json(sampleType, codes, term: null));

    /// <summary>One entry of a mapping file, as the JSON a test adds under its field.</summary>
    public sealed record Entry(OntologyField Field, JsonObject Json);

    private static JsonObject Json(string? sampleType, string[] values, string? term)
    {
        var entry = new JsonObject();
        if (sampleType is not null)
        {
            entry["sample_type"] = sampleType;
        }

        entry["values"] = new JsonArray([.. values.Select(value => JsonValue.Create(value))]);
        if (term is null)
        {
            entry["decision"] = "no_term";
            entry["about"] = "Decided by the test.";
        }
        else
        {
            entry["decision"] = "term";
            entry["term"] = term;
        }

        return entry;
    }

    private static byte[] With(JsonObject file, Entry[] entries)
    {
        var fields = file["fields"]!.AsObject();
        foreach (var entry in entries)
        {
            var name = entry.Field.ToString();
            if (fields[name] is not JsonArray list)
            {
                list = [];
                fields[name] = list;
            }

            list.Add(entry.Json.DeepClone());
        }

        return Encoding.UTF8.GetBytes(file.ToJsonString());
    }

    private static MappingFile Parse(byte[] bytes)
    {
        var loaded = MappingFileParser.Parse(bytes);
        return loaded.IsError
            ? throw new InvalidOperationException(string.Join("; ", loaded.Errors.Select(error => error.Description)))
            : loaded.Value;
    }

    private static byte[] ReadEmbedded(string name)
    {
        using var stream = typeof(MappingFiles).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not embedded in the test assembly.");
        using var copy = new MemoryStream();
        stream.CopyTo(copy);
        return copy.ToArray();
    }
}
