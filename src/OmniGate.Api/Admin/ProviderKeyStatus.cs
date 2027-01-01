using OmniGate.Domain.Entities;

namespace OmniGate.Api.Admin;

public enum ProviderKeyStatus
{
    Active,

    /// <summary>Resting after a 429 or 5xx. Returns to rotation by itself.</summary>
    Cooldown,

    Disabled,

    /// <summary>No longer exists; only its past usage is known.</summary>
    Deleted,
}

/// <param name="CooldownSeconds">Time until the key returns to rotation; null when it is not resting.</param>
public sealed record ProviderKeyState(ProviderKeyStatus Status, int? CooldownSeconds)
{
    /// <param name="key">Null for a deleted key.</param>
    public static ProviderKeyState Of(ProviderKey? key, IReadOnlyDictionary<Guid, TimeSpan> cooldowns)
    {
        if (key is null)
        {
            return new(ProviderKeyStatus.Deleted, null);
        }

        int? cooldown = cooldowns.TryGetValue(key.Id, out var remaining) ? (int)Math.Ceiling(remaining.TotalSeconds) : null;
        var status = !key.IsEnabled ? ProviderKeyStatus.Disabled
            : cooldown is not null ? ProviderKeyStatus.Cooldown
            : ProviderKeyStatus.Active;
        return new(status, cooldown);
    }
}
