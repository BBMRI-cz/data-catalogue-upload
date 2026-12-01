using BiobankApi.Application.Abstractions.Extraction;
using ExtractionEngine.Schema;

namespace BiobankApi.Infrastructure.Extraction;

/// <summary>
/// biobank_api's target schema (<c>biobank-api</c>), embedded in this assembly and read by the extraction
/// engine's parser. It names every column the database stores, as the database stores it, and is pinned
/// to the EF Core model by <c>ExtractionSchemaPinTests</c>.
/// </summary>
internal sealed class BiobankExtractionSchema : IExtractionSchema
{
    /// <summary>The embedded file's logical name (see the project file).</summary>
    public const string ResourceName = "biobank-api.schema.json";

    private BiobankExtractionSchema(string json, TargetSchema schema)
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
    public static BiobankExtractionSchema LoadEmbedded()
    {
        using var stream = typeof(BiobankExtractionSchema).Assembly.GetManifestResourceStream(ResourceName)
            ?? throw new InvalidOperationException($"The extraction schema '{ResourceName}' is not embedded.");
        using var reader = new StreamReader(stream);
        return Load(reader.ReadToEnd());
    }

    /// <summary>Reads a schema from its text, throwing with every reason it does not load.</summary>
    internal static BiobankExtractionSchema Load(string json)
    {
        var schema = TargetSchema.Parse(json);
        if (schema.IsError)
        {
            var reasons = string.Join(Environment.NewLine, schema.Errors.Select(error => $"  {error.Description}"));
            throw new InvalidOperationException($"The extraction schema does not load:{Environment.NewLine}{reasons}");
        }

        return new BiobankExtractionSchema(json, schema.Value);
    }
}
