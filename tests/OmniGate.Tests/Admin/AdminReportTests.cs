using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Admin;

/// <summary>Statistics and log queries over request logs with known values.</summary>
[Collection(GatewayCollection.Name)]
public class AdminReportTests(GatewayFixture fixture)
{
    private static readonly Guid Client = Guid.NewGuid();

    [Fact]
    public async Task Stats_are_empty_but_valid_without_any_request()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);

        var stats = await GetAsync(gateway, "/admin/stats");

        Assert.Equal(0, stats.GetProperty("totalRequests").GetInt32());
        Assert.Equal(0, stats.GetProperty("cacheHitRate").GetDouble());
        Assert.Equal(0, stats.GetProperty("errorRate").GetDouble());
        Assert.Equal(JsonValueKind.Null, stats.GetProperty("p95LatencyMs").ValueKind);
        Assert.Equal(0, stats.GetProperty("providers").GetArrayLength());
    }

    [Fact]
    public async Task Stats_summarise_the_requested_period()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var busy = gateway.NewProviderKey(ProviderType.OpenAI, "busy");
        var idle = gateway.NewProviderKey(ProviderType.OpenAI, "idle");
        var deletedId = Guid.NewGuid();
        await gateway.SaveAsync(busy, idle);
        // Latencies 1 to 20 on the busy key: the 95th percentile is 19.
        await gateway.SaveAsync(Enumerable.Range(1, 20).Select(i => (object)NewLog(log =>
        {
            (log.Provider, log.ProviderKeyId, log.LatencyMs) = (ProviderType.OpenAI, busy.Id, i);
            (log.PromptTokens, log.CompletionTokens) = (10, i == 1 ? null : 5);
            log.StatusCode = i switch { 1 => 500, 2 => 400, 3 => RequestLog.ClientClosedRequest, _ => 200 };
        })).ToArray());
        await gateway.SaveAsync(
            NewLog(log => log.IsCacheHit = true),
            NewLog(log => log.IsCacheHit = true),
            NewLog(log => (log.StatusCode, log.Model) = (429, null)),
            NewLog(log => (log.Provider, log.ProviderKeyId, log.LatencyMs) = (ProviderType.Mock, deletedId, 7)),
            NewLog(log => log.CreatedAt = DateTimeOffset.UtcNow.AddHours(-30)));

        var day = await GetAsync(gateway, "/admin/stats");
        var twoDays = await GetAsync(gateway, "/admin/stats?hours=48");

        Assert.Equal(24, day.GetProperty("totalRequests").GetInt32());
        Assert.Equal(25, twoDays.GetProperty("totalRequests").GetInt32());
        Assert.Equal(2, day.GetProperty("cacheHits").GetInt32());
        Assert.Equal(2 / 24.0, day.GetProperty("cacheHitRate").GetDouble(), precision: 10);
        Assert.Equal(3, day.GetProperty("errors").GetInt32()); // 500, 400 and 429, but not the client that hung up
        Assert.Equal(3 / 24.0, day.GetProperty("errorRate").GetDouble(), precision: 10);
        Assert.Equal(19, day.GetProperty("p95LatencyMs").GetInt32());

        var providers = day.GetProperty("providers").EnumerateArray().ToList();
        Assert.Equal(["Mock", "OpenAI"], providers.Select(p => p.GetProperty("provider").GetString()));
        var deleted = Assert.Single(providers[0].GetProperty("keys").EnumerateArray());
        Assert.Equal(deletedId, deleted.GetProperty("id").GetGuid());
        Assert.Equal("Deleted", deleted.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, deleted.GetProperty("name").ValueKind);

        Assert.Equal(20, providers[1].GetProperty("requests").GetInt32());
        Assert.Equal(2, providers[1].GetProperty("errors").GetInt32());
        Assert.Equal(200, providers[1].GetProperty("promptTokens").GetInt32());
        Assert.Equal(95, providers[1].GetProperty("completionTokens").GetInt32());
        Assert.Equal(
            [("busy", 20, 19), ("idle", 0, null)],
            providers[1].GetProperty("keys").EnumerateArray().Select(k => (
                k.GetProperty("name").GetString(),
                k.GetProperty("requests").GetInt32(),
                k.GetProperty("p95LatencyMs").Deserialize<int?>())));
    }

    [Fact]
    public async Task Logs_are_paged_newest_first()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var now = DateTimeOffset.UtcNow;
        await gateway.SaveAsync(Enumerable.Range(1, 5)
            .Select(i => (object)NewLog(log => (log.LatencyMs, log.CreatedAt) = (i, now.AddMinutes(-i)))).ToArray());

        async Task<int[]> PageAsync(int page)
        {
            var body = await GetAsync(gateway, $"/admin/logs?page={page}&pageSize=2");
            Assert.Equal(5, body.GetProperty("total").GetInt32());
            return body.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("latencyMs").GetInt32()).ToArray();
        }

        Assert.Equal([1, 2], await PageAsync(1));
        Assert.Equal([3, 4], await PageAsync(2));
        Assert.Equal([5], await PageAsync(3));
        Assert.Empty(await PageAsync(4));
    }

    [Fact]
    public async Task Logs_can_be_filtered()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var client = new ClientApiKey { Name = "team-a", KeyHash = new string('a', 64), KeyPrefix = "og-aaaaaaa" };
        var key = gateway.NewProviderKey(ProviderType.Groq, "groq-1");
        await gateway.SaveAsync(
            client,
            key,
            NewLog(log => (log.LatencyMs, log.ClientApiKeyId) = (1, client.Id)),
            NewLog(log => (log.LatencyMs, log.Provider, log.ProviderKeyId) = (2, ProviderType.Groq, key.Id)),
            NewLog(log => (log.LatencyMs, log.Model, log.StatusCode) = (3, "other", 404)),
            NewLog(log => (log.LatencyMs, log.IsCacheHit) = (4, true)),
            NewLog(log => (log.LatencyMs, log.StatusCode) = (5, RequestLog.ClientClosedRequest)));

        foreach (var (query, expected) in new (string, int[])[]
        {
            ($"clientKeyId={client.Id}", [1]),
            ("provider=Groq", [2]),
            ($"providerKeyId={key.Id}", [2]),
            ("model=other", [3]),
            ("statusCode=404", [3]),
            ("errorsOnly=true", [3]),
            ("cacheHit=true", [4]),
            ("cacheHit=false", [1, 2, 3, 5]),
            ("model=test-model&statusCode=200&cacheHit=false", [1, 2]),
            ("model=nothing", []),
        })
        {
            var body = await GetAsync(gateway, $"/admin/logs?{query}");
            var found = body.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("latencyMs").GetInt32());
            Assert.Equal(expected, found.Order());
            Assert.Equal(expected.Length, body.GetProperty("total").GetInt32());
        }

        var named = (await GetAsync(gateway, $"/admin/logs?clientKeyId={client.Id}")).GetProperty("items")[0];
        Assert.Equal("team-a", named.GetProperty("clientKeyName").GetString());
        Assert.Equal(JsonValueKind.Null, named.GetProperty("providerKeyName").ValueKind);
        var routed = (await GetAsync(gateway, "/admin/logs?provider=Groq")).GetProperty("items")[0];
        Assert.Equal(("Groq", "groq-1"),
            (routed.GetProperty("provider").GetString(), routed.GetProperty("providerKeyName").GetString()));
    }

    [Theory]
    [InlineData("/admin/stats?hours=0")]
    [InlineData("/admin/stats?hours=721")]
    [InlineData("/admin/logs?page=0")]
    [InlineData("/admin/logs?page=100001")]
    [InlineData("/admin/logs?pageSize=201")]
    [InlineData("/admin/logs?provider=Nope")]
    [InlineData("/admin/logs?clientKeyId=abc")]
    public async Task Invalid_queries_are_rejected(string path)
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);

        using var response = await gateway.CreateAdminClient().GetAsync(path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    private static RequestLog NewLog(Action<RequestLog> configure)
    {
        var log = new RequestLog { ClientApiKeyId = Client, Model = "test-model", StatusCode = 200 };
        configure(log);
        return log;
    }

    private static async Task<JsonElement> GetAsync(GatewayHost gateway, string path) =>
        await gateway.CreateAdminClient().GetFromJsonAsync<JsonElement>(path);
}
