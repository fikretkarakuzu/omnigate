namespace OmniGate.Application.Telemetry;

/// <summary>Accepts telemetry on the request path.</summary>
public interface IRequestTelemetry
{
    /// <summary>
    /// Hands the event over for publishing and returns at once. Never waits or throws: when events cannot be
    /// delivered for long enough, they are dropped rather than slowing requests down.
    /// </summary>
    void Record(RequestCompletedEvent completed);
}
