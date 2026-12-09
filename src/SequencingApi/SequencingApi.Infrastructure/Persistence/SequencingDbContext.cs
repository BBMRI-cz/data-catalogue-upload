using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using SequencingApi.Infrastructure.Persistence.Entities;

namespace SequencingApi.Infrastructure.Persistence;

/// <summary>EF Core context for the sequencing_api database.</summary>
/// <remarks>
/// Six tables, each stored as an extraction file can read it: <c>sequencing_run</c> owning its
/// <c>run_sample</c>s, each with at most one <c>analysis</c>, which has at most one
/// <c>quality_metrics</c>; <c>library</c>, one row per row of the libraries table; and
/// <c>predictive_mapping</c>, the pseudonymizer's mapping as read. Snake_case table names with EF's
/// default column names — the same shape as <c>BiobankDbContext</c>.
/// <para>
/// Inside the run aggregate the keys are foreign keys and cascade. Between aggregates they are not:
/// a run-sample's pseudonym and library id are indexed references with no constraint, so ingest order
/// is never load-bearing, and a run-sample with no mapping entry or an unstored library still saves.
/// </para>
/// </remarks>
public sealed class SequencingDbContext : DbContext
{
    public SequencingDbContext(DbContextOptions<SequencingDbContext> options) : base(options)
    {
    }

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Source dates are zone-less calendar values; timestamp-without-time-zone accepts
        // DateTimeKind.Unspecified, unlike timestamptz which only accepts UTC.
        configurationBuilder.Properties<DateTime>().HaveColumnType("timestamp without time zone");
    }

    public DbSet<SequencingRunEntity> SequencingRuns => Set<SequencingRunEntity>();
    public DbSet<RunSampleEntity> RunSamples => Set<RunSampleEntity>();
    public DbSet<AnalysisEntity> Analyses => Set<AnalysisEntity>();
    public DbSet<QualityMetricsEntity> QualityMetrics => Set<QualityMetricsEntity>();
    public DbSet<LibraryEntity> Libraries => Set<LibraryEntity>();
    public DbSet<PredictiveMappingEntity> PredictiveMappings => Set<PredictiveMappingEntity>();
    public DbSet<IngestRunEntity> IngestRuns => Set<IngestRunEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<IngestRunEntity>(builder =>
        {
            builder.ToTable("ingest_run");
            builder.HasKey(run => run.Id);
        });

        // List<string> stored as a JSON text column (portable across PostgreSQL and SQLite), as
        // patient.AccessionNumbers is. Only for scalar lists: the genes, and the file names and roles.
        var jsonConverter = new ValueConverter<List<string>, string>(
            value => JsonSerializer.Serialize(value, (JsonSerializerOptions?)null),
            text => JsonSerializer.Deserialize<List<string>>(text, (JsonSerializerOptions?)null) ?? new List<string>());

        var jsonComparer = new ValueComparer<List<string>>(
            (left, right) => (left ?? new List<string>()).SequenceEqual(right ?? new List<string>()),
            value => value.Aggregate(0, (hash, item) => HashCode.Combine(hash, item.GetHashCode(StringComparison.Ordinal))),
            value => value.ToList());

        modelBuilder.Entity<SequencingRunEntity>(builder =>
        {
            builder.ToTable("sequencing_run");
            builder.HasKey(run => run.RunId);
            builder.HasIndex(run => run.RunDate);

            builder.HasMany(run => run.RunSamples)
                .WithOne()
                .HasForeignKey(runSample => runSample.RunId)
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<RunSampleEntity>(builder =>
        {
            builder.ToTable("run_sample");

            // The same invariant SequencingRunAggregate.Create guards: a sample folder appears at most
            // once in a run.
            builder.HasKey(runSample => new { runSample.RunId, runSample.PseudonymizedPredictiveNumber });

            // Indexed, not constrained: the mapping entry and the library are separate aggregate roots
            // saved independently, so requiring their rows to exist first would make ingest order
            // load-bearing. The pseudonym is the lookup's join from the mapping.
            builder.HasIndex(runSample => runSample.PseudonymizedPredictiveNumber);
            builder.HasIndex(runSample => runSample.LibraryId);

            builder.HasOne(runSample => runSample.Analysis)
                .WithOne()
                .HasForeignKey<AnalysisEntity>(analysis => new { analysis.RunId, analysis.PseudonymizedPredictiveNumber })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<AnalysisEntity>(builder =>
        {
            builder.ToTable("analysis");

            // Keyed on the owner's key: that is what makes it one-to-one rather than one-to-many.
            builder.HasKey(analysis => new { analysis.RunId, analysis.PseudonymizedPredictiveNumber });
            builder.Property(analysis => analysis.FileNames).HasConversion(jsonConverter, jsonComparer);
            builder.Property(analysis => analysis.FileRoles).HasConversion(jsonConverter, jsonComparer);

            builder.HasOne(analysis => analysis.Quality)
                .WithOne()
                .HasForeignKey<QualityMetricsEntity>(quality => new { quality.RunId, quality.PseudonymizedPredictiveNumber })
                .OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<QualityMetricsEntity>(builder =>
        {
            builder.ToTable("quality_metrics");
            builder.HasKey(quality => new { quality.RunId, quality.PseudonymizedPredictiveNumber });
        });

        modelBuilder.Entity<LibraryEntity>(builder =>
        {
            builder.ToTable("library");
            builder.HasKey(library => library.LibraryId);
            builder.Property(library => library.Genes).HasConversion(jsonConverter, jsonComparer);
        });

        modelBuilder.Entity<PredictiveMappingEntity>(builder =>
        {
            builder.ToTable("predictive_mapping");
            builder.HasKey(mapping => mapping.PseudonymizedPredictiveNumber);

            // The uploader's only entry point is by predictive number, so this lookup is the hot path.
            // Not unique: two pseudonyms can carry the same number. The normalized form is what a
            // lookup compares; the raw number stays indexed for the ones that have no normalized form.
            builder.HasIndex(mapping => mapping.NormalizedPredictiveNumber);
            builder.HasIndex(mapping => mapping.PredictiveNumber);
        });
    }
}
