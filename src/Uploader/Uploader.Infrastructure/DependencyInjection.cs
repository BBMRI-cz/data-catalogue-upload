using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Uploader.Application.Abstractions;
using Uploader.Infrastructure.MappingFiles;
using Uploader.Infrastructure.Configuration;
using Uploader.Infrastructure.Http;
using Uploader.Infrastructure.Persistence;
using Uploader.Infrastructure.Pseudonymization;

namespace Uploader.Infrastructure;

/// <summary>Composition of the uploader infrastructure layer (EF Core, repositories, HTTP gateways).</summary>
public static class DependencyInjection
{
    private static readonly TimeSpan HttpTimeout = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        var options = UploaderOptions.FromConfiguration(configuration);
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);

        services.AddDbContext<UploaderDbContext>(db => db.UseNpgsql(options.ConnectionString));

        // Scoped, like the repositories: it writes newly minted pseudonyms through the same
        // DbContext the rest of the run uses.
        services.AddScoped<IPseudonymMap>(provider => new PseudonymStore(
            provider.GetRequiredService<UploaderDbContext>(),
            provider.GetRequiredService<TimeProvider>(),
            options.PseudonymPrefix));

        services.AddSingleton(new CatalogueStudy(options.CatalogueStudyId, options.CatalogueStudyName));

        // The mapping file on disk stands in for the approval tool: read fresh at every sync, so a
        // change merged and pulled reaches the next one. See docs/ontology-mapping.md.
        var mappingFile = options.MappingFile ?? throw new InvalidOperationException(
            "UPLOADER_MAPPING_FILE is not set: the uploader resolves ontology terms through the mapping file, "
            + "and needs its path (mapping-files/mmci.json for MMCI).");
        services.AddSingleton<IMappingFileProvider>(new MappingFileOnDisk(mappingFile));

        services.AddScoped<ISyncStateRepository, SyncStateRepository>();
        services.AddScoped<ISyncRunRepository, SyncRunRepository>();
        services.AddScoped<IUnmappedValueRepository, SqlUnmappedValueRepository>();

        AddSourceClient(services, HttpSourceDataGateway.BiobankClient, options.BiobankApiUrl);
        AddSourceClient(services, HttpSourceDataGateway.RadiologyClient, options.RadiologyApiUrl);
        AddSourceClient(services, HttpSourceDataGateway.SequencingClient, options.SequencingApiUrl);
        AddSourceClient(services, HttpSourceDataGateway.WsiClient, options.WsiApiUrl);
        AddSourceClient(services, Emx2Client.CatalogueClient, options.CatalogueApiUrl);

        services.AddSingleton<ISourceDataGateway, HttpSourceDataGateway>();
        services.AddSingleton<Emx2Client>();

        // Scoped, so a run reads the column layout and each ontology once and reuses them for
        // every row rather than asking again per patient.
        services.AddScoped<Emx2Schema>();
        services.AddScoped<ICatalogueGateway, Emx2CatalogueGateway>();

        return services;
    }

    /// <summary>
    /// Registers a named client, unless the URL is blank - a source with no URL is not deployed for
    /// this biobank, so there is nothing to register and nothing will be contacted.
    /// </summary>
    private static void AddSourceClient(IServiceCollection services, string name, string baseUrl)
    {
        if (!HttpSourceDataGateway.IsConfigured(baseUrl))
        {
            return;
        }

        services.AddHttpClient(name, client =>
        {
            client.BaseAddress = new Uri(baseUrl);
            client.Timeout = HttpTimeout;
        });
    }
}
