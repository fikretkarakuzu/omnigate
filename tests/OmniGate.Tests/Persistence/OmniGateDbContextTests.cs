using Microsoft.EntityFrameworkCore;
using Npgsql;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Tests.Persistence;

[Collection(PostgresCollection.Name)]
public class OmniGateDbContextTests(PostgresFixture postgres)
{
    [Fact]
    public async Task All_entities_round_trip()
    {
        var client = new ClientApiKey { Name = "client", KeyHash = new string('a', 64), KeyPrefix = "og-aaaaaaa" };
        var provider = new ProviderKey { Name = "mock-1", Provider = ProviderType.Mock, EncryptedApiKey = "payload" };
        var rule = new RoutingRule { Model = "gpt-test", Provider = ProviderType.Groq, Priority = 1 };
        var log = new RequestLog
        {
            ClientApiKeyId = client.Id,
            ProviderKeyId = provider.Id,
            Provider = ProviderType.Mock,
            Model = "gpt-test",
            StatusCode = 200,
        };

        await using (var db = postgres.CreateContext())
        {
            db.AddRange(client, provider, rule, log);
            await db.SaveChangesAsync();
        }

        await using var read = postgres.CreateContext();
        Assert.Equal(client.KeyHash, (await read.ClientApiKeys.SingleAsync(x => x.Id == client.Id)).KeyHash);
        Assert.Equal(ProviderType.Mock, (await read.ProviderKeys.SingleAsync(x => x.Id == provider.Id)).Provider);
        Assert.Equal(ProviderType.Groq, (await read.RoutingRules.SingleAsync(x => x.Id == rule.Id)).Provider);
        Assert.Equal(ProviderType.Mock, (await read.RequestLogs.SingleAsync(x => x.Id == log.Id)).Provider);
    }

    [Fact]
    public async Task Duplicate_client_key_hash_is_rejected()
    {
        await using var db = postgres.CreateContext();
        db.ClientApiKeys.AddRange(
            new ClientApiKey { Name = "one", KeyHash = new string('b', 64), KeyPrefix = "og-b" },
            new ClientApiKey { Name = "two", KeyHash = new string('b', 64), KeyPrefix = "og-b" });

        var error = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(PostgresErrorCodes.UniqueViolation, Assert.IsType<PostgresException>(error.InnerException).SqlState);
    }
}
