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
        builder.Property(x => x.Model).HasMaxLength(RequestLog.MaxModelLength);
        builder.Property(x => x.ErrorMessage).HasMaxLength(RequestLog.MaxErrorMessageLength);
        builder.HasIndex(x => x.CreatedAt);
        builder.HasIndex(x => new { x.ClientApiKeyId, x.CreatedAt });
    }
}
