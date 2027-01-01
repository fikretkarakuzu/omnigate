using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Domain.Interfaces;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Tests.Gateway;

/// <summary>The real API running on its own PostgreSQL database and a freshly emptied Redis.</summary>
public sealed class GatewayHost : IAsyncDisposable
{
    public const string Model = "test-model";

    private const string AdminKey = "admin-key-for-tests-0123456789abcdef";

    private readonly WebApplicationFactory<Program> _factory;

    private GatewayHost(string postgres, GatewayFixture fixture, (string Key, string Value)[] settings)
    {
        PostgresConnectionString = postgres;
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Postgres", postgres);
            host.UseSetting("ConnectionStrings:Redis", fixture.Redis.ConnectionString);
            host.UseSetting("ConnectionStrings:RabbitMq", fixture.RabbitMq.ConnectionString);
            host.UseSetting("Admin:ApiKey", AdminKey);
            host.UseSetting("Encryption:MasterKey", Convert.ToBase64String(new byte[32]));
            host.UseEnvironment("Testing");
            foreach (var (key, value) in settings)
            {
                host.UseSetting(key, value);
            }
        });
    }

    public string PostgresConnectionString { get; }

    public IServiceProvider Services => _factory.Services;

    /// <param name="settings">Configuration overrides.</param>
    public static async Task<GatewayHost> StartAsync(GatewayFixture fixture, params (string Key, string Value)[] settings)
    {
        await fixture.Redis.FlushAsync();
        return new(await fixture.Postgres.CreateDatabaseAsync(), fixture, settings);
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

    public OmniGateDbContext CreateDbContext() => PostgresFixture.CreateContext(PostgresConnectionString);

    public async Task SaveAsync(params object[] entities)
    {
        await using var db = CreateDbContext();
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

    public HttpClient CreateAdminClient()
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Add("X-Admin-Key", AdminKey);
        return client;
    }

    public async Task<HttpClient> CreateClientAsync(int requestsPerMinute = 60)
    {
        var client = CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await IssueClientKeyAsync(requestsPerMinute: requestsPerMinute));
        return client;
    }

    public async ValueTask DisposeAsync()
    {
        await _factory.DisposeAsync();
        // Each host has its own database and therefore its own connection pool. Idle connections would outlive
        // the test by minutes and, over a full run, use up the 100 connections the container allows.
        await using var connection = new NpgsqlConnection(PostgresConnectionString);
        NpgsqlConnection.ClearPool(connection);
    }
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
