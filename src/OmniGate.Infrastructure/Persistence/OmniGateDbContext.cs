using Microsoft.EntityFrameworkCore;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;

namespace OmniGate.Infrastructure.Persistence;

public class OmniGateDbContext(DbContextOptions<OmniGateDbContext> options) : DbContext(options)
{
    public DbSet<ClientApiKey> ClientApiKeys => Set<ClientApiKey>();
    public DbSet<ProviderKey> ProviderKeys => Set<ProviderKey>();
    public DbSet<RoutingRule> RoutingRules => Set<RoutingRule>();
    public DbSet<RequestLog> RequestLogs => Set<RequestLog>();

    protected override void ConfigureConventions(ModelConfigurationBuilder builder) =>
        builder.Properties<ProviderType>().HaveConversion<string>().HaveMaxLength(32);

    protected override void OnModelCreating(ModelBuilder builder) =>
        builder.ApplyConfigurationsFromAssembly(typeof(OmniGateDbContext).Assembly);
}
