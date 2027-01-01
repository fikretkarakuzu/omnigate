using MassTransit;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using OmniGate.Application.Telemetry;

namespace OmniGate.Infrastructure.Messaging;

/// <summary>What the gateway and the worker must agree on to exchange messages.</summary>
public static class RabbitMqTopology
{
    /// <summary>
    /// Name of the queue and of the exchange in front of it. Messages that keep failing end up in the dead
    /// letter queue <c>request-completed_error</c>.
    /// </summary>
    public const string RequestCompleted = "request-completed";

    /// <summary>Connects to <c>ConnectionStrings:RabbitMq</c> (<c>amqp://user:password@host:port/vhost</c>).</summary>
    public static void UseOmniGateTopology(this IRabbitMqBusFactoryConfigurator rabbit, IServiceProvider services)
    {
        var connectionString = services.GetRequiredService<IConfiguration>().GetConnectionString("RabbitMq")
            ?? throw new InvalidOperationException("ConnectionStrings:RabbitMq is not configured.");
        rabbit.Host(new Uri(connectionString));
        rabbit.Message<RequestCompletedEvent>(message => message.SetEntityName(RequestCompleted));
    }
}
