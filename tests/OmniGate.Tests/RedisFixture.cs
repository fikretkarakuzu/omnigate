using StackExchange.Redis;
using Testcontainers.Redis;

namespace OmniGate.Tests;

/// <summary>A real Redis 7 container.</summary>
public sealed class RedisFixture : IAsyncLifetime
{
    private readonly RedisContainer _container = new RedisBuilder("redis:7-alpine").Build();
    private ConnectionMultiplexer? _connection;

    public string ConnectionString => _container.GetConnectionString();

    public IDatabase Database => _connection!.GetDatabase();

    public int CountKeys(string pattern) => Server.Keys(pattern: pattern).Count();

    public Task FlushAsync() => Server.FlushAllDatabasesAsync();

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        _connection = await ConnectionMultiplexer.ConnectAsync(ConnectionString + ",allowAdmin=true");
    }

    public async Task DisposeAsync()
    {
        if (_connection is not null)
        {
            await _connection.DisposeAsync();
        }

        await _container.DisposeAsync();
    }

    private IServer Server => _connection!.GetServers().Single();
}
