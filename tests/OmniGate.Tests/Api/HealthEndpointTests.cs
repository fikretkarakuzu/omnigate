using System.Net;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace OmniGate.Tests.Api;

[Collection(PostgresCollection.Name)]
public class HealthEndpointTests(PostgresFixture postgres)
{
    [Fact]
    public async Task Health_is_ok_when_postgres_is_reachable() =>
        Assert.Equal(HttpStatusCode.OK, await GetHealthAsync(postgres.ConnectionString));

    [Fact]
    public async Task Health_is_unavailable_when_postgres_is_down() =>
        Assert.Equal(
            HttpStatusCode.ServiceUnavailable,
            await GetHealthAsync("Host=127.0.0.1;Port=1;Database=x;Username=x;Password=x;Timeout=2"));

    private static async Task<HttpStatusCode> GetHealthAsync(string connectionString)
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Postgres", connectionString);
            host.UseSetting("Encryption:MasterKey", Convert.ToBase64String(new byte[32]));
            host.UseEnvironment("Testing");
        });
        using var response = await factory.CreateClient().GetAsync("/health");
        return response.StatusCode;
    }
}
