namespace OmniGate.Tests.Gateway;

/// <summary>The containers a running gateway depends on.</summary>
public sealed class GatewayFixture : IAsyncLifetime
{
    public PostgresFixture Postgres { get; } = new();
    public RedisFixture Redis { get; } = new();
    public RabbitMqFixture RabbitMq { get; } = new();

    public Task InitializeAsync() =>
        Task.WhenAll(Postgres.InitializeAsync(), Redis.InitializeAsync(), RabbitMq.InitializeAsync());

    public Task DisposeAsync() =>
        Task.WhenAll(Postgres.DisposeAsync(), Redis.DisposeAsync(), RabbitMq.DisposeAsync());
}

[CollectionDefinition(Name)]
public sealed class GatewayCollection : ICollectionFixture<GatewayFixture>
{
    public const string Name = "gateway";
}
