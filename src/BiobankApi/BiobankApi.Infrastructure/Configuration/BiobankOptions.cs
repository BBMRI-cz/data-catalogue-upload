using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace BiobankApi.Infrastructure.Configuration;

/// <summary>
/// Runtime configuration for the biobank API, read from environment variables (the same names
/// the Python service and the biobank-db container use). Defaults keep the app runnable without
/// a configured environment - all but the extraction file, which has no default: the host's export
/// source requires it (<see cref="DependencyInjection.AddExportSource"/>).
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
    /// The data directory holding the biobank's exports (<c>BIOBANK_DATA_PATH</c>), against which the
    /// extraction file's <c>files</c> patterns resolve.
    /// </summary>
    public string BiobankDataPath { get; init; } = "data/exports";

    /// <summary>
    /// The extraction file the engine runs over the exports (<c>BIOBANK_EXTRACTION_FILE</c>); null when unset.
    /// Only the export source needs it, and it refuses to be registered without one.
    /// </summary>
    public string? ExtractionFile { get; init; }

    public string ConnectionString =>
        $"Host={PostgresHost};Port={PostgresPort};Database={PostgresDb};Username={PostgresUser};Password={PostgresPassword}";

    public static BiobankOptions FromConfiguration(IConfiguration configuration)
    {
        var defaults = new BiobankOptions();
        var extractionFile = configuration["BIOBANK_EXTRACTION_FILE"];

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
            ExtractionFile = string.IsNullOrWhiteSpace(extractionFile) ? null : extractionFile.Trim(),
        };
    }

    private static int ParseInt(string? raw, int fallback) =>
        int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : fallback;
}
