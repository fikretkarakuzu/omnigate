using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Domain.Interfaces;

namespace OmniGate.Tests.Gateway;

/// <summary>The real API running on its own PostgreSQL database and a freshly emptied Redis.</summary>
public sealed class GatewayHost : IAsyncDisposable
{
    public const string Model = "test-model";

    private readonly string _connectionString;
    private readonly WebApplicationFactory<Program> _factory;

    private GatewayHost(string connectionString, string redis, (string Key, string Value)[] settings)
    {
        _connectionString = connectionString;
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Postgres", connectionString);
            host.UseSetting("ConnectionStrings:Redis", redis);
            host.UseSetting("Encryption:MasterKey", Convert.ToBase64String(new byte[32]));
            host.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
            {
                host.UseSetting(key, value);
            }
        });
    }

    public IServiceProvider Services => _factory.Services;

    /// <param name="settings">Configuration overrides.</param>
    public static async Task<GatewayHost> StartAsync(GatewayFixture fixture, params (string Key, string Value)[] settings)
    {
        await fixture.Redis.FlushAsync();
        return new(await fixture.Postgres.CreateDatabaseAsync(), fixture.Redis.ConnectionString, settings);
    }

    /// <summary>A gateway where <see cref="Model"/> is served by a single provider key.</summary>
    public static async Task<GatewayHost> StartAsync(
        GatewayFixture fixture,
        ProviderType provider,
        string keyName = "primary",
        string? baseUrl = null,
        string? upstreamModel = null,
        params (string Key, string Value)[] settings)
    {
        var host = await StartAsync(fixture, settings);
        await host.SaveAsync(
            host.NewProviderKey(provider, keyName, baseUrl),
            new RoutingRule { Model = Model, Provider = provider, UpstreamModel = upstreamModel });
        return host;
    }

    public ProviderKey NewProviderKey(ProviderType provider, string name, string? baseUrl = null) => new()
    {
        Name = name,
        Provider = provider,
        BaseUrl = baseUrl,
        EncryptedApiKey = Services.GetRequiredService<ISecretProtector>().Encrypt($"secret-of-{name}"),
    };

    public async Task SaveAsync(params object[] entities)
    {
        await using var db = PostgresFixture.CreateContext(_connectionString);
        db.AddRange(entities);
        await db.SaveChangesAsync();
    }

    /// <summary>Stores a client key and returns its plaintext.</summary>
    public async Task<string> IssueClientKeyAsync(
        bool isActive = true, DateTimeOffset? expiresAt = null, int requestsPerMinute = 60)
    {
        var key = Services.GetRequiredService<IClientKeyService>().Generate();
        await SaveAsync(new ClientApiKey
        {
            Name = "test",
            KeyHash = key.Hash,
            KeyPrefix = key.Prefix,
            IsActive = isActive,
            ExpiresAt = expiresAt,
            RequestsPerMinute = requestsPerMinute,
        });
        return key.PlaintextKey;
    }

    public HttpClient CreateAnonymousClient() => _factory.CreateClient();

    public async Task<HttpClient> CreateClientAsync(int requestsPerMinute = 60)
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueClientKeyAsync(requestsPerMinute: requestsPerMinute));
        return client;
    }

    public ValueTask DisposeAsync() => _factory.DisposeAsync();
}

internal static class ChatClientExtensions
{
    /// <summary>Posts a chat completion and returns as soon as the response headers are available.</summary>
    public static Task<HttpResponseMessage> PostChatAsync(
        this HttpClient client,
        string json,
        string? mockFault = null,
        bool cache = false,
        CancellationToken cancellationToken = default)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/v1/chat/completions")
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (mockFault is not null)
        {
            request.Headers.Add("X-OmniGate-Mock-Fault", mockFault);
        }

        if (cache)
        {
            request.Headers.Add("X-OmniGate-Cache", "true");
        }

        return client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
    }
}
