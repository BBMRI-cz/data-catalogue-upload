using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Uploader.Infrastructure.Persistence;

namespace Uploader.IntegrationTests;

/// <summary>An isolated in-memory SQLite database for one test (foreign keys enforced by EF Core).</summary>
internal sealed class SqliteDatabase : IDisposable
{
    private readonly SqliteConnection _connection;

    public SqliteDatabase()
    {
        _connection = new SqliteConnection("Filename=:memory:");
        _connection.Open();
    }

    public UploaderDbContext NewContext()
    {
        var options = new DbContextOptionsBuilder<UploaderDbContext>()
            .UseSqlite(_connection)
            .Options;

        var context = new UploaderDbContext(options);
        context.Database.EnsureCreated();
        return context;
    }

    /// <summary>
    /// A context over the schema the migrations build, rather than one built from the model, so a test
    /// can tell whether a migration creates what the repositories write.
    /// </summary>
    public UploaderDbContext NewMigratedContext()
    {
        var context = new UploaderDbContext(MigrationOptions());
        context.Database.Migrate();
        return context;
    }

    /// <summary>
    /// A context over the schema the migrations build up to and including <paramref name="migration"/>,
    /// so a test can put rows in the shape a later migration finds them in. Only raw SQL fits that
    /// schema; the model is the latest one.
    /// </summary>
    public UploaderDbContext NewContextMigratedTo(string migration)
    {
        var context = new UploaderDbContext(MigrationOptions());
        context.GetService<IMigrator>().Migrate(migration);
        return context;
    }

    private DbContextOptions<UploaderDbContext> MigrationOptions() =>
        new DbContextOptionsBuilder<UploaderDbContext>()
            .UseSqlite(_connection)

            // The migrations are generated for Postgres, so the model as SQLite maps it always differs
            // from their snapshot. Whether they match the model is checked against Npgsql instead.
            .ConfigureWarnings(warnings => warnings.Ignore(RelationalEventId.PendingModelChangesWarning))
            .Options;

    public void Dispose() => _connection.Dispose();
}
