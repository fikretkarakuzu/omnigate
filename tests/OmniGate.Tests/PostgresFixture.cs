using Microsoft.EntityFrameworkCore;
using Npgsql;
using OmniGate.Infrastructure.Persistence;
using Testcontainers.PostgreSql;

namespace OmniGate.Tests;

/// <summary>A real PostgreSQL 16 container with the EF migrations applied.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder("postgres:16-alpine").Build();

    public string ConnectionString => _container.GetConnectionString();

    public OmniGateDbContext CreateContext() => CreateContext(ConnectionString);

    public static OmniGateDbContext CreateContext(string connectionString) =>
        new(new DbContextOptionsBuilder<OmniGateDbContext>().UseNpgsql(connectionString).Options);

    /// <summary>Creates an empty, migrated database for tests that must not see other tests' provider keys.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var connectionString = new NpgsqlConnectionStringBuilder(ConnectionString)
        {
            Database = $"test_{Guid.NewGuid():N}",
        }.ConnectionString;
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync();
        return connectionString;
    }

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
