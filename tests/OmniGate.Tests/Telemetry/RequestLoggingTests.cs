using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Telemetry;

/// <summary>What ends up in PostgreSQL for each way a request can end.</summary>
[Collection(TelemetryCollection.Name)]
public class RequestLoggingTests(GatewayFixture fixture)
{
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hi"}]}""";
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(15);

    [Fact]
    public async Task Successes_cache_hits_and_client_errors_are_logged_and_visible_to_admins()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        var key = await AddMockKeyAsync(pipeline, "primary");
        var client = await pipeline.Gateway.CreateClientAsync();
        var deterministic = Chat.Replace("}]", "}],\"temperature\":0");
        var longName = new string('m', 500);

        await SendAsync(client, Chat);
        await SendAsync(client, deterministic);
        await SendAsync(client, deterministic);
        await SendAsync(client, Chat.Replace("}]", "}],\"stream\":true,\"stream_options\":{\"include_usage\":true}"));
        await SendAsync(client, Chat.Replace("}]", "}],\"stream\":true"));
        // Neither of these is a completed chat completion of a known client.
        using (await client.GetAsync("/v1/models"))
        using (await pipeline.Gateway.CreateAnonymousClient().PostChatAsync(Chat))
        {
        }

        await SendAsync(client, "not json");
        await SendAsync(client, Chat.Replace("test-model", longName));

        var logs = await pipeline.WaitForLogsAsync(7);
        Assert.Equal(7, logs.Count);
        Assert.Single(logs.Select(l => l.ClientApiKeyId).Distinct());
        Assert.All(logs, l => Assert.InRange(l.CreatedAt, DateTimeOffset.UtcNow.AddMinutes(-2), DateTimeOffset.UtcNow));

        Assert.Equal(
            [
                new("test-model", 200, key, 1, Tokens: (1, 4)),
                new("test-model", 200, key, 1, Tokens: (1, 4)),
                new("test-model", 200, null, 0, CacheHit: true),
                new("test-model", 200, key, 1, Tokens: (1, 4), Streaming: true),
                new("test-model", 200, key, 1, Streaming: true), // the client did not ask for usage
                new(null, 400, null, 0, Error: "The request body is not valid JSON."),
                new(longName[..128], 404, null, 0, Error: $"The model '{longName}' does not exist."),
            ],
            logs.Select(Outcome.Of));
        Assert.All(logs, l => Assert.Equal(l.ProviderKeyId is null ? null : ProviderType.Mock, l.Provider));
        Assert.True(logs[3].LatencyMs >= 60, "The latency of a stream must cover all of it.");

        var admin = pipeline.Gateway.CreateAdminClient();
        var stats = await admin.GetFromJsonAsync<JsonElement>("/admin/stats");
        Assert.Equal(7, stats.GetProperty("totalRequests").GetInt32());
        Assert.Equal(1, stats.GetProperty("cacheHits").GetInt32());
        Assert.Equal(2, stats.GetProperty("errors").GetInt32());
        var page = await admin.GetFromJsonAsync<JsonElement>("/admin/logs?pageSize=1");
        Assert.Equal(logs[^1].Id, page.GetProperty("items")[0].GetProperty("id").GetGuid());
    }

    [Fact]
    public async Task Rate_limited_requests_are_logged()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        var key = await AddMockKeyAsync(pipeline, "primary");
        var client = await pipeline.Gateway.CreateClientAsync(requestsPerMinute: 1);

        await SendAsync(client, Chat);
        await SendAsync(client, Chat);

        var logs = await pipeline.WaitForLogsAsync(2);
        Assert.Equal(new Outcome("test-model", 200, key, 1, Tokens: (1, 4)), Outcome.Of(logs[0]));
        Assert.Equal(
            (null, 429, null, 0), (logs[1].Model, logs[1].StatusCode, logs[1].ProviderKeyId, logs[1].UpstreamAttempts));
        Assert.StartsWith("Rate limit of 1 requests per minute exceeded", logs[1].ErrorMessage);
    }

    [Fact]
    public async Task Failovers_and_provider_failures_are_logged()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        await AddMockKeyAsync(pipeline, "bad-500");
        var good = pipeline.Gateway.NewProviderKey(ProviderType.Mock, "good");
        await pipeline.Gateway.SaveAsync(good);
        var client = await pipeline.Gateway.CreateClientAsync();

        // Rotation reaches the failing key with one of the first two requests.
        await SendAsync(client, Chat);
        await SendAsync(client, Chat);
        await SendAsync(client, Chat, mockFault: "500");
        await SendAsync(client, Chat);

        var logs = await pipeline.WaitForLogsAsync(4);
        Assert.Equal([1, 2], logs.Take(2).Select(l => l.UpstreamAttempts).Order());
        Assert.All(logs.Take(2), l => Assert.Equal((200, good.Id, null), (l.StatusCode, l.ProviderKeyId, l.ErrorMessage)));
        Assert.Equal(new Outcome("test-model", 500, good.Id, 1, Error: "Simulated provider failure."), Outcome.Of(logs[2]));
        Assert.Equal(
            new Outcome("test-model", 503, null, 0, Error: "No provider is currently available for model 'test-model'."),
            Outcome.Of(logs[3]));
    }

    [Fact]
    public async Task Broken_and_abandoned_responses_are_not_logged_as_success()
    {
        var abort = true;
        var received = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            context.Response.ContentType = "text/event-stream";
            await context.Response.WriteAsync("data: {}\n\n");
            await context.Response.Body.FlushAsync();
            if (abort)
            {
                // Aborting right after the flush could overtake the chunk, and the response would never have begun.
                await received.Task.WaitAsync(Timeout);
                context.Abort();
                return;
            }

            started.TrySetResult();
            await Record.ExceptionAsync(() => Task.Delay(Timeout, context.RequestAborted));
        });
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        await pipeline.Gateway.SaveAsync(
            pipeline.Gateway.NewProviderKey(ProviderType.OpenAI, "upstream", upstream.Urls.First()),
            new RoutingRule { Model = GatewayHost.Model, Provider = ProviderType.OpenAI });
        var client = await pipeline.Gateway.CreateClientAsync();
        var streaming = Chat.Replace("}]", "}],\"stream\":true");

        using (var broken = await client.PostChatAsync(streaming))
        {
            Assert.Equal(HttpStatusCode.OK, broken.StatusCode);
            received.SetResult();
            await Assert.ThrowsAnyAsync<Exception>(() => broken.Content.ReadAsStringAsync());
        }

        await pipeline.WaitForLogsAsync(1);

        abort = false;
        using var cancellation = new CancellationTokenSource();
        using (var response = await client.PostChatAsync(streaming, cancellationToken: cancellation.Token))
        {
            await started.Task.WaitAsync(Timeout);
            cancellation.Cancel();
        }

        var logs = await pipeline.WaitForLogsAsync(2);
        Assert.Equal([502, RequestLog.ClientClosedRequest], logs.Select(l => l.StatusCode));
        Assert.Equal("The upstream provider closed the connection.", logs[0].ErrorMessage);
    }

    private static async Task<Guid> AddMockKeyAsync(TelemetryPipeline pipeline, string name)
    {
        var key = pipeline.Gateway.NewProviderKey(ProviderType.Mock, name);
        await pipeline.Gateway.SaveAsync(key, new RoutingRule { Model = GatewayHost.Model, Provider = ProviderType.Mock });
        return key.Id;
    }

    private static async Task SendAsync(HttpClient client, string json, string? mockFault = null)
    {
        using var response = await client.PostChatAsync(json, mockFault);
        await response.Content.ReadAsStringAsync();
    }

    private sealed record Outcome(
        string? Model, int Status, Guid? ProviderKeyId, int Attempts, (int?, int?) Tokens = default,
        bool Streaming = false, bool CacheHit = false, string? Error = null)
    {
        public static Outcome Of(RequestLog log) => new(
            log.Model, log.StatusCode, log.ProviderKeyId, log.UpstreamAttempts, (log.PromptTokens, log.CompletionTokens),
            log.IsStreaming, log.IsCacheHit, log.ErrorMessage);
    }
}
