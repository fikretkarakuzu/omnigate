using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Tests.Gateway;

[Collection(GatewayCollection.Name)]
public class FailoverTests(GatewayFixture fixture)
{
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hi"}]}""";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Theory]
    [InlineData("bad-429", false, 5)] // the mock sends Retry-After: 5
    [InlineData("bad-429", true, 5)]
    [InlineData("bad-500", false, 30)] // default cooldown
    [InlineData("bad-500", true, 30)]
    public async Task Failing_key_is_rested_while_clients_only_see_success(string badName, bool stream, int cooldownSeconds)
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var bad = gateway.NewProviderKey(ProviderType.Mock, badName);
        var good = gateway.NewProviderKey(ProviderType.Mock, "good");
        await gateway.SaveAsync(bad, good, Rule(ProviderType.Mock));
        var client = await gateway.CreateClientAsync();

        // Rotation reaches the failing key within two requests.
        for (var i = 0; i < 3; i++)
        {
            using var response = await client.PostChatAsync(stream ? Chat.Replace("}]", "}],\"stream\":true") : Chat);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Contains(stream ? "data: [DONE]" : "Mock response to: hi", await response.Content.ReadAsStringAsync());
        }

        var cooldown = await CooldownAsync(bad);
        Assert.NotNull(cooldown);
        Assert.InRange(cooldown.Value.TotalSeconds, cooldownSeconds - 4, cooldownSeconds);
        Assert.Null(await CooldownAsync(good));
    }

    [Fact]
    public async Task Fallback_provider_takes_over_when_the_primary_pool_fails()
    {
        var primaryCalls = 0;
        await using var upstream = await UpstreamServer.StartAsync(context =>
        {
            Interlocked.Increment(ref primaryCalls);
            context.Response.StatusCode = 503;
            return Task.CompletedTask;
        });
        await using var gateway = await GatewayHost.StartAsync(fixture);
        await gateway.SaveAsync(
            gateway.NewProviderKey(ProviderType.OpenAI, "primary-1", upstream.Urls.First()),
            gateway.NewProviderKey(ProviderType.OpenAI, "primary-2", upstream.Urls.First()),
            gateway.NewProviderKey(ProviderType.Mock, "fallback"),
            Rule(ProviderType.OpenAI),
            new RoutingRule
            {
                Model = GatewayHost.Model, Provider = ProviderType.Mock, Priority = 1, UpstreamModel = "fallback-model",
            });
        var client = await gateway.CreateClientAsync();

        for (var i = 0; i < 2; i++)
        {
            using var response = await client.PostChatAsync(Chat);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("fallback-model", body.GetProperty("model").GetString());
        }

        // The second request went straight to the fallback because both primary keys were resting.
        Assert.Equal(2, primaryCalls);
    }

    [Theory]
    [InlineData(5, 3)] // every key once
    [InlineData(2, 2)] // stops at the configured limit
    public async Task Attempts_are_bounded_when_every_key_fails(int maxAttempts, int expectedCalls)
    {
        var calls = new ConcurrentBag<string>();
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            calls.Add(context.Request.Headers.Authorization!);
            context.Response.StatusCode = 500;
            await context.Response.WriteAsync("upstream says no");
        });
        await using var gateway = await GatewayHost.StartAsync(fixture, ("Failover:MaxAttempts", maxAttempts.ToString()));
        await gateway.SaveAsync(
            gateway.NewProviderKey(ProviderType.OpenAI, "a", upstream.Urls.First()),
            gateway.NewProviderKey(ProviderType.OpenAI, "b", upstream.Urls.First()),
            gateway.NewProviderKey(ProviderType.OpenAI, "c", upstream.Urls.First()),
            Rule(ProviderType.OpenAI));
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(Chat);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("upstream says no", await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedCalls, calls.Count);
        Assert.Equal(expectedCalls, calls.Distinct().Count());
    }

    [Fact]
    public async Task Resting_key_is_not_called_until_its_cooldown_ends()
    {
        var calls = 0;
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                context.Response.StatusCode = 429;
                context.Response.Headers.RetryAfter = "2";
                return;
            }

            await context.Response.WriteAsJsonAsync(new { id = "recovered" });
        });
        await using var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        using var limited = await client.PostChatAsync(Chat);
        using var resting = await client.PostChatAsync(Chat);

        Assert.Equal(HttpStatusCode.TooManyRequests, limited.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, resting.StatusCode);
        Assert.Contains("no_provider_available", await resting.Content.ReadAsStringAsync());
        Assert.InRange(resting.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 2);
        Assert.Equal(1, calls);

        await Task.Delay(2200);
        using var recovered = await client.PostChatAsync(Chat);
        Assert.Equal(HttpStatusCode.OK, recovered.StatusCode);
    }

    [Fact]
    public async Task Client_errors_neither_fail_over_nor_rest_the_key()
    {
        var calls = 0;
        await using var upstream = await UpstreamServer.StartAsync(context =>
        {
            Interlocked.Increment(ref calls);
            context.Response.StatusCode = 400;
            return Task.CompletedTask;
        });
        await using var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        await gateway.SaveAsync(gateway.NewProviderKey(ProviderType.OpenAI, "second", upstream.Urls.First()));
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(Chat);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(1, calls);
        Assert.Equal(0, fixture.Redis.CountKeys("omnigate:cooldown:*"));
    }

    [Fact]
    public async Task Client_disconnect_stops_the_attempts_without_blaming_the_key()
    {
        var calls = 0;
        var received = new TaskCompletionSource();
        var aborted = new TaskCompletionSource();
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            Interlocked.Increment(ref calls);
            context.RequestAborted.Register(() => aborted.TrySetResult());
            received.TrySetResult();
            await aborted.Task.WaitAsync(Timeout);
        });
        await using var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        await gateway.SaveAsync(gateway.NewProviderKey(ProviderType.OpenAI, "second", upstream.Urls.First()));
        var client = await gateway.CreateClientAsync();
        using var cancellation = new CancellationTokenSource();

        var request = client.PostChatAsync(Chat, cancellationToken: cancellation.Token);
        await received.Task.WaitAsync(Timeout);
        cancellation.Cancel();

        // The in-memory server may either throw or hand back the abandoned response.
        await Record.ExceptionAsync(() => request);
        await aborted.Task.WaitAsync(Timeout);
        await Task.Delay(300); // long enough for a wrong second attempt to arrive
        Assert.Equal(1, calls);
        Assert.Equal(0, fixture.Redis.CountKeys("omnigate:cooldown:*"));
    }

    [Fact]
    public async Task Healthy_keys_share_traffic_by_weight()
    {
        var calls = new ConcurrentBag<string>();
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            calls.Add(context.Request.Headers.Authorization!);
            await context.Response.WriteAsJsonAsync(new { id = "ok" });
        });
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var heavy = gateway.NewProviderKey(ProviderType.OpenAI, "heavy", upstream.Urls.First());
        heavy.Weight = 3;
        await gateway.SaveAsync(
            heavy,
            gateway.NewProviderKey(ProviderType.OpenAI, "light", upstream.Urls.First()),
            Rule(ProviderType.OpenAI));
        var client = await gateway.CreateClientAsync();

        for (var i = 0; i < 8; i++)
        {
            using var response = await client.PostChatAsync(Chat);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        }

        Assert.Equal(6, calls.Count(c => c == "Bearer secret-of-heavy"));
        Assert.Equal(2, calls.Count(c => c == "Bearer secret-of-light"));
    }

    private static RoutingRule Rule(ProviderType provider) => new() { Model = GatewayHost.Model, Provider = provider };

    private Task<TimeSpan?> CooldownAsync(ProviderKey key) =>
        fixture.Redis.Database.KeyTimeToLiveAsync($"omnigate:cooldown:{key.Id:N}");
}
