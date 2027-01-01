using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace OmniGate.Tests.Gateway;

[Collection(PostgresCollection.Name)]
public class AuthenticationTests(PostgresFixture postgres)
{
    [Theory]
    [InlineData(null)]
    [InlineData("Bearer")]
    [InlineData("Basic dXNlcjpwYXNz")]
    [InlineData("Bearer og-unknown")]
    public async Task Missing_or_unknown_credentials_are_rejected(string? authorization)
    {
        await using var gateway = await GatewayHost.StartAsync(postgres);
        var client = gateway.CreateAnonymousClient();
        if (authorization is not null)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", authorization);
        }

        using var models = await client.GetAsync("/v1/models");
        using var chat = await client.PostChatAsync("{}");

        await AssertInvalidKeyAsync(models);
        await AssertInvalidKeyAsync(chat);
    }

    [Fact]
    public async Task Disabled_and_expired_keys_are_rejected()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres);

        foreach (var key in new[]
        {
            await gateway.IssueClientKeyAsync(isActive: false),
            await gateway.IssueClientKeyAsync(expiresAt: DateTimeOffset.UtcNow.AddMinutes(-1)),
        })
        {
            var client = gateway.CreateAnonymousClient();
            client.DefaultRequestHeaders.Authorization = new("Bearer", key);
            using var response = await client.GetAsync("/v1/models");
            await AssertInvalidKeyAsync(response);
        }
    }

    [Fact]
    public async Task Valid_key_is_accepted()
    {
        await using var gateway = await GatewayHost.StartAsync(postgres);
        var client = gateway.CreateAnonymousClient();
        client.DefaultRequestHeaders.Authorization =
            new("bearer", await gateway.IssueClientKeyAsync(expiresAt: DateTimeOffset.UtcNow.AddMinutes(5)));

        using var response = await client.GetAsync("/v1/models");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task AssertInvalidKeyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("invalid_api_key", body.GetProperty("error").GetProperty("code").GetString());
    }
}
