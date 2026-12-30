using CatalogService.Api.Middleware;
using CatalogService.Application.Behaviors;
using CatalogService.Application.Commands.CreateMovie;
using CatalogService.Application.Mappings;
using CatalogService.Infrastructure;
using CatalogService.Infrastructure.Seed;
using Consul;
using FluentValidation;
using FluentValidation.AspNetCore;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Prometheus;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;
using CatalogService.Api.Discovery;
using CatalogService.Infrastructure.Discovery;
using CatalogService.Infrastructure.Options;

var builder = WebApplication.CreateBuilder(args);

// Graceful shutdown timeout
builder.Services.Configure<HostOptions>(opts =>
{
    opts.ShutdownTimeout = TimeSpan.FromSeconds(30);
});

// Serilog
builder.Host.UseSerilog((context, loggerConfig) =>
{
    loggerConfig
        .ReadFrom.Configuration(context.Configuration)
        .Enrich.FromLogContext()
        .Enrich.WithProperty("ServiceName", "catalog-service")
        .WriteTo.Console(new RenderedCompactJsonFormatter());
});

// OpenTelemetry
if (builder.Configuration.GetValue<bool>("OpenTelemetry:Enabled"))
{
    var otelEndpoint = builder.Configuration["OpenTelemetry:Endpoint"]
        ?? throw new InvalidOperationException("OpenTelemetry:Endpoint is required when tracing is enabled.");

    builder.Services.AddOpenTelemetry()
        .WithTracing(tracing =>
        {
            tracing
                .SetResourceBuilder(ResourceBuilder.CreateDefault()
                    .AddService("catalog-service", serviceVersion: "1.0.0"))
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddSource("MongoDB.Driver")
                .AddOtlpExporter(opts =>
                {
                    opts.Endpoint = new Uri(otelEndpoint);
                });
        });
}

// ---------------------------------------------------------------------------
// Services
// ---------------------------------------------------------------------------

// Controllers
builder.Services.AddControllers();

// Swagger / OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new Microsoft.OpenApi.Models.OpenApiInfo
    {
        Title = "StreamVault Catalog Service",
        Version = "v1",
        Description = "Catalog microservice for StreamVault streaming platform."
    });
});

// MediatR
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssemblyContaining<CreateMovieCommand>();
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
});

// AutoMapper
builder.Services.AddAutoMapper(typeof(MappingProfile).Assembly);

// FluentValidation
builder.Services.AddFluentValidationAutoValidation();
builder.Services.AddValidatorsFromAssemblyContaining<CreateMovieValidator>();

// Typed configuration, validated at startup
builder.Services.AddOptions<RabbitMqOptions>()
    .BindConfiguration(RabbitMqOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<MongoDbOptions>()
    .BindConfiguration(MongoDbOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Infrastructure (MongoDB, Repositories)
builder.Services.AddInfrastructure();

// Consul service discovery
builder.Services.AddSingleton<IConsulClient, ConsulClient>(sp =>
    new ConsulClient(config =>
    {
        var consulAddress = builder.Configuration.GetValue<string>("Consul:Address")
            ?? throw new InvalidOperationException("Consul:Address is required.");
        config.Address = new Uri(consulAddress);
    }));
if (builder.Configuration.GetSection("Consul").Exists())
{
    builder.Services.AddSingleton(ConsulRegistrationSettings.FromConfiguration(builder.Configuration));
    builder.Services.AddHostedService<ConsulRegistrationService>();
}

// Health checks
builder.Services.AddHealthChecks()
    .AddMongoDb(
        builder.Configuration.GetValue<string>("MongoDB:ConnectionString")
            ?? throw new InvalidOperationException("MongoDB:ConnectionString is required."),
        name: "mongodb",
        tags: new[] { "ready" });

var app = builder.Build();

// ---------------------------------------------------------------------------
// Pipeline
// ---------------------------------------------------------------------------

app.UseCorrelationId();
app.UseSerilogRequestLogging();
// Before exception handling, otherwise its error responses are counted as 200
app.UseHttpMetrics();
app.UseExceptionHandling();

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "Catalog Service v1");
    });
}

app.UseAuthorization();

app.MapControllers();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});
app.MapHealthChecks("/health/startup", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready")
});
app.MapHealthChecks("/health", new HealthCheckOptions { Predicate = _ => false });
app.MapMetrics();

// ---------------------------------------------------------------------------
// Seed data on startup
// ---------------------------------------------------------------------------
using (var scope = app.Services.CreateScope())
{
    var seeder = scope.ServiceProvider.GetRequiredService<CatalogSeeder>();
    await seeder.SeedAsync();
}

app.Lifetime.ApplicationStopped.Register(() =>
{
    app.Logger.LogInformation("Shutdown complete. All resources released.");
});

await app.RunAsync();
