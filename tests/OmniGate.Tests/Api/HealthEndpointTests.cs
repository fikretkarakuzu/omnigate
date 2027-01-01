using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Api;

[Collection(GatewayCollection.Name)]
public class HealthEndpointTests(GatewayFixture fixture)
{
    private const string UnreachablePostgres = "Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2";
    private const string UnreachableRedis = "127.0.0.1:1,connectTimeout=500";

    [Fact]
    public async Task Healthy_when_every_dependency_is_reachable() =>
        Assert.Equal(
            (HttpStatusCode.OK, "Healthy"),
            await GetHealthAsync(fixture.Postgres.ConnectionString, fixture.Redis.ConnectionString));

    [Fact]
    public async Task Unavailable_when_postgres_is_down() =>
        Assert.Equal(
            (HttpStatusCode.ServiceUnavailable, "Unhealthy"),
            await GetHealthAsync(UnreachablePostgres, fixture.Redis.ConnectionString));

    [Fact]
    public async Task Degraded_but_in_service_when_redis_is_down() =>
        Assert.Equal(
            (HttpStatusCode.OK, "Degraded"),
            await GetHealthAsync(fixture.Postgres.ConnectionString, UnreachableRedis));

    private static async Task<(HttpStatusCode Status, string Body)> GetHealthAsync(string postgres, string redis)
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Postgres", postgres);
            host.UseSetting("ConnectionStrings:Redis", redis);
            host.UseSetting("Encryption:MasterKey", Convert.ToBase64String(new byte[32]));
            host.UseEnvironment("Testing");
        });
        using var response = await factory.CreateClient().GetAsync("/health");
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }
}
