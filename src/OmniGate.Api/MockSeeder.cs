using Microsoft.EntityFrameworkCore;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Domain.Interfaces;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Api;

/// <summary>
/// Backs the <c>seed</c> command: makes the model <c>mock-gpt</c> usable and issues a fresh client key.
/// </summary>
public static class MockSeeder
{
    public const string Model = "mock-gpt";
    private const string ProviderKeyName = "mock-primary";

    /// <returns>The plaintext client key, which cannot be recovered later.</returns>
    public static async Task<string> SeedAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<OmniGateDbContext>();
        var secrets = scope.ServiceProvider.GetRequiredService<ISecretProtector>();
        var clientKey = scope.ServiceProvider.GetRequiredService<IClientKeyService>().Generate();

        if (!await db.ProviderKeys.AnyAsync(x => x.Name == ProviderKeyName))
        {
            db.ProviderKeys.Add(new ProviderKey
            {
                Name = ProviderKeyName,
                Provider = ProviderType.Mock,
                EncryptedApiKey = secrets.Encrypt("mock"),
            });
        }

        if (!await db.RoutingRules.AnyAsync(x => x.Model == Model))
        {
            db.RoutingRules.Add(new RoutingRule { Model = Model, Provider = ProviderType.Mock });
        }

        db.ClientApiKeys.Add(new ClientApiKey { Name = "seeded", KeyHash = clientKey.Hash, KeyPrefix = clientKey.Prefix });
        await db.SaveChangesAsync();
        return clientKey.PlaintextKey;
    }
}
