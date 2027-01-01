using Microsoft.EntityFrameworkCore;
using OmniGate.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace OmniGate.Tests;

/// <summary>A real PostgreSQL 16 container with the EF migrations applied.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public OmniGateDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<OmniGateDbContext>().UseNpgsql(ConnectionString).Options);

    public async Task InitializeAsync()
    {
        await _container.StartAsync();
        await using var db = CreateContext();
        await db.Database.MigrateAsync();
    }

    public Task DisposeAsync() => _container.DisposeAsync().AsTask();
}

[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "postgres";
}
