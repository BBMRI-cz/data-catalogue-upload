using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Abstractions.Repositories;
using BiobankApi.Infrastructure.Configuration;
using BiobankApi.Infrastructure.Extraction;
using BiobankApi.Infrastructure.Persistence;
using ExtractionEngine;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BiobankApi.Infrastructure;

/// <summary>
/// Composition of the biobank_api infrastructure layer: <see cref="AddInfrastructure"/> for the database,
/// the repositories and the target schema, and <see cref="AddExportSource"/> for the reader an ingest runs.
/// They are apart because only an ingest needs an extraction file: <see cref="AddExportSource"/> throws
/// without one, while <see cref="AddInfrastructure"/> needs none, so the database and the repositories
/// can be composed without what an ingest reads.
/// </summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = BiobankOptions.FromConfiguration(configuration);
        services.AddSingleton(options);

        services.AddDbContext<BiobankDbContext>(db => db.UseNpgsql(options.ConnectionString));

        services.AddScoped<IPatientRepository, SqlPatientRepository>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IIngestRunRepository, SqlIngestRunRepository>();

        // The target schema this API publishes for extraction files, loaded here so that a schema that does
        // not load throws while the host is being built, before it serves anything.
        var extractionSchema = BiobankExtractionSchema.LoadEmbedded();
        services.AddSingleton(extractionSchema);
        services.AddSingleton<IExtractionSchema>(extractionSchema);

        return services;
    }

    /// <summary>
    /// The single export source for this biobank, which the ingestion handler reads: the extraction engine,
    /// running the extraction file <c>BIOBANK_EXTRACTION_FILE</c> names over the data directory
    /// <c>BIOBANK_DATA_PATH</c> names. Throws without <c>BIOBANK_EXTRACTION_FILE</c>, so the host never
    /// starts without one. The engine loads the file on each ingest, so a file that is missing or fails its
    /// load checks fails the ingest, not the host.
    /// </summary>
    public static IServiceCollection AddExportSource(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = BiobankOptions.FromConfiguration(configuration);
        var extractionFile = options.ExtractionFile ?? throw new InvalidOperationException(
            "BIOBANK_EXTRACTION_FILE is not set: biobank_api reads its exports only through the extraction engine, "
            + "and needs the path of the extraction file to run (extraction-files/mmci.json for MMCI).");

        services.AddSingleton<IPatientExportSource>(provider => new ExtractionPatientSource(
            new ExtractionFileOnDisk(extractionFile),
            provider.GetRequiredService<BiobankExtractionSchema>().Schema,
            options.BiobankDataPath));

        return services;
    }
}
