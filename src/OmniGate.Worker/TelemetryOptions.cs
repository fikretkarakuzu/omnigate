namespace OmniGate.Worker;

/// <summary>How often a failed write is repeated before the event goes to the dead letter queue.</summary>
public sealed class TelemetryOptions
{
    public const string SectionName = "Telemetry";

    /// <summary>The defaults keep trying for about four minutes, enough to ride out a database restart.</summary>
    public int RetryLimit { get; set; } = 8;

    public TimeSpan MinRetryInterval { get; set; } = TimeSpan.FromSeconds(1);
    public TimeSpan MaxRetryInterval { get; set; } = TimeSpan.FromMinutes(1);

    public bool IsValid() =>
        RetryLimit > 0 && MinRetryInterval > TimeSpan.Zero && MaxRetryInterval >= MinRetryInterval;
}
