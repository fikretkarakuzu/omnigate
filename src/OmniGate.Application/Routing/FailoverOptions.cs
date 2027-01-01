namespace OmniGate.Application.Routing;

public sealed class FailoverOptions
{
    public const string SectionName = "Failover";

    /// <summary>Most provider keys tried for one request. A key is never tried twice.</summary>
    public int MaxAttempts { get; set; } = 5;

    /// <summary>How long a failing key is rested when the provider does not say.</summary>
    public TimeSpan Cooldown { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>Upper bound for a cooldown requested by the provider through <c>Retry-After</c>.</summary>
    public TimeSpan MaxCooldown { get; set; } = TimeSpan.FromMinutes(10);

    public bool IsValid() => MaxAttempts > 0 && Cooldown >= TimeSpan.FromSeconds(1) && MaxCooldown >= Cooldown;
}
