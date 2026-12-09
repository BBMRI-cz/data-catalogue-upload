using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using SequencingApi.Application.Abstractions.DataSource;
using SequencingApi.Application.Abstractions.Extraction;
using SequencingApi.Application.Abstractions.Repositories;
using SequencingApi.Infrastructure.Configuration;
using SequencingApi.Infrastructure.DataSource.Mmci;
using SequencingApi.Infrastructure.Extraction;
using SequencingApi.Infrastructure.Persistence;

namespace SequencingApi.Infrastructure;

/// <summary>Composition of the sequencing_api infrastructure layer (EF Core, the data source, the target schema).</summary>
public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = SequencingOptions.FromConfiguration(configuration);
        services.AddSingleton(options);

        services.AddDbContext<SequencingDbContext>(db => db.UseNpgsql(options.ConnectionString));

        // The target schema extraction files are written against, loaded here so a schema that does not
        // load stops the host before it serves anything.
        services.AddSingleton<IExtractionSchema>(SequencingExtractionSchema.LoadEmbedded());

        // One repository per aggregate root, plus the cross-aggregate read models.
        services.AddScoped<ISequencingRunRepository, SqlSequencingRunRepository>();
        services.AddScoped<ILibraryRepository, SqlLibraryRepository>();
        services.AddScoped<IPredictiveMappingRepository, SqlPredictiveMappingRepository>();
        services.AddScoped<ISequencingReader, SqlSequencingReader>();
        services.AddScoped<ISequencingStatsReader, SqlSequencingStatsReader>();

        // What each ingest did, for GET /admin/ingest.
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IIngestRunRepository, SqlIngestRunRepository>();

        // The single data source for this facility; the ingestion handler reads it. Another facility
        // would supply its own adapter under DataSource/<Facility>/ and be registered here instead.
        services.AddSingleton<ISequencingDataSource>(_ => new MmciSequencingDataSource(
            options.SequencingDataPath,
            options.SequencingLibrariesPath,
            options.SequencingMappingTablePath));

        return services;
    }
}
