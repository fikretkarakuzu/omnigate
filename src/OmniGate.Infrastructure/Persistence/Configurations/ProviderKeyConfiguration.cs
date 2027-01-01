using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OmniGate.Domain.Entities;

namespace OmniGate.Infrastructure.Persistence.Configurations;

internal sealed class ProviderKeyConfiguration : IEntityTypeConfiguration<ProviderKey>
{
    public void Configure(EntityTypeBuilder<ProviderKey> builder)
    {
        builder.ToTable("provider_keys", t => t.HasCheckConstraint("CK_provider_keys_weight", "\"Weight\" > 0"));
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.Property(x => x.EncryptedApiKey).HasMaxLength(2048);
        builder.Property(x => x.BaseUrl).HasMaxLength(512);
        builder.HasIndex(x => x.Name).IsUnique();
        builder.HasIndex(x => new { x.Provider, x.IsEnabled });
    }
}
