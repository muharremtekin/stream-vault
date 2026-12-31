using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using SubscriptionService.Infrastructure.Persistence;
using SubscriptionService.Infrastructure.Persistence.Repositories;
using Testcontainers.PostgreSql;
using Xunit;

namespace SubscriptionService.UnitTests.Integration;

// Needs Docker: only a real PostgreSQL runs the migrations and the raw nextval query.
public class InvoiceRepositoryPostgresTests : IAsyncLifetime
{
    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public Task InitializeAsync() => _postgres.StartAsync();

    public Task DisposeAsync() => _postgres.DisposeAsync().AsTask();

    [Fact]
    public async Task GenerateInvoiceNumberAsync_WithPostgres_ReturnsNextSequenceValue()
    {
        var options = new DbContextOptionsBuilder<SubscriptionDbContext>()
            .UseNpgsql(_postgres.GetConnectionString())
            .Options;
        await using var context = new SubscriptionDbContext(options);
        await context.Database.MigrateAsync();
        var repository = new InvoiceRepository(context);

        var first = await repository.GenerateInvoiceNumberAsync();
        var second = await repository.GenerateInvoiceNumberAsync();

        first.Should().MatchRegex(@"^INV-\d{8}-000001$");
        second.Should().MatchRegex(@"^INV-\d{8}-000002$");
    }
}
