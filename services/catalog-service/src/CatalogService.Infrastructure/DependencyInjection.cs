using CatalogService.Application.Events;
using CatalogService.Application.Interfaces;
using CatalogService.Infrastructure.Messaging;
using CatalogService.Infrastructure.Persistence;
using CatalogService.Infrastructure.Persistence.Repositories;
using CatalogService.Infrastructure.Seed;
using CatalogService.Infrastructure.Telemetry;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using CatalogService.Infrastructure.Options;
using MongoDB.Driver;

namespace CatalogService.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddInfrastructure(this IServiceCollection services)
    {
        // BsonClassMap configuration (must run before any MongoDB operations)
        BsonMappingConfiguration.Configure();

        // MongoDB configuration
        services.AddSingleton<IMongoClient>(sp =>
        {
            var options = sp.GetRequiredService<IOptions<MongoDbOptions>>().Value;
            var clientSettings = MongoClientSettings.FromConnectionString(options.ConnectionString);
            clientSettings.ClusterConfigurator = cb =>
                cb.Subscribe(new MongoActivityEventSubscriber());
            return new MongoClient(clientSettings);
        });

        services.AddSingleton(sp =>
        {
            var client = sp.GetRequiredService<IMongoClient>();
            var options = sp.GetRequiredService<IOptions<MongoDbOptions>>().Value;
            return client.GetDatabase(options.DatabaseName);
        });

        services.AddSingleton<CatalogDbContext>();

        // Repositories
        services.AddScoped<IMovieRepository, MovieRepository>();
        services.AddScoped<ISeriesRepository, SeriesRepository>();
        services.AddScoped<IGenreRepository, GenreRepository>();
        services.AddScoped<IOutboxRepository, OutboxRepository>();

        // Seeder
        services.AddTransient<CatalogSeeder>();

        // RabbitMQ
        services.AddSingleton<IEventPublisher, RabbitMqPublisher>();
        services.AddHostedService<EncodingResultConsumer>();
        services.AddHostedService<OutboxProcessor>();

        return services;
    }
}
