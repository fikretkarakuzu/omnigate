using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using OmniGate.Domain.Entities;
using OmniGate.Tests.Gateway;
using OmniGate.Worker;

namespace OmniGate.Tests.Telemetry;

/// <summary>The real API and worker, connected through their own RabbitMQ virtual host and database.</summary>
internal sealed class TelemetryPipeline : IAsyncDisposable
{
    public const int RetryLimit = 3;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(40);

    private IHost? _worker;

    private TelemetryPipeline(GatewayHost gateway, string rabbitMq)
    {
        Gateway = gateway;
        RabbitMq = rabbitMq;
    }

    public GatewayHost Gateway { get; }
    public string RabbitMq { get; }

    public static async Task<TelemetryPipeline> StartAsync(GatewayFixture fixture, bool startWorker = true)
    {
        var rabbitMq = await fixture.RabbitMq.CreateVirtualHostAsync();
        var gateway = await GatewayHost.StartAsync(fixture, ("ConnectionStrings:RabbitMq", rabbitMq));
        var pipeline = new TelemetryPipeline(gateway, rabbitMq);
        if (startWorker)
        {
            await pipeline.StartWorkerAsync();
        }

        return pipeline;
    }

    public async Task StartWorkerAsync()
    {
        _worker = WorkerHost.Build(
        [
            $"--ConnectionStrings:Postgres={Gateway.PostgresConnectionString}",
            $"--ConnectionStrings:RabbitMq={RabbitMq}",
            $"--Telemetry:RetryLimit={RetryLimit}",
            "--Telemetry:MinRetryInterval=00:00:00.050",
            "--Telemetry:MaxRetryInterval=00:00:00.200",
        ]);
        await _worker.StartAsync();
    }

    public async Task StopWorkerAsync()
    {
        if (_worker is not null)
        {
            await _worker.StopAsync();
            _worker.Dispose();
            _worker = null;
        }
    }

    /// <summary>Waits until at least this many requests are logged, and returns the logs oldest first.</summary>
    public Task<List<RequestLog>> WaitForLogsAsync(int count) =>
        WaitForAsync(
            async () =>
            {
                await using var db = Gateway.CreateDbContext();
                return await db.RequestLogs.AsNoTracking().OrderBy(x => x.CreatedAt).ToListAsync();
            },
            logs => logs.Count >= count);

    public static async Task<T> WaitForAsync<T>(Func<Task<T>> read, Func<T, bool> isDone)
    {
        var elapsed = Stopwatch.StartNew();
        while (true)
        {
            var value = await read();
            if (isDone(value))
            {
                return value;
            }

            Assert.True(elapsed.Elapsed < Timeout, $"Still waiting after {Timeout}. Last value: {value}");
            await Task.Delay(50);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopWorkerAsync();
        await Gateway.DisposeAsync();
    }
}
