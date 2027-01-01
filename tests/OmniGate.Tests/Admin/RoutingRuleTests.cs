using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Admin;

[Collection(GatewayCollection.Name)]
public class RoutingRuleTests(GatewayFixture fixture)
{
    private const string Chat = """{"model":"smart","messages":[{"role":"user","content":"hi"}]}""";

    [Theory]
    [InlineData("OpenAI")]
    [InlineData("Groq")]
    [InlineData("Gemini")]
    public async Task Provider_added_through_the_admin_api_serves_its_model(string provider)
    {
        var received = "";
        await using var upstream = await UpstreamServer.StartAsync(async context =>
        {
            var body = await JsonSerializer.DeserializeAsync<JsonElement>(context.Request.Body);
            received = body.GetProperty("model").GetString()!;
        });
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var client = await gateway.CreateClientAsync();
        var admin = gateway.CreateAdminClient();
        Assert.Equal(HttpStatusCode.NotFound, await ChatAsync(client));

        using var key = await admin.PostAsJsonAsync(
            "/admin/keys/provider", new { name = "new", provider, apiKey = "secret", baseUrl = upstream.Urls.First() });
        using var rule = await admin.PostAsJsonAsync(
            "/admin/routing-rules", new { model = "smart", provider, upstreamModel = "vendor/model-1" });

        Assert.Equal((HttpStatusCode.Created, HttpStatusCode.Created), (key.StatusCode, rule.StatusCode));
        Assert.Equal(HttpStatusCode.OK, await ChatAsync(client));
        Assert.Equal("vendor/model-1", received);
        Assert.Equal(["smart"], await ModelsAsync(client));
    }

    [Fact]
    public async Task Rule_applies_from_creation_until_deletion()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        await gateway.SaveAsync(gateway.NewProviderKey(ProviderType.Mock, "mock"));
        var client = await gateway.CreateClientAsync();
        var admin = gateway.CreateAdminClient();

        using var created = await admin.PostAsJsonAsync("/admin/routing-rules", new { model = "smart", provider = "Mock" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var rule = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(("smart", "Mock", null, 0, true), Describe(rule));
        Assert.Equal(HttpStatusCode.OK, await ChatAsync(client));

        var path = $"/admin/routing-rules/{rule.GetProperty("id").GetGuid()}";
        using var disabled = await admin.PatchAsJsonAsync(path, new { isEnabled = false });
        Assert.Equal(("smart", "Mock", null, 0, false), Describe(await disabled.Content.ReadFromJsonAsync<JsonElement>()));
        Assert.Equal(HttpStatusCode.NotFound, await ChatAsync(client));

        using var enabled = await admin.PatchAsJsonAsync(path, new { isEnabled = true });
        Assert.Equal(HttpStatusCode.OK, await ChatAsync(client));

        using var deleted = await admin.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, await ChatAsync(client));
    }

    [Fact]
    public async Task Update_changes_only_the_given_fields()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var rule = new RoutingRule { Model = "smart", Provider = ProviderType.Groq, UpstreamModel = "llama", Priority = 2 };
        await gateway.SaveAsync(rule);
        var admin = gateway.CreateAdminClient();

        foreach (var (change, expected) in new (object, (string?, string?, string?, int, bool))[]
        {
            (new { priority = 1 }, ("smart", "Groq", "llama", 1, true)),
            (new { provider = "Gemini", upstreamModel = "flash" }, ("smart", "Gemini", "flash", 1, true)),
            (new { upstreamModel = "" }, ("smart", "Gemini", null, 1, true)),
            (new { model = "fast", isEnabled = false }, ("fast", "Gemini", null, 1, false)),
        })
        {
            using var response = await admin.PatchAsJsonAsync($"/admin/routing-rules/{rule.Id}", change);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(expected, Describe(await response.Content.ReadFromJsonAsync<JsonElement>()));
            Assert.Equal(expected, Describe(Assert.Single(await ListAsync(admin))));
        }
    }

    [Fact]
    public async Task Rules_are_listed_as_fallback_chains()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        await gateway.SaveAsync(
            new RoutingRule { Model = "b", Provider = ProviderType.Mock },
            new RoutingRule { Model = "a", Provider = ProviderType.Mock, Priority = 10 },
            new RoutingRule { Model = "a", Provider = ProviderType.OpenAI, Priority = 2 });

        var rules = await ListAsync(gateway.CreateAdminClient());

        Assert.Equal(
            [("a", "OpenAI"), ("a", "Mock"), ("b", "Mock")],
            rules.Select(r => (r.GetProperty("model").GetString(), r.GetProperty("provider").GetString())));
    }

    [Fact]
    public async Task Two_rules_of_a_model_cannot_share_a_priority()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var fallback = new RoutingRule { Model = "smart", Provider = ProviderType.Groq, Priority = 1 };
        await gateway.SaveAsync(new RoutingRule { Model = "smart", Provider = ProviderType.Mock }, fallback);
        var admin = gateway.CreateAdminClient();

        using var created = await admin.PostAsJsonAsync("/admin/routing-rules", new { model = "smart", provider = "OpenAI" });
        using var moved = await admin.PatchAsJsonAsync($"/admin/routing-rules/{fallback.Id}", new { priority = 0 });

        Assert.Equal((HttpStatusCode.Conflict, HttpStatusCode.Conflict), (created.StatusCode, moved.StatusCode));
        Assert.Contains("priority 0", await created.Content.ReadAsStringAsync());
        await using var db = gateway.CreateDbContext();
        Assert.Equal([0, 1], await db.RoutingRules.OrderBy(x => x.Priority).Select(x => x.Priority).ToListAsync());
    }

    [Theory]
    [InlineData("""{"provider":"Mock"}""", "model")]
    [InlineData("""{"model":"","provider":"Mock"}""", "model")]
    [InlineData("""{"model":"gpt 4","provider":"Mock"}""", "model")]
    [InlineData("""{"model":"x"}""", "provider")]
    [InlineData("""{"model":"x","provider":"Mock","upstreamModel":"y\n"}""", "upstreamModel")]
    [InlineData("""{"model":"x","provider":"Mock","priority":-1}""", "priority")]
    [InlineData("""{"model":"x","provider":"Nope"}""", null)]
    [InlineData("not json", null)]
    public async Task Invalid_rules_are_rejected(string json, string? field)
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var admin = gateway.CreateAdminClient();

        using var response = await admin.PostAsync(
            "/admin/routing-rules", new StringContent(json, new MediaTypeHeaderValue("application/json")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (field is not null)
        {
            Assert.Equal(field, Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
        }

        Assert.Empty(await ListAsync(admin));
    }

    [Fact]
    public async Task Invalid_updates_are_rejected_and_unknown_rules_reported()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var rule = new RoutingRule { Model = "smart", Provider = ProviderType.Mock };
        await gateway.SaveAsync(rule);
        var admin = gateway.CreateAdminClient();

        using var empty = await admin.PatchAsJsonAsync($"/admin/routing-rules/{rule.Id}", new { });
        using var tooLong = await admin.PatchAsJsonAsync(
            $"/admin/routing-rules/{rule.Id}", new { model = new string('m', 129) });
        using var unknown = await admin.PatchAsJsonAsync($"/admin/routing-rules/{Guid.NewGuid()}", new { isEnabled = true });
        using var deleted = await admin.DeleteAsync($"/admin/routing-rules/{Guid.NewGuid()}");

        Assert.Equal((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest), (empty.StatusCode, tooLong.StatusCode));
        Assert.Equal((HttpStatusCode.NotFound, HttpStatusCode.NotFound), (unknown.StatusCode, deleted.StatusCode));
        Assert.Equal(("smart", "Mock", null, 0, true), Describe(Assert.Single(await ListAsync(admin))));
    }

    private static (string?, string?, string?, int, bool) Describe(JsonElement rule) => (
        rule.GetProperty("model").GetString(),
        rule.GetProperty("provider").GetString(),
        rule.GetProperty("upstreamModel").GetString(),
        rule.GetProperty("priority").GetInt32(),
        rule.GetProperty("isEnabled").GetBoolean());

    private static async Task<List<JsonElement>> ListAsync(HttpClient admin) =>
        [.. (await admin.GetFromJsonAsync<JsonElement>("/admin/routing-rules")).GetProperty("routingRules").EnumerateArray()];

    private static async Task<HttpStatusCode> ChatAsync(HttpClient client)
    {
        using var response = await client.PostChatAsync(Chat);
        return response.StatusCode;
    }

    private static async Task<List<string?>> ModelsAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<JsonElement>("/v1/models")).GetProperty("data").EnumerateArray()
            .Select(m => m.GetProperty("id").GetString()).ToList();
}
