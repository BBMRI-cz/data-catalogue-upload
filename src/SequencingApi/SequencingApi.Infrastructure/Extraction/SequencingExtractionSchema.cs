using ExtractionEngine.Schema;
using SequencingApi.Application.Abstractions.Extraction;

namespace SequencingApi.Infrastructure.Extraction;

/// <summary>
/// sequencing_api's target schema (<c>sequencing-api</c>), embedded in this assembly and read by the
/// extraction engine's parser. It names every column the database stores, as the database stores it, but
/// the four the API computes, and is pinned to the EF Core model by <c>ExtractionSchemaPinTests</c>.
/// </summary>
internal sealed class SequencingExtractionSchema : IExtractionSchema
{
    /// <summary>The embedded file's logical name (see the project file).</summary>
    public const string ResourceName = "sequencing-api.schema.json";

    private SequencingExtractionSchema(string json, TargetSchema schema)
    {
        Json = json;
        Schema = schema;
    }

    public string Json { get; }

    /// <summary>The schema as the engine reads it.</summary>
    public TargetSchema Schema { get; }

    /// <summary>
    /// Reads the embedded schema. Throws when it does not load: the file ships inside the assembly, so a
    /// schema that does not load is a build that must not start, not a condition to run on with.
    /// </summary>
    public static SequencingExtractionSchema LoadEmbedded()
    {
        using var stream = typeof(SequencingExtractionSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The extraction schema '{ResourceName}' is not embedded.");
        using var reader = new StreamReader(stream);
        return Load(reader.ReadToEnd());
    }

    /// <summary>Reads a schema from its text, throwing with every reason it does not load.</summary>
    internal static SequencingExtractionSchema Load(string json)
    {
        var schema = TargetSchema.Parse(json);
        if (schema.IsError)
        {
            var reasons = string.Join(Environment.NewLine, schema.Errors.Select(error => $"  {error.Description}"));
            throw new InvalidOperationException($"The extraction schema does not load:{Environment.NewLine}{reasons}");
        }

        return new SequencingExtractionSchema(json, schema.Value);
    }
}
