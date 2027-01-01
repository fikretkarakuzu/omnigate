using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OmniGate.Domain.Entities;

namespace OmniGate.Infrastructure.Persistence.Configurations;

internal sealed class RoutingRuleConfiguration : IEntityTypeConfiguration<RoutingRule>
{
    public void Configure(EntityTypeBuilder<RoutingRule> builder)
    {
        builder.ToTable("routing_rules");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Model).HasMaxLength(128);
        builder.Property(x => x.UpstreamModel).HasMaxLength(128);
        // Unique so the order of a model's fallback chain is never ambiguous.
        builder.HasIndex(x => new { x.Model, x.Priority }).IsUnique();
    }
}
