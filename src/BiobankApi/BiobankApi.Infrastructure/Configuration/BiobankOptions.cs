using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace BiobankApi.Infrastructure.Configuration;

/// <summary>
/// Runtime configuration for the biobank API, read from environment variables (the same names
/// the Python service and the biobank-db container use). Defaults keep the app runnable without
/// a configured environment; a choice of export source that cannot work throws instead, so the host
/// never starts with it.
/// </summary>
public sealed class BiobankOptions
{
    public string PostgresUser { get; init; } = "postgres";
    public string PostgresPassword { get; init; } = "postgres";
    public string PostgresDb { get; init; } = "biobank_api";
    public string PostgresHost { get; init; } = "localhost";
    public int PostgresPort { get; init; } = 5433;
    public string BiobankHost { get; init; } = "0.0.0.0";
    public int BiobankPort { get; init; } = 8001;

    /// <summary>
    /// The data directory holding the biobank's exports (<c>BIOBANK_DATA_PATH</c>). The XML reader reads it;
    /// under the extraction engine the extraction file's <c>files</c> patterns resolve against it.
    /// </summary>
    public string BiobankDataPath { get; init; } = "data/exports";

    /// <summary>Which export source reads the exports: <c>BIOBANK_SOURCE</c>, <c>xml</c> unless set.</summary>
    public BiobankSource Source { get; init; } = BiobankSource.Xml;

    /// <summary>The extraction file the engine runs; required when <see cref="Source"/> is the engine.</summary>
    public string? ExtractionFile { get; init; }

    public string ConnectionString =>
        $"Host={PostgresHost};Port={PostgresPort};Database={PostgresDb};Username={PostgresUser};Password={PostgresPassword}";

    public static BiobankOptions FromConfiguration(IConfiguration configuration)
    {
        var defaults = new BiobankOptions();
        var source = ParseSource(configuration["BIOBANK_SOURCE"]);
        var extractionPath = configuration["BIOBANK_EXTRACTION_FILE"];
        var extractionFile = string.IsNullOrWhiteSpace(extractionPath) ? null : extractionPath.Trim();
        if (source is BiobankSource.Extraction && extractionFile is null)
        {
            throw new InvalidOperationException(
                "BIOBANK_SOURCE=extraction needs BIOBANK_EXTRACTION_FILE, the path of the extraction file to run.");
        }

        return new BiobankOptions
        {
            PostgresUser = configuration["POSTGRES_USER"] ?? defaults.PostgresUser,
            PostgresPassword = configuration["POSTGRES_PASSWORD"] ?? defaults.PostgresPassword,
            PostgresDb = configuration["POSTGRES_DB"] ?? defaults.PostgresDb,
            PostgresHost = configuration["POSTGRES_HOST"] ?? defaults.PostgresHost,
            PostgresPort = ParseInt(configuration["POSTGRES_PORT"], defaults.PostgresPort),
            BiobankHost = configuration["BIOBANK_HOST"] ?? defaults.BiobankHost,
            BiobankPort = ParseInt(configuration["BIOBANK_PORT"], defaults.BiobankPort),
            BiobankDataPath = configuration["BIOBANK_DATA_PATH"] ?? defaults.BiobankDataPath,
            Source = source,
            ExtractionFile = extractionFile,
        };
    }

    private static BiobankSource ParseSource(string? raw) => raw?.Trim().ToLowerInvariant() switch
    {
        null or "" or "xml" => BiobankSource.Xml,
        "extraction" => BiobankSource.Extraction,
        _ => throw new InvalidOperationException($"BIOBANK_SOURCE is '{raw}'; it must be 'xml' (the default) or 'extraction'."),
    };

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}

/// <summary>The export sources <c>BIOBANK_SOURCE</c> chooses between.</summary>
public enum BiobankSource
{
    /// <summary>Today's hand-written reader of MMCI's XML exports (<c>xml</c>).</summary>
    Xml,

    /// <summary>The extraction engine, running the extraction file <c>BIOBANK_EXTRACTION_FILE</c> names (<c>extraction</c>).</summary>
    Extraction,
}
