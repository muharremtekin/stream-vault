using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using UserService.Application.Commands.RegisterUser;
using UserService.Application.DTOs;
using UserService.Application.Interfaces;
using UserService.Infrastructure.Messaging;
using UserService.Infrastructure.Persistence;

namespace UserService.IntegrationTests;

public class CustomWebApplicationFactory : WebApplicationFactory<Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // appsettings.json leaves the secret empty on purpose
        builder.UseSetting("Jwt:Secret", "integration-test-secret-of-at-least-32-bytes");

        builder.ConfigureServices(services =>
        {
            // No test may reach a real RabbitMQ
            services.RemoveAll<IRabbitMqPublisher>();
            services.AddSingleton<IRabbitMqPublisher, NoOpRabbitMqPublisher>();
            services.Remove(services.Single(
                d => d.ImplementationType == typeof(SubscriptionSyncConsumer)));

            // Remove the existing DbContext registration
            var descriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(DbContextOptions<UserDbContext>));

            if (descriptor is not null)
            {
                services.Remove(descriptor);
            }

            // EF Core 9 and newer keep the provider (UseNpgsql) in a registration of its own
            services.RemoveAll<IDbContextOptionsConfiguration<UserDbContext>>();

            // Remove the existing DbContext registration
            var dbContextDescriptor = services.SingleOrDefault(
                d => d.ServiceType == typeof(UserDbContext));

            if (dbContextDescriptor is not null)
            {
                services.Remove(dbContextDescriptor);
            }

            // Add in-memory database for testing (name outside lambda so all scopes share it)
            var dbName = "TestDatabase_" + Guid.NewGuid();
            services.AddDbContext<UserDbContext>(options =>
            {
                options.UseInMemoryDatabase(dbName);
            });

            // Ensure the database is created
            var sp = services.BuildServiceProvider();
            using var scope = sp.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<UserDbContext>();
            db.Database.EnsureCreated();
        });

        builder.UseEnvironment("Testing");
    }

    /// <summary>
    /// Registers a new user and returns a client that sends that user's access token.
    /// </summary>
    public async Task<(HttpClient Client, Guid UserId)> CreateClientForNewUserAsync()
    {
        var client = CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/register",
            new RegisterUserCommand($"user_{Guid.NewGuid():N}@example.com", "P@ssword123!"));
        response.EnsureSuccessStatusCode();

        var auth = await response.Content.ReadFromJsonAsync<AuthResponseDto>();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", auth!.AccessToken);

        return (client, auth.User.Id);
    }

    private sealed class NoOpRabbitMqPublisher : IRabbitMqPublisher
    {
        public Task PublishAsync(
            string exchange,
            string routingKey,
            string payload,
            CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
