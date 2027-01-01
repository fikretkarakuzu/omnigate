using System.Diagnostics;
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
    private const string UnreachableRabbitMq = "amqp://127.0.0.1:1";

    [Fact]
    public Task Healthy_when_every_dependency_is_reachable() => AssertHealthAsync(HttpStatusCode.OK, "Healthy");

    [Fact]
    public Task Unavailable_when_postgres_is_down() =>
        AssertHealthAsync(HttpStatusCode.ServiceUnavailable, "Unhealthy", postgres: UnreachablePostgres);

    [Fact]
    public Task Degraded_but_in_service_when_redis_is_down() =>
        AssertHealthAsync(HttpStatusCode.OK, "Degraded", redis: UnreachableRedis);

    [Fact]
    public Task Degraded_but_in_service_when_rabbitmq_is_down() =>
        AssertHealthAsync(HttpStatusCode.OK, "Degraded", rabbitMq: UnreachableRabbitMq);

    private async Task AssertHealthAsync(
        HttpStatusCode status, string body, string? postgres = null, string? redis = null, string? rabbitMq = null)
    {
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(host =>
        {
            host.UseSetting("ConnectionStrings:Postgres", postgres ?? fixture.Postgres.ConnectionString);
            host.UseSetting("ConnectionStrings:Redis", redis ?? fixture.Redis.ConnectionString);
            host.UseSetting("ConnectionStrings:RabbitMq", rabbitMq ?? fixture.RabbitMq.ConnectionString);
            host.UseSetting("Encryption:MasterKey", Convert.ToBase64String(new byte[32]));
            host.UseSetting("Admin:ApiKey", new string('a', 32));
            host.UseEnvironment("Testing");
        });
        var client = factory.CreateClient();

        // The RabbitMQ connection is opened in the background, so a healthy gateway starts out as degraded.
        (HttpStatusCode, string) health;
        var elapsed = Stopwatch.StartNew();
        do
        {
            await Task.Delay(100);
            using var response = await client.GetAsync("/health");
            health = (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        while (health != (status, body) && elapsed.Elapsed < TimeSpan.FromSeconds(20));

        Assert.Equal((status, body), health);
    }
}
