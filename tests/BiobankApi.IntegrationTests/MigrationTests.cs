using BiobankApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace BiobankApi.IntegrationTests;

/// <summary>
/// The deployed biobank_api builds its schema from the migrations (<c>RUN_MIGRATIONS</c>), while every
/// other test here builds it from the model. This closes that gap: a model change without its migration
/// fails here rather than on the server.
/// </summary>
public sealed class MigrationTests
{
    [Fact]
    public void TheMigrationsMatchTheModel()
    {
        using var context = new BiobankDbContext(
            new DbContextOptionsBuilder<BiobankDbContext>().UseNpgsql("Host=unused").Options);

        Assert.False(context.Database.HasPendingModelChanges(), "The biobank model has changes no migration applies.");
    }
}
