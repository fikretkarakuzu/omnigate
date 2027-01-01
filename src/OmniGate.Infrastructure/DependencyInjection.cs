using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OmniGate.Application.Caching;
using OmniGate.Application.Chat;
using OmniGate.Application.Providers;
using OmniGate.Application.RateLimiting;
using OmniGate.Application.Routing;
using OmniGate.Application.Telemetry;
using OmniGate.Domain.Interfaces;
using OmniGate.Infrastructure.Messaging;
using OmniGate.Infrastructure.Persistence;
using OmniGate.Infrastructure.Providers;
using OmniGate.Infrastructure.Redis;
using OmniGate.Infrastructure.Security;
using StackExchange.Redis;

namespace OmniGate.Infrastructure;

public static class DependencyInjection
{
    public static IServiceCollection AddOmniGatePersistence(this IServiceCollection services)
    {
        // Resolved lazily so configuration added late (e.g. by test hosts) is honoured.
        return services.AddDbContext<OmniGateDbContext>((provider, options) =>
            options.UseNpgsql(
                provider.GetRequiredService<IConfiguration>().GetConnectionString("Postgres")
                ?? throw new InvalidOperationException("ConnectionStrings:Postgres is not configured.")));
    }

    /// <summary>Rate limits, prompt cache and provider key cooldowns.</summary>
    public static IServiceCollection AddOmniGateRedis(this IServiceCollection services)
    {
        services.AddSingleton<IConnectionMultiplexer>(provider =>
        {
            var connectionString = provider.GetRequiredService<IConfiguration>().GetConnectionString("Redis")
                ?? throw new InvalidOperationException("ConnectionStrings:Redis is not configured.");
            // The leading settings are defaults that the connection string can override.
            var options = ConfigurationOptions.Parse("abortConnect=false,asyncTimeout=1000," + connectionString);
            // Requests must not queue up behind a reconnect; see FailOpenRedis.
            options.BacklogPolicy = BacklogPolicy.FailFast;
            return ConnectionMultiplexer.Connect(options);
        });
        services.AddSingleton<FailOpenRedis>();
        services.AddSingleton<IRateLimiter, RedisRateLimiter>();
        services.AddSingleton<IPromptCache, RedisPromptCache>();
        services.AddSingleton<IKeyPoolState, RedisKeyPoolState>();
        return services;
    }

    public static IServiceCollection AddOmniGateSecurity(this IServiceCollection services)
    {
        services.AddOptions<EncryptionOptions>()
            .BindConfiguration(EncryptionOptions.SectionName)
            .Validate(o => o.IsValid(), "Encryption:MasterKey must be a base64-encoded 32-byte key.")
            .ValidateOnStart();
        services.AddSingleton<ISecretProtector, AesGcmSecretProtector>();
        services.AddSingleton<IClientKeyService, Sha256ClientKeyService>();
        return services;
    }

    /// <summary>Publishes a <see cref="RequestCompletedEvent"/> for every request given to <see cref="IRequestTelemetry"/>.</summary>
    public static IServiceCollection AddOmniGateTelemetryPublisher(this IServiceCollection services)
    {
        services.AddMassTransit(bus =>
        {
            bus.DisableUsageTelemetry();
            bus.ConfigureHealthCheckOptions(health =>
            {
                health.Name = "rabbitmq";
                // The gateway keeps serving without RabbitMQ, so an outage must not take it out of load balancing.
                health.MinimalFailureStatus = HealthStatus.Degraded;
            });
            bus.UsingRabbitMq((context, rabbit) =>
            {
                rabbit.UseOmniGateTopology(context);
                // Declared here too, so that events are kept even if no worker has ever connected.
                rabbit.Publish<RequestCompletedEvent>(message => message.BindQueue(
                    RabbitMqTopology.RequestCompleted, RabbitMqTopology.RequestCompleted));
            });
        });

        // Registered after the bus: services stop in reverse order, and the publisher needs the bus to drain.
        services.AddSingleton<RequestTelemetryPublisher>();
        services.AddSingleton<IRequestTelemetry>(provider => provider.GetRequiredService<RequestTelemetryPublisher>());
        services.AddHostedService(provider => provider.GetRequiredService<RequestTelemetryPublisher>());
        return services;
    }

    /// <summary>Chat completion proxying. Requires persistence, Redis and security to be registered as well.</summary>
    public static IServiceCollection AddOmniGateProxy(this IServiceCollection services)
    {
        services.AddScoped<IGatewayStore, EfGatewayStore>();
        services.AddOptions<PromptCacheOptions>()
            .BindConfiguration(PromptCacheOptions.SectionName)
            .Validate(o => o.IsValid(), "PromptCache: Ttl must be at least 1 second and MaxResponseBytes positive.")
            .ValidateOnStart();
        services.AddOptions<FailoverOptions>()
            .BindConfiguration(FailoverOptions.SectionName)
            .Validate(
                o => o.IsValid(),
                "Failover: MaxAttempts must be positive, Cooldown at least 1 second and MaxCooldown no shorter than Cooldown.")
            .ValidateOnStart();
        services.AddScoped<RequestTrace>();
        services.AddScoped<ProviderRouter>();
        services.AddScoped<ChatCompletionService>();
        services.AddSingleton<ILlmProviderAdapter, MockProvider>();
        services.AddHttpClient<ILlmProviderAdapter, OpenAiCompatibleAdapter>(http =>
            {
                // Covers the wait for response headers only; long non-streaming completions need minutes.
                http.Timeout = TimeSpan.FromMinutes(5);
            })
            .RedactLoggedHeaders(["Authorization"]);
        return services;
    }
}
