namespace OmniGate.Application.Caching;

public sealed class PromptCacheOptions
{
    public const string SectionName = "PromptCache";

    public TimeSpan Ttl { get; set; } = TimeSpan.FromHours(1);

    /// <summary>Larger responses are relayed but not cached, which bounds the memory held per request.</summary>
    public int MaxResponseBytes { get; set; } = 1024 * 1024;

    public bool IsValid() => Ttl >= TimeSpan.FromSeconds(1) && MaxResponseBytes > 0;
}
