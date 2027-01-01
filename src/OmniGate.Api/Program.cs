using OmniGate.Infrastructure;
using OmniGate.Infrastructure.Persistence;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddOmniGatePersistence();
builder.Services.AddOmniGateSecurity();
builder.Services.AddHealthChecks().AddDbContextCheck<OmniGateDbContext>("postgres");

var app = builder.Build();

app.MapHealthChecks("/health");

app.Run();

public partial class Program;
