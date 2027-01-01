using System.Threading.Channels;
using MassTransit;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OmniGate.Application.Telemetry;

namespace OmniGate.Infrastructure.Messaging;

/// <summary>
/// Publishes request events to RabbitMQ from a background loop. MassTransit's publish waits for the broker, and
/// during an outage for as long as it lasts, so requests only ever touch the in-memory buffer.
/// </summary>
public sealed class RequestTelemetryPublisher(IBus bus, ILogger<RequestTelemetryPublisher> logger)
    : BackgroundService, IRequestTelemetry
{
    private const int BufferSize = 10_000;
    private const int MaxBatchSize = 100;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(5);

    private readonly Channel<RequestCompletedEvent> _buffer = Channel.CreateBounded<RequestCompletedEvent>(
        new BoundedChannelOptions(BufferSize) { SingleReader = true });
    private int _dropped;

    public void Record(RequestCompletedEvent completed)
    {
        if (!_buffer.Writer.TryWrite(completed) && Interlocked.Increment(ref _dropped) == 1)
        {
            logger.LogWarning("Telemetry buffer is full; dropping request events until RabbitMQ accepts them again");
        }
    }

    /// <summary>Gives buffered events a moment to reach the broker. Runs after the server stopped taking requests.</summary>
    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _buffer.Writer.TryComplete();
        if (ExecuteTask is { } publishing)
        {
            await Task.WhenAny(publishing, Task.Delay(DrainTimeout, cancellationToken));
        }

        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var batch = new List<RequestCompletedEvent>(MaxBatchSize);
        try
        {
            while (await _buffer.Reader.WaitToReadAsync(stoppingToken))
            {
                while (batch.Count < MaxBatchSize && _buffer.Reader.TryRead(out var completed))
                {
                    batch.Add(completed);
                }

                await PublishAsync(batch, stoppingToken);
                batch.Clear();
                if (Interlocked.Exchange(ref _dropped, 0) is > 0 and var dropped)
                {
                    logger.LogWarning("Dropped {Count} request events while the telemetry buffer was full", dropped);
                }
            }
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            logger.LogWarning(
                "Stopped with {Count} request events not delivered to RabbitMQ", batch.Count + _buffer.Reader.Count);
        }
    }

    private async Task PublishAsync(List<RequestCompletedEvent> batch, CancellationToken stoppingToken)
    {
        while (true)
        {
            try
            {
                await bus.PublishBatch(batch, stoppingToken);
                return;
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Part of the batch may have been delivered already; the consumer ignores repeated ids.
                logger.LogWarning(ex, "Publishing {Count} request events failed; trying again", batch.Count);
                await Task.Delay(RetryDelay, stoppingToken);
            }
        }
    }
}
