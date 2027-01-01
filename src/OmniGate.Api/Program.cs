using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using OmniGate.Api;
using OmniGate.Api.Admin;
using OmniGate.Api.Endpoints;
using OmniGate.Api.Middleware;
using OmniGate.Infrastructure;
using OmniGate.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOmniGatePersistence();
builder.Services.AddOmniGateRedis();
builder.Services.AddOmniGateSecurity();
builder.Services.AddOmniGateProxy();
builder.Services.AddOmniGateTelemetryPublisher();
builder.Services.AddOptions<AdminOptions>()
    .BindConfiguration(AdminOptions.SectionName)
    .Validate(o => o.IsValid(), $"Admin:ApiKey must have at least {AdminOptions.MinKeyLength} characters.")
    .ValidateOnStart();
builder.Services.ConfigureHttpJsonOptions(json =>
    json.SerializerOptions.Converters.Add(new JsonStringEnumConverter(allowIntegerValues: false)));
// Malformed admin requests get a problem response in every environment instead of an exception in development.
builder.Services.Configure<RouteHandlerOptions>(routes => routes.ThrowOnBadRequest = false);
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHealthChecks()
    .AddDbContextCheck<OmniGateDbContext>("postgres")
    // Degraded still answers 200: the gateway keeps serving without Redis, so it must stay in load balancing.
    .AddCheck<RedisHealthCheck>("redis", HealthStatus.Degraded);

var app = builder.Build();

// For deployments without the EF tools, such as the containers. Needs only the PostgreSQL connection string.
if (args is ["migrate"])
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<OmniGateDbContext>().Database.MigrateAsync();
    Console.WriteLine("The database is up to date.");
    return;
}

if (args is ["seed"])
{
    Console.WriteLine($"Model:      {MockSeeder.Model}");
    Console.WriteLine($"Client key: {await MockSeeder.SeedAsync(app.Services)}");
    return;
}

app.UseWhen(context => context.Request.Path.StartsWithSegments("/v1"), v1 =>
{
    v1.UseMiddleware<RequestTelemetryMiddleware>();
    v1.UseMiddleware<GatewayErrorMiddleware>();
    v1.UseMiddleware<ClientApiKeyMiddleware>();
    v1.UseMiddleware<RateLimitMiddleware>();
});

app.UseWhen(context => context.Request.Path.StartsWithSegments("/admin"), admin =>
{
    admin.UseStatusCodePages();
    admin.UseMiddleware<AdminApiKeyMiddleware>();
});

app.MapHealthChecks("/health");
app.MapOpenAiEndpoints();
var admin = app.MapGroup("/admin");
admin.MapKeyEndpoints();
admin.MapRoutingRuleEndpoints();
admin.MapStatsEndpoint();
admin.MapLogsEndpoint();

app.Run();

public partial class Program;
