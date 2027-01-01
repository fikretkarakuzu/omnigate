namespace OmniGate.Api.Admin;

public sealed class AdminOptions
{
    public const string SectionName = "Admin";
    public const int MinKeyLength = 32;

    /// <summary>Opens the whole admin API. Independent of client keys; supply it like any other secret.</summary>
    public string ApiKey { get; set; } = "";

    public bool IsValid() => ApiKey.Length >= MinKeyLength;
}
