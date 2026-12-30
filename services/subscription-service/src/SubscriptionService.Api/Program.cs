using Consul;
using FluentValidation;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Prometheus;
using Microsoft.OpenApi.Models;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Serilog;
using Serilog.Formatting.Compact;
using SubscriptionService.Api.BackgroundServices;
using SubscriptionService.Api.Filters;
using SubscriptionService.Api.Middleware;
using SubscriptionService.Application.Behaviors;
using SubscriptionService.Application.Interfaces;
using SubscriptionService.Infrastructure;
using SubscriptionService.Infrastructure.Persistence;
using SubscriptionService.Infrastructure.Discovery;
using SubscriptionService.Infrastructure.Options;
using SubscriptionService.Api.Health;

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
        .Enrich.WithProperty("ServiceName", "subscription-service")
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
                    .AddService("subscription-service", serviceVersion: "1.0.0"))
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddEntityFrameworkCoreInstrumentation()
                .AddOtlpExporter(opts =>
                {
                    opts.Endpoint = new Uri(otelEndpoint);
                });
        });
}

// -------------------------------------------------------------------
// Services
// -------------------------------------------------------------------

// Controllers
builder.Services.AddControllers(options =>
{
    options.Filters.Add<ValidationFilter>();
});

// Swagger / OpenAPI
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(options =>
{
    options.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "StreamVault Subscription Service",
        Version = "v1",
        Description = "Subscription management, plans, payments, and billing for StreamVault."
    });
});

// MediatR
builder.Services.AddMediatR(cfg =>
{
    cfg.RegisterServicesFromAssembly(typeof(IPlanRepository).Assembly);
    cfg.AddOpenBehavior(typeof(ValidationBehavior<,>));
});

// FluentValidation
builder.Services.AddValidatorsFromAssembly(typeof(IPlanRepository).Assembly);

// AutoMapper
builder.Services.AddAutoMapper(typeof(IPlanRepository).Assembly);

// Typed configuration, validated at startup
builder.Services.AddOptions<RabbitMqOptions>()
    .BindConfiguration(RabbitMqOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();

// Infrastructure (EF Core, Repositories)
builder.Services.AddInfrastructure(builder.Configuration);

// Health checks
// Singleton: AddCheck<T> would create a new instance, and so a new RabbitMQ
// connection that nobody closes, for every probe.
builder.Services.AddSingleton<RabbitMqHealthCheck>();
builder.Services.AddHealthChecks()
    .AddNpgSql(
        builder.Configuration.GetConnectionString("DefaultConnection")
            ?? throw new InvalidOperationException("ConnectionStrings:DefaultConnection is required."),
        name: "postgresql",
        tags: new[] { "ready" })
	.AddCheck<RabbitMqHealthCheck>(
		name: "rabbitmq",
		tags: new[] { "ready" });

// Background services
builder.Services.AddOptions<OutboxProcessorOptions>()
    .BindConfiguration(OutboxProcessorOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddOptions<SubscriptionRenewalOptions>()
    .BindConfiguration(SubscriptionRenewalOptions.SectionName)
    .ValidateDataAnnotations()
    .ValidateOnStart();
builder.Services.AddHostedService<OutboxProcessorService>();
builder.Services.AddHostedService<SubscriptionRenewalService>();

// Consul service discovery
builder.Services.AddSingleton<IConsulClient, ConsulClient>(_ =>
    new ConsulClient(config =>
    {
        var consulAddress = builder.Configuration.GetValue<string>("Consul:Address")
            ?? throw new InvalidOperationException("Consul:Address is required.");
        config.Address = new Uri(consulAddress);
    }));

// -------------------------------------------------------------------
// App pipeline
// -------------------------------------------------------------------

var app = builder.Build();

// Auto-apply EF Core migrations and seed data (skip for testing environments)
if (!app.Environment.IsEnvironment("Testing"))
{
    using var scope = app.Services.CreateScope();
    var dbContext = scope.ServiceProvider.GetRequiredService<SubscriptionDbContext>();
    try
    {
        app.Logger.LogInformation("Applying database migrations...");
        await dbContext.Database.MigrateAsync();
        app.Logger.LogInformation("Database migrations applied successfully.");

        var seeder = scope.ServiceProvider.GetRequiredService<DbSeeder>();
        await seeder.SeedAsync();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "An error occurred while applying database migrations.");
        throw;
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(options =>
    {
        options.SwaggerEndpoint("/swagger/v1/swagger.json", "StreamVault Subscription Service v1");
    });
}

app.UseCorrelationId();
app.UseSerilogRequestLogging();
app.UseExceptionHandling();
app.UseHttpMetrics();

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

// -------------------------------------------------------------------
// Consul service registration (optional, non-blocking)
// -------------------------------------------------------------------
if (builder.Configuration.GetSection("Consul").Exists())
{
    var lifetime = app.Lifetime;
    var consulClient = app.Services.GetRequiredService<IConsulClient>();

    var registrationSettings = ConsulRegistrationSettings.FromConfiguration(builder.Configuration);
    var serviceName = registrationSettings.Name;
    var serviceId = $"{serviceName}-{Guid.NewGuid():N}";
    var registration = new AgentServiceRegistration
    {
        ID = serviceId,
        Name = registrationSettings.Name,
        Address = registrationSettings.Host,
        Port = registrationSettings.Port,
        Tags = new[] { "subscription", "billing", "api", "v1" },
        Check = new AgentServiceCheck
        {
            HTTP = registrationSettings.HealthCheckAddress,
            Interval = TimeSpan.FromSeconds(10),
            Timeout = TimeSpan.FromSeconds(5),
            DeregisterCriticalServiceAfter = TimeSpan.FromSeconds(60)
        }
    };

    lifetime.ApplicationStarted.Register(async () =>
    {
        try
        {
            await consulClient.Agent.ServiceRegister(registration);
            app.Logger.LogInformation(
                "Registered service '{ServiceName}' (ID: {ServiceId}) with Consul at {Address}:{Port}.",
                serviceName, serviceId, registrationSettings.Host, registrationSettings.Port);
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Failed to register with Consul. Service discovery may not work.");
        }
    });

    lifetime.ApplicationStopping.Register(async () =>
    {
        app.Logger.LogInformation("Graceful shutdown initiated — deregistering from Consul...");
        try
        {
            await consulClient.Agent.ServiceDeregister(serviceId);
            app.Logger.LogInformation("Consul deregistration complete for '{ServiceId}'.", serviceId);
        }
        catch (Exception ex)
        {
            app.Logger.LogWarning(ex, "Failed to deregister from Consul.");
        }
        app.Logger.LogInformation("Waiting for background services to stop...");
    });

    lifetime.ApplicationStopped.Register(() =>
    {
        app.Logger.LogInformation("Shutdown complete. All resources released.");
    });
}

await app.RunAsync();

// Expose partial class for integration tests with WebApplicationFactory
public partial class Program { }
