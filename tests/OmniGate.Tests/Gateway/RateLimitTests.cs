using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using OmniGate.Application.RateLimiting;
using OmniGate.Domain.Enums;

namespace OmniGate.Tests.Gateway;

[Collection(GatewayCollection.Name)]
public class RateLimitTests(GatewayFixture fixture)
{
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hi"}]}""";

    [Fact]
    public async Task Requests_over_the_limit_get_429_with_retry_after()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        var client = await gateway.CreateClientAsync(requestsPerMinute: 3);
        for (var i = 0; i < 3; i++)
        {
            using var admitted = await client.PostChatAsync(Chat);
            Assert.Equal(HttpStatusCode.OK, admitted.StatusCode);
        }

        using var rejected = await client.PostChatAsync(Chat);

        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.InRange(rejected.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 60);
        var body = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("rate_limit_exceeded", body.GetProperty("error").GetProperty("code").GetString());

        var otherClient = await gateway.CreateClientAsync(requestsPerMinute: 3);
        using var unaffected = await otherClient.PostChatAsync(Chat);
        Assert.Equal(HttpStatusCode.OK, unaffected.StatusCode);
    }

    [Fact]
    public async Task Concurrent_requests_cannot_exceed_the_limit()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        var client = await gateway.CreateClientAsync(requestsPerMinute: 10);

        var statuses = await Task.WhenAll(Enumerable.Range(0, 40).Select(async _ =>
        {
            using var response = await client.GetAsync("/v1/models");
            return response.StatusCode;
        }));

        Assert.Equal(10, statuses.Count(s => s == HttpStatusCode.OK));
        Assert.Equal(30, statuses.Count(s => s == HttpStatusCode.TooManyRequests));
    }

    [Fact]
    public async Task Slots_free_up_one_at_a_time_as_the_window_slides()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var limiter = gateway.Services.GetRequiredService<IRateLimiter>();
        var window = TimeSpan.FromSeconds(3);
        Task<RateLimitDecision> AcquireAsync() => limiter.TryAcquireAsync("sliding", 2, window, default);

        Assert.True((await AcquireAsync()).IsAllowed);
        await Task.Delay(window / 2);
        Assert.True((await AcquireAsync()).IsAllowed);

        var rejected = await AcquireAsync();
        Assert.False(rejected.IsAllowed);
        Assert.InRange(rejected.RetryAfter, TimeSpan.FromMilliseconds(1), window / 2);

        // Only the first slot is free again. A fixed window would have reset both.
        await Task.Delay(rejected.RetryAfter + TimeSpan.FromMilliseconds(20));
        Assert.True((await AcquireAsync()).IsAllowed);
        Assert.False((await AcquireAsync()).IsAllowed);
    }

    [Fact]
    public async Task Gateway_keeps_serving_when_redis_is_down()
    {
        await using var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.Mock, settings: ("ConnectionStrings:Redis", "127.0.0.1:1,connectTimeout=500"));
        await gateway.SaveAsync(gateway.NewProviderKey(ProviderType.Mock, "bad-429"));
        var client = await gateway.CreateClientAsync(requestsPerMinute: 1);

        // Rotation, failover and the cache lookup all take their no-Redis path here.
        for (var i = 0; i < 5; i++)
        {
            using var response = await client.PostChatAsync(Chat, cache: true);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("MISS", response.Headers.GetValues("X-OmniGate-Cache").Single());
        }
    }
}
