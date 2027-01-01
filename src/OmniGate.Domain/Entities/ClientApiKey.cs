namespace OmniGate.Domain.Entities;

/// <summary>A key issued to a gateway consumer. Only the SHA-256 hash of the key is stored.</summary>
public class ClientApiKey
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public required string Name { get; set; }

    /// <summary>Lowercase hex SHA-256 of the full key.</summary>
    public required string KeyHash { get; set; }

    /// <summary>Leading characters of the key, kept so operators can recognise it.</summary>
    public required string KeyPrefix { get; set; }

    public int RequestsPerMinute { get; set; } = 60;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? ExpiresAt { get; set; }

    public bool IsUsableAt(DateTimeOffset now) => IsActive && (ExpiresAt is null || ExpiresAt > now);
}
