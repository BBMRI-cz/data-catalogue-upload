using Microsoft.EntityFrameworkCore;
using SequencingApi.Infrastructure.Persistence;
using Xunit;

namespace SequencingApi.IntegrationTests;

/// <summary>
/// The deployed sequencing_api builds its schema from the migrations (<c>RUN_MIGRATIONS</c>), while every
/// other test here builds it from the model. This closes that gap: a model change without its migration
/// fails here rather than on the server.
/// </summary>
public sealed class MigrationTests
{
    [Fact]
    public void TheMigrationsMatchTheModel()
    {
        using var context = new SequencingDbContext(
            new DbContextOptionsBuilder<SequencingDbContext>().UseNpgsql("Host=unused").Options);

        Assert.False(context.Database.HasPendingModelChanges(), "The sequencing model has changes no migration applies.");
    }
}
