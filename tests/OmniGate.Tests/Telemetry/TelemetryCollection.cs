using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Telemetry;

/// <summary>Has its own containers, because these tests interrupt RabbitMQ.</summary>
[CollectionDefinition(Name)]
public sealed class TelemetryCollection : ICollectionFixture<GatewayFixture>
{
    public const string Name = "telemetry";
}
