using OmniGate.Infrastructure;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddOmniGatePersistence();

var host = builder.Build();
host.Run();
