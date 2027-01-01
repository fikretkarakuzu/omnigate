using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OmniGate.Domain.Entities;

namespace OmniGate.Infrastructure.Persistence.Configurations;

internal sealed class RequestLogConfiguration : IEntityTypeConfiguration<RequestLog>
{
    public void Configure(EntityTypeBuilder<RequestLog> builder)
    {
        builder.ToTable("request_logs");
        builder.Property(x => x.Id).ValueGeneratedNever();
        builder.Property(x => x.Model).HasMaxLength(128);
        builder.Property(x => x.ErrorMessage).HasMaxLength(1024);
        builder.HasIndex(x => x.CreatedAt);
        builder.HasIndex(x => new { x.ClientApiKeyId, x.CreatedAt });
    }
}
