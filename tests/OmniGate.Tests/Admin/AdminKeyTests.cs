using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Domain.Interfaces;
using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Admin;

[Collection(GatewayCollection.Name)]
public class AdminKeyTests(GatewayFixture fixture)
{
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hi"}]}""";

    [Theory]
    [InlineData("GET", "/admin/keys")]
    [InlineData("GET", "/admin/stats")]
    [InlineData("GET", "/admin/logs")]
    [InlineData("GET", "/ADMIN/keys/")]
    [InlineData("GET", "/admin/unknown")]
    [InlineData("POST", "/admin/keys/client")]
    [InlineData("POST", "/admin/keys/provider")]
    [InlineData("DELETE", "/admin/keys/client/00000000-0000-0000-0000-000000000001")]
    [InlineData("GET", "/admin/routing-rules")]
    [InlineData("POST", "/admin/routing-rules")]
    [InlineData("PATCH", "/admin/routing-rules/00000000-0000-0000-0000-000000000001")]
    [InlineData("DELETE", "/admin/routing-rules/00000000-0000-0000-0000-000000000001")]
    public async Task Everything_requires_the_admin_key(string method, string path)
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var clientKey = await gateway.IssueClientKeyAsync();
        async Task<HttpResponseMessage> SendAsync(string? adminKey)
        {
            var request = new HttpRequestMessage(new HttpMethod(method), path);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", clientKey);
            if (adminKey is not null)
            {
                request.Headers.Add("X-Admin-Key", adminKey);
            }

            return await gateway.CreateAnonymousClient().SendAsync(request);
        }

        foreach (var key in new[] { null, "", "wrong", clientKey })
        {
            using var response = await SendAsync(key);
            Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
            Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        }
    }

    [Fact]
    public async Task Admin_key_does_not_open_the_client_api()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var admin = gateway.CreateAdminClient();
        admin.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", admin.DefaultRequestHeaders.GetValues("X-Admin-Key").Single());

        using var response = await admin.GetAsync("/v1/models");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Client_key_works_from_creation_until_deletion_and_is_shown_once()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);
        var admin = gateway.CreateAdminClient();

        using var created = await admin.PostAsJsonAsync(
            "/admin/keys/client", new { name = "team-a", requestsPerMinute = 100, expiresAt = "2999-01-01T00:00:00+03:00" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.True(created.Headers.CacheControl!.NoStore);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var plaintext = body.GetProperty("key").GetString()!;
        var path = $"/admin/keys/client/{body.GetProperty("clientKey").GetProperty("id").GetGuid()}";
        Assert.Equal(HttpStatusCode.OK, await UseAsync(gateway, plaintext));

        var list = await admin.GetStringAsync("/admin/keys");
        var listed = Parse(list).GetProperty("clientKeys")[0];
        Assert.Equal("team-a", listed.GetProperty("name").GetString());
        Assert.Equal(100, listed.GetProperty("requestsPerMinute").GetInt32());
        Assert.Equal(plaintext[..10], listed.GetProperty("keyPrefix").GetString());
        Assert.DoesNotContain(plaintext, list);
        await using (var db = gateway.CreateDbContext())
        {
            var stored = await db.ClientApiKeys.SingleAsync();
            Assert.Equal(gateway.Services.GetRequiredService<IClientKeyService>().Hash(plaintext), stored.KeyHash);
            Assert.DoesNotContain(stored.KeyHash, list);
        }

        using var disabled = await admin.PatchAsJsonAsync(path, new { isActive = false });
        Assert.False((await disabled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("isActive").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, await UseAsync(gateway, plaintext));

        using var enabled = await admin.PatchAsJsonAsync(path, new { isActive = true });
        Assert.Equal(HttpStatusCode.OK, await UseAsync(gateway, plaintext));

        using var deleted = await admin.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await UseAsync(gateway, plaintext));
    }

    [Fact]
    public async Task Provider_key_serves_traffic_from_creation_until_deletion_and_never_reveals_its_secret()
    {
        const string secret = "sk-very-secret-value";
        var received = "";
        await using var upstream = await UpstreamServer.StartAsync(context =>
        {
            received = context.Request.Headers.Authorization.ToString();
            return Task.CompletedTask;
        });
        await using var gateway = await GatewayHost.StartAsync(fixture);
        await gateway.SaveAsync(new RoutingRule { Model = GatewayHost.Model, Provider = ProviderType.Groq });
        var client = await gateway.CreateClientAsync();
        var admin = gateway.CreateAdminClient();
        async Task<HttpStatusCode> ChatAsync()
        {
            using var response = await client.PostChatAsync(Chat);
            return response.StatusCode;
        }

        using var created = await admin.PostAsJsonAsync("/admin/keys/provider", new
        {
            name = "groq-1", provider = "Groq", apiKey = secret, baseUrl = upstream.Urls.First(), weight = 3,
        });
        var createdBody = await created.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        Assert.Equal(HttpStatusCode.OK, await ChatAsync());
        Assert.Equal($"Bearer {secret}", received);

        var list = await admin.GetStringAsync("/admin/keys");
        var listed = Parse(list).GetProperty("providerKeys")[0];
        Assert.Equal(
            ("groq-1", "Groq", 3, "Active"),
            (listed.GetProperty("name").GetString(), listed.GetProperty("provider").GetString(),
                listed.GetProperty("weight").GetInt32(), listed.GetProperty("status").GetString()));
        await using (var db = gateway.CreateDbContext())
        {
            var stored = (await db.ProviderKeys.SingleAsync()).EncryptedApiKey;
            Assert.Equal(secret, gateway.Services.GetRequiredService<ISecretProtector>().Decrypt(stored));
            foreach (var response in new[] { createdBody, list, await admin.GetStringAsync("/admin/stats") })
            {
                Assert.DoesNotContain(secret, response);
                Assert.DoesNotContain(stored, response);
                Assert.DoesNotContain("apiKey", response, StringComparison.OrdinalIgnoreCase);
            }
        }

        var path = $"/admin/keys/provider/{listed.GetProperty("id").GetGuid()}";
        using var disabled = await admin.PatchAsJsonAsync(path, new { isEnabled = false });
        Assert.Equal("Disabled", (await disabled.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await ChatAsync());

        using var enabled = await admin.PatchAsJsonAsync(path, new { isEnabled = true });
        Assert.Equal(HttpStatusCode.OK, await ChatAsync());

        using var deleted = await admin.DeleteAsync(path);
        Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await ChatAsync());
    }

    [Fact]
    public async Task Resting_provider_key_is_shown_in_cooldown()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock, "bad-500");
        await gateway.SaveAsync(gateway.NewProviderKey(ProviderType.OpenAI, "untouched"));
        var client = await gateway.CreateClientAsync();
        using (await client.PostChatAsync(Chat))
        {
        }

        var admin = gateway.CreateAdminClient();
        var keys = (await admin.GetFromJsonAsync<JsonElement>("/admin/keys")).GetProperty("providerKeys");
        var stats = (await admin.GetFromJsonAsync<JsonElement>("/admin/stats")).GetProperty("providers");

        foreach (var (resting, untouched) in new[] { (keys[0], keys[1]), (stats[0].GetProperty("keys")[0], stats[1].GetProperty("keys")[0]) })
        {
            Assert.Equal("Cooldown", resting.GetProperty("status").GetString());
            Assert.InRange(resting.GetProperty("cooldownSeconds").GetInt32(), 20, 30);
            Assert.Equal("Active", untouched.GetProperty("status").GetString());
            Assert.Equal(JsonValueKind.Null, untouched.GetProperty("cooldownSeconds").ValueKind);
        }
    }

    [Theory]
    [InlineData("client", """{}""", "name")]
    [InlineData("client", """{"name":" "}""", "name")]
    [InlineData("client", """{"name":"x","requestsPerMinute":0}""", "requestsPerMinute")]
    [InlineData("client", """{"name":"x","expiresAt":"2020-01-01T00:00:00Z"}""", "expiresAt")]
    [InlineData("provider", """{"provider":"Mock","apiKey":"k"}""", "name")]
    [InlineData("provider", """{"name":"x","apiKey":"k"}""", "provider")]
    [InlineData("provider", """{"name":"x","provider":"Mock"}""", "apiKey")]
    [InlineData("provider", """{"name":"x","provider":"Mock","apiKey":"pasted\n"}""", "apiKey")]
    [InlineData("provider", """{"name":"x","provider":"Mock","apiKey":"k","baseUrl":"file:///etc"}""", "baseUrl")]
    [InlineData("provider", """{"name":"x","provider":"Mock","apiKey":"k","weight":0}""", "weight")]
    [InlineData("provider", """{"name":"x","provider":"Nope","apiKey":"k"}""", null)]
    [InlineData("provider", """{"name":"x","provider":99,"apiKey":"k"}""", null)]
    [InlineData("provider", "not json", null)]
    public async Task Invalid_input_is_rejected(string kind, string json, string? field)
    {
        await using var gateway = await GatewayHost.StartAsync(fixture);

        using var response = await gateway.CreateAdminClient().PostAsync(
            $"/admin/keys/{kind}", new StringContent(json, new MediaTypeHeaderValue("application/json")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (field is not null)
        {
            Assert.Equal(field, Assert.Single(problem.GetProperty("errors").EnumerateObject()).Name);
        }
    }

    [Fact]
    public async Task Duplicate_names_and_unknown_keys_are_reported()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ProviderType.Mock, "taken");
        var admin = gateway.CreateAdminClient();

        using var duplicate = await admin.PostAsJsonAsync(
            "/admin/keys/provider", new { name = "taken", provider = "Mock", apiKey = "k" });
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);

        foreach (var (path, toggle) in new (string, object)[]
        {
            ($"/admin/keys/client/{Guid.NewGuid()}", new { isActive = true }),
            ($"/admin/keys/provider/{Guid.NewGuid()}", new { isEnabled = true }),
        })
        {
            using var patched = await admin.PatchAsJsonAsync(path, toggle);
            using var empty = await admin.PatchAsJsonAsync(path, new { });
            using var deleted = await admin.DeleteAsync(path);
            Assert.Equal(
                (HttpStatusCode.NotFound, HttpStatusCode.BadRequest, HttpStatusCode.NotFound),
                (patched.StatusCode, empty.StatusCode, deleted.StatusCode));
        }
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static async Task<HttpStatusCode> UseAsync(GatewayHost gateway, string clientKey)
    {
        var client = gateway.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", clientKey);
        using var response = await client.GetAsync("/v1/models");
        return response.StatusCode;
    }
}
