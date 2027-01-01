using MassTransit;
using Microsoft.Extensions.Options;
using OmniGate.Infrastructure;
using OmniGate.Infrastructure.Messaging;

namespace OmniGate.Worker;

public static class WorkerHost
{
    public static IHost Build(string[] args)
    {
        var builder = Host.CreateApplicationBuilder(args);
        builder.Services.AddOmniGatePersistence();
        builder.Services.AddOptions<TelemetryOptions>()
            .BindConfiguration(TelemetryOptions.SectionName)
            .Validate(
                o => o.IsValid(),
                "Telemetry: RetryLimit and MinRetryInterval must be positive and MaxRetryInterval no shorter than MinRetryInterval.")
            .ValidateOnStart();
        builder.Services.AddMassTransit(bus =>
        {
            bus.DisableUsageTelemetry();
            bus.AddConsumer<RequestCompletedConsumer>();
            bus.UsingRabbitMq((context, rabbit) =>
            {
                rabbit.UseOmniGateTopology(context);
                rabbit.ReceiveEndpoint(RabbitMqTopology.RequestCompleted, endpoint =>
                {
                    // The queue's own exchange is the one events are published to, so there is nothing to bind.
                    endpoint.ConfigureConsumeTopology = false;
                    var options = context.GetRequiredService<IOptions<TelemetryOptions>>().Value;
                    endpoint.UseMessageRetry(retry => retry.Exponential(
                        options.RetryLimit, options.MinRetryInterval, options.MaxRetryInterval,
                        intervalDelta: options.MinRetryInterval * 2));
                    endpoint.ConfigureConsumer<RequestCompletedConsumer>(context);
                });
            });
        });
        return builder.Build();
    }
}
