using System.Net;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OmniGate.Domain.Enums;

namespace OmniGate.Tests.Gateway;

/// <summary>Exercises the HTTP adapter against a real HTTP server standing in for the provider.</summary>
[Collection(PostgresCollection.Name)]
public class OpenAiCompatibleAdapterTests(PostgresFixture postgres)
{
    private const string StreamingChat =
        """{"model":"test-model","messages":[{"role":"user","content":"x"}],"stream":true}""";

    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Request_is_forwarded_with_provider_credential_and_upstream_model()
    {
        string? authorization = null, path = null;
        JsonElement received = default;
        await using var upstream = await StartUpstreamAsync(async context =>
        {
            authorization = context.Request.Headers.Authorization;
            path = context.Request.Path;
            received = (await JsonDocument.ParseAsync(context.Request.Body)).RootElement;
            context.Response.ContentType = "application/json";
            await context.Response.WriteAsync("""{"id":"from-upstream"}""");
        });
        await using var gateway = await GatewayHost.StartAsync(
            postgres, ProviderType.Groq, "groq-1", upstream.Urls.First() + "/v1/", upstreamModel: "llama-real");
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(
            """{"model":"test-model","messages":[{"role":"user","content":"x"}],"temperature":0.70,"future_option":{"a":[1]}}""");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("""{"id":"from-upstream"}""", await response.Content.ReadAsStringAsync());
        Assert.Equal("/v1/chat/completions", path);
        Assert.Equal("Bearer secret-of-groq-1", authorization);
        Assert.Equal("llama-real", received.GetProperty("model").GetString());
        Assert.Equal("0.70", received.GetProperty("temperature").GetRawText());
        Assert.Equal("""{"a":[1]}""", received.GetProperty("future_option").GetRawText());
    }

    [Fact]
    public async Task Stream_events_reach_the_client_before_the_upstream_finishes()
    {
        var firstEventReceived = new TaskCompletionSource();
        await using var upstream = await StartUpstreamAsync(async context =>
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("data: one\n\n");
            await context.Response.Body.FlushAsync();
            // A gateway that buffers would never deliver the first event, and the client read would time out.
            await firstEventReceived.Task.WaitAsync(Timeout);
            await context.Response.WriteAsync("data: [DONE]\n\n");
        });
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(StreamingChat).WaitAsync(Timeout);
        using var reader = new StreamReader(await response.Content.ReadAsStreamAsync());
        Assert.Equal("data: one", await reader.ReadLineAsync().WaitAsync(Timeout));
        firstEventReceived.SetResult();

        Assert.Equal("\ndata: [DONE]\n\n", await reader.ReadToEndAsync().WaitAsync(Timeout));
    }

    [Fact]
    public async Task Client_disconnect_cancels_the_upstream_call()
    {
        var upstreamAborted = new TaskCompletionSource();
        await using var upstream = await StartUpstreamAsync(async context =>
        {
            context.RequestAborted.Register(() => upstreamAborted.TrySetResult());
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("data: one\n\n");
            await context.Response.Body.FlushAsync();
            await upstreamAborted.Task.WaitAsync(Timeout);
        });
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        (await client.PostChatAsync(StreamingChat).WaitAsync(Timeout)).Dispose();

        await upstreamAborted.Task.WaitAsync(Timeout);
    }

    [Fact]
    public async Task Stream_broken_by_the_upstream_does_not_look_complete()
    {
        await using var upstream = await StartUpstreamAsync(async context =>
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("data: one\n\n");
            await context.Response.Body.FlushAsync();
            context.Abort();
        });
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            using var response = await client.PostChatAsync(StreamingChat).WaitAsync(Timeout);
            // An abort that overtakes the first event yields a 502 instead, which is equally visible.
            response.EnsureSuccessStatusCode();
            await response.Content.ReadAsStringAsync().WaitAsync(Timeout);
        });
    }

    [Fact]
    public async Task Upstream_rate_limit_is_passed_through()
    {
        await using var upstream = await StartUpstreamAsync(async context =>
        {
            context.Response.StatusCode = 429;
            context.Response.Headers.RetryAfter = "17";
            await context.Response.WriteAsJsonAsync(new { error = new { message = "slow down" } });
        });
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(StreamingChat);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("17", response.Headers.RetryAfter?.ToString());
        Assert.Contains("slow down", await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(401)]
    [InlineData(403)]
    public async Task Rejected_provider_credential_is_not_blamed_on_the_client(int upstreamStatus)
    {
        await using var upstream = await StartUpstreamAsync(async context =>
        {
            context.Response.StatusCode = upstreamStatus;
            await context.Response.WriteAsync("Incorrect API key provided: secret-of-primary");
        });
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.OpenAI, baseUrl: upstream.Urls.First());
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(StreamingChat);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain("secret", await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unreachable_upstream_is_a_bad_gateway()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.OpenAI, baseUrl: "http://127.0.0.1:1");
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(StreamingChat);

        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.Contains("upstream_unreachable", await response.Content.ReadAsStringAsync());
    }

    private static async Task<WebApplication> StartUpstreamAsync(RequestDelegate handler)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        var app = builder.Build();
        app.Run(handler);
        await app.StartAsync();
        return app;
    }
}
