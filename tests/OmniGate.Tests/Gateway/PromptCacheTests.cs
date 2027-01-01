using System.Net;
using Microsoft.AspNetCore.Http;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Tests.Gateway;

[Collection(GatewayCollection.Name)]
public class PromptCacheTests(GatewayFixture fixture)
{
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hi"}]}""";
    private const string DeterministicChat =
        """{"model":"test-model","messages":[{"role":"user","content":"hi"}],"temperature":0}""";
    private const string CacheKeys = "omnigate:cache:*";

    [Fact]
    public async Task Repeated_deterministic_request_is_served_without_calling_the_provider()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var first = await client.PostChatAsync(DeterministicChat);
        var firstBody = await first.Content.ReadAsStringAsync();
        // The provider would fail this one, so a 200 can only come from the cache.
        using var second = await client.PostChatAsync(DeterministicChat, mockFault: "500");

        Assert.Equal((HttpStatusCode.OK, "MISS"), (first.StatusCode, CacheHeader(first)));
        Assert.Equal((HttpStatusCode.OK, "HIT"), (second.StatusCode, CacheHeader(second)));
        Assert.Equal("application/json", second.Content.Headers.ContentType?.MediaType);
        Assert.Equal(firstBody, await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Header_opts_in_at_any_temperature()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        Assert.Null(await SendAsync(client, Chat));
        Assert.Null(await SendAsync(client, Chat));
        Assert.Equal("MISS", await SendAsync(client, Chat, cache: true));
        Assert.Equal("HIT", await SendAsync(client, Chat, cache: true));
    }

    [Fact]
    public async Task Only_an_equivalent_request_hits()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        await gateway.SaveAsync(new RoutingRule { Model = "other-model", Provider = ProviderType.Mock });
        var client = await gateway.CreateClientAsync();
        await SendAsync(client, DeterministicChat);

        Assert.Equal("MISS", await SendAsync(client, DeterministicChat.Replace("hi", "bye")));
        Assert.Equal("MISS", await SendAsync(client, DeterministicChat.Replace("test-model", "other-model")));
        Assert.Equal("MISS", await SendAsync(client, DeterministicChat.Replace("}]", "}],\"max_tokens\":1")));
        Assert.Equal("HIT", await SendAsync(
            client, """{ "temperature": 0, "messages": [{"role":"user","content":"hi"}], "model": "test-model" }"""));
    }

    [Fact]
    public async Task Streams_are_not_cached()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();
        var streaming = DeterministicChat.Replace("}]", "}],\"stream\":true");

        Assert.Null(await SendAsync(client, streaming, cache: true));
        Assert.Null(await SendAsync(client, streaming, cache: true));

        Assert.Equal(0, fixture.Redis.CountKeys(CacheKeys));
    }

    [Theory]
    [InlineData("429", 429)]
    [InlineData("500", 500)]
    [InlineData("unsupported", 400)]
    public async Task Errors_are_not_cached(string fault, int status)
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(DeterministicChat, fault);
        await response.Content.ReadAsStringAsync();

        Assert.Equal((status, "MISS"), ((int)response.StatusCode, CacheHeader(response)));
        Assert.Equal(0, fixture.Redis.CountKeys(CacheKeys));
    }

    [Fact]
    public async Task Truncated_response_is_not_cached()
    {
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            context.Response.ContentType = "application/json";
            context.Response.ContentLength = 100;
            await context.Response.WriteAsync("""{"id":""");
            await context.Response.Body.FlushAsync();
            context.Abort();
        });
        await using var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var response = await client.PostChatAsync(DeterministicChat);
            response.EnsureSuccessStatusCode();
            await response.Content.ReadAsStringAsync();
        });

        Assert.Equal(0, fixture.Redis.CountKeys(CacheKeys));
    }

    [Fact]
    public async Task Entry_expires_and_oversized_responses_are_skipped()
    {
        await using (var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.Mock, settings: ("PromptCache:Ttl", "00:00:01")))
        {
            var client = await gateway.CreateClientAsync();
            Assert.Equal("MISS", await SendAsync(client, DeterministicChat));
            await Task.Delay(1200);
            Assert.Equal("MISS", await SendAsync(client, DeterministicChat));
        }

        await using (var gateway = await GatewayHost.StartAsync(
            fixture, ProviderType.Mock, settings: ("PromptCache:MaxResponseBytes", "10")))
        {
            var client = await gateway.CreateClientAsync();
            Assert.Equal("MISS", await SendAsync(client, DeterministicChat));
            Assert.Equal("MISS", await SendAsync(client, DeterministicChat));
        }
    }

    /// <summary>Completes a successful request and returns its cache header.</summary>
    private static async Task<string?> SendAsync(HttpClient client, string json, bool cache = false)
    {
        using var response = await client.PostChatAsync(json, cache: cache);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await response.Content.ReadAsStringAsync();
        return CacheHeader(response);
    }

    private static string? CacheHeader(HttpResponseMessage response) =>
        response.Headers.TryGetValues("X-OmniGate-Cache", out var values) ? values.Single() : null;
}
