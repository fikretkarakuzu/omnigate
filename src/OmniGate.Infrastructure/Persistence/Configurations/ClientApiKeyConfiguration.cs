using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OmniGate.Domain.Entities;

namespace OmniGate.Infrastructure.Persistence.Configurations;

internal sealed class ClientApiKeyConfiguration : IEntityTypeConfiguration<ClientApiKey>
{
    public void Configure(EntityTypeBuilder<ClientApiKey> builder)
    {
        builder.ToTable("client_api_keys");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Name).HasMaxLength(128);
        builder.Property(x => x.KeyHash).HasMaxLength(64).IsFixedLength();
        builder.Property(x => x.KeyPrefix).HasMaxLength(16);
        builder.HasIndex(x => x.KeyHash).IsUnique();
    }
}
