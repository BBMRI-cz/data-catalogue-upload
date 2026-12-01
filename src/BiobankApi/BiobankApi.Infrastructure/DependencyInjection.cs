using BiobankApi.Application.Abstractions.Export;
using BiobankApi.Application.Abstractions.Extraction;
using BiobankApi.Application.Abstractions.Repositories;
using BiobankApi.Infrastructure.Configuration;
using BiobankApi.Infrastructure.Extraction;
using BiobankApi.Infrastructure.Persistence;
using BiobankApi.Infrastructure.Xml;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace BiobankApi.Infrastructure;

/// <summary>Composition of the biobank_api infrastructure layer (EF Core, repository, XML parser, target schema).</summary>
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

        // The single export source for this biobank; the ingestion handler reads it.
        services.AddSingleton<IPatientExportSource>(_ => new XmlExportParser(options.BiobankXmlExportPath));

        // The target schema this API publishes for extraction files, loaded here so that a schema that does
        // not load throws while the host is being built, before it serves anything.
        services.AddSingleton<IExtractionSchema>(BiobankExtractionSchema.LoadEmbedded());

        return services;
    }
}
