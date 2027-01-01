using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OmniGate.Application.Chat;
using OmniGate.Application.Providers;
using OmniGate.Application.Routing;
using OmniGate.Domain.Interfaces;
using OmniGate.Infrastructure.Persistence;
using OmniGate.Infrastructure.Providers;
using OmniGate.Infrastructure.Security;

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

    /// <summary>Chat completion proxying. Requires persistence and security to be registered as well.</summary>
    public static IServiceCollection AddOmniGateProxy(this IServiceCollection services)
    {
        services.AddScoped<IGatewayStore, EfGatewayStore>();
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
