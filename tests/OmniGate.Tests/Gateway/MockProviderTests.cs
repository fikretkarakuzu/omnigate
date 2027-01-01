using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Tests.Gateway;

[Collection(PostgresCollection.Name)]
public class MockProviderTests(PostgresFixture postgres)
{
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hello there"}]}""";

    [Fact]
    public async Task Completion_has_the_openai_shape_and_is_deterministic()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(Chat);
        var json = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var body = JsonDocument.Parse(json).RootElement;
        Assert.Equal("chat.completion", body.GetProperty("object").GetString());
        Assert.Equal("test-model", body.GetProperty("model").GetString());
        var choice = body.GetProperty("choices")[0];
        Assert.Equal("stop", choice.GetProperty("finish_reason").GetString());
        Assert.Equal("assistant", choice.GetProperty("message").GetProperty("role").GetString());
        Assert.Equal("Mock response to: hello there", choice.GetProperty("message").GetProperty("content").GetString());
        Assert.Equal(2, body.GetProperty("usage").GetProperty("prompt_tokens").GetInt32());
        Assert.Equal(7, body.GetProperty("usage").GetProperty("total_tokens").GetInt32());

        using var repeat = await client.PostChatAsync(Chat);
        Assert.Equal(json, await repeat.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Content_parts_are_understood()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(
            """{"model":"test-model","messages":[{"role":"user","content":[{"type":"text","text":"from parts"}]}]}""");

        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            "Mock response to: from parts",
            body.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString());
    }

    [Fact]
    public async Task Stream_yields_sse_chunks_that_add_up_to_the_completion()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(
            Chat.Replace("}]}", """}],"stream":true,"stream_options":{"include_usage":true}}"""));
        var events = (await response.Content.ReadAsStringAsync()).Split("\n\n", StringSplitOptions.RemoveEmptyEntries);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/event-stream", response.Content.Headers.ContentType?.MediaType);
        Assert.All(events, e => Assert.StartsWith("data: ", e));
        Assert.Equal("data: [DONE]", events[^1]);

        var chunks = events[..^1].Select(e => JsonDocument.Parse(e["data: ".Length..]).RootElement).ToList();
        Assert.All(chunks, c => Assert.Equal("chat.completion.chunk", c.GetProperty("object").GetString()));
        Assert.Equal(7, chunks[^1].GetProperty("usage").GetProperty("total_tokens").GetInt32());

        var choices = chunks[..^1].Select(c => c.GetProperty("choices")[0]).ToList();
        Assert.Equal("stop", choices[^1].GetProperty("finish_reason").GetString());
        Assert.Equal(
            "Mock response to: hello there",
            string.Concat(choices[..^1].Select(c => c.GetProperty("delta").GetProperty("content").GetString())));
    }

    [Theory]
    [InlineData("429", "", 429, "5")]
    [InlineData("429", ",\"stream\":true", 429, "5")]
    [InlineData("500", "", 500, null)]
    [InlineData("503", "", 400, null)] // unsupported fault
    public async Task Fault_header_simulates_a_failure(string fault, string extraJson, int status, string? retryAfter)
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(Chat.Replace("}]}", "}]" + extraJson + "}"), fault);

        await AssertErrorAsync(response, status);
        Assert.Equal(retryAfter, response.Headers.RetryAfter?.ToString());
    }

    [Theory]
    [InlineData("pool-429", 429)]
    [InlineData("pool-500", 500)]
    public async Task Key_name_simulates_a_failure(string keyName, int status)
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock, keyName);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(Chat);

        await AssertErrorAsync(response, status);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("[]")]
    [InlineData("""{"messages":[{"role":"user","content":"x"}]}""")]
    [InlineData("""{"model":1,"messages":[{"role":"user","content":"x"}]}""")]
    [InlineData("""{"model":"test-model"}""")]
    [InlineData("""{"model":"test-model","messages":[]}""")]
    [InlineData("""{"model":"test-model","messages":[{"role":"user","content":"x"}],"stream":"yes"}""")]
    [InlineData("""{"model":"test-model","model":"other","messages":[{"role":"user","content":"x"}]}""")]
    [InlineData("""{"model":"test-model","messages":[{"role":"user","content":"\ud83d"}]}""")]
    public async Task Invalid_request_is_rejected(string json)
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock);
        var client = await gateway.CreateClientAsync();

        using var response = await client.PostChatAsync(json);

        await AssertErrorAsync(response, 400);
    }

    [Fact]
    public async Task Models_lists_only_what_can_be_served()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres, ProviderType.Mock);
        var disabledKey = gateway.NewProviderKey(ProviderType.Gemini, "off");
        disabledKey.IsEnabled = false;
        await gateway.SaveAsync(
            disabledKey,
            new RoutingRule { Model = GatewayHost.Model, Provider = ProviderType.Groq, Priority = 1 },
            new RoutingRule { Model = "keyless", Provider = ProviderType.Gemini },
            new RoutingRule { Model = "disabled-rule", Provider = ProviderType.Mock, IsEnabled = false });
        var client = await gateway.CreateClientAsync();

        var body = await client.GetFromJsonAsync<JsonElement>("/v1/models");

        Assert.Equal("list", body.GetProperty("object").GetString());
        var model = Assert.Single(body.GetProperty("data").EnumerateArray());
        Assert.Equal(GatewayHost.Model, model.GetProperty("id").GetString());
        Assert.Equal("model", model.GetProperty("object").GetString());

        using var unknown = await client.PostChatAsync(Chat.Replace("test-model", "disabled-rule"));
        await AssertErrorAsync(unknown, 404, "model_not_found");
        using var keyless = await client.PostChatAsync(Chat.Replace("test-model", "keyless"));
        await AssertErrorAsync(keyless, 503, "no_provider_available");
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, int status, string? code = null)
    {
        Assert.Equal(status, (int)response.StatusCode);
        var error = (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("error");
        Assert.NotEmpty(error.GetProperty("message").GetString()!);
        if (code is not null)
        {
            Assert.Equal(code, error.GetProperty("code").GetString());
        }
    }
}
