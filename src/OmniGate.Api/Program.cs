using OmniGate.Api;
using OmniGate.Api.Endpoints;
using OmniGate.Api.Middleware;
using OmniGate.Infrastructure;
using OmniGate.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOmniGatePersistence();
builder.Services.AddOmniGateSecurity();
builder.Services.AddOmniGateProxy();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddHealthChecks().AddDbContextCheck<OmniGateDbContext>("postgres");

var app = builder.Build();

if (args is ["seed"])
{
    Console.WriteLine($"Model:      {MockSeeder.Model}");
    Console.WriteLine($"Client key: {await MockSeeder.SeedAsync(app.Services)}");
    return;
}

app.UseWhen(context => context.Request.Path.StartsWithSegments("/v1"), v1 =>
{
    v1.UseMiddleware<GatewayErrorMiddleware>();
    v1.UseMiddleware<ClientApiKeyMiddleware>();
});

app.MapHealthChecks("/health");
app.MapOpenAiEndpoints();

app.Run();

public partial class Program;
