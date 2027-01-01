using System.Diagnostics;
using System.Net;
using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using OmniGate.Application.Telemetry;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Tests.Gateway;

namespace OmniGate.Tests.Telemetry;

/// <summary>How events travel from the gateway to PostgreSQL when something on the way fails.</summary>
[Collection(TelemetryCollection.Name)]
public class DeliveryTests(GatewayFixture fixture)
{
    private const string Queue = "request-completed";
    private const string DeadLetterQueue = "request-completed_error";
    private const string Chat = """{"model":"test-model","messages":[{"role":"user","content":"hi"}]}""";

    [Fact]
    public async Task Broker_outage_neither_slows_clients_down_nor_loses_events()
    {
        const int requests = 20;
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        await pipeline.Gateway.SaveAsync(
            pipeline.Gateway.NewProviderKey(ProviderType.Mock, "primary"),
            new RoutingRule { Model = GatewayHost.Model, Provider = ProviderType.Mock });
        var client = await pipeline.Gateway.CreateClientAsync();
        await SendAsync(client);
        await pipeline.WaitForLogsAsync(1);

        await fixture.RabbitMq.StopBrokerAsync();
        try
        {
            var slowest = TimeSpan.Zero;
            for (var i = 0; i < requests; i++)
            {
                var elapsed = Stopwatch.StartNew();
                // Publishing waits for as long as the broker is down, so awaiting it would run into this timeout.
                await SendAsync(client).WaitAsync(TimeSpan.FromSeconds(5));
                slowest = elapsed.Elapsed > slowest ? elapsed.Elapsed : slowest;
            }

            Assert.InRange(slowest, TimeSpan.Zero, TimeSpan.FromSeconds(1));
            Assert.Single(await pipeline.WaitForLogsAsync(1));
        }
        finally
        {
            await fixture.RabbitMq.StartBrokerAsync();
        }

        Assert.Equal(1 + requests, (await pipeline.WaitForLogsAsync(1 + requests)).Count);
    }

    [Fact]
    public async Task Events_wait_in_the_queue_until_a_worker_exists()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture, startWorker: false);
        Record(pipeline, NewEvent("early"));
        await TelemetryPipeline.WaitForAsync(
            () => RabbitMqFixture.CountMessagesAsync(pipeline.RabbitMq, Queue), count => count == 1);

        await pipeline.StartWorkerAsync();

        Assert.Equal("early", Assert.Single(await pipeline.WaitForLogsAsync(1)).Model);
    }

    [Fact]
    public async Task Stopping_gateway_delivers_what_it_has_buffered()
    {
        const int events = 1_000; // several batches, so that some are still buffered when the gateway stops
        var rabbitMq = await fixture.RabbitMq.CreateVirtualHostAsync();
        await using (var gateway = await GatewayHost.StartAsync(fixture, ("ConnectionStrings:RabbitMq", rabbitMq)))
        {
            var telemetry = gateway.Services.GetRequiredService<IRequestTelemetry>();
            for (var i = 0; i < events; i++)
            {
                telemetry.Record(NewEvent("last words"));
            }
        }

        Assert.Equal((uint)events, await RabbitMqFixture.CountMessagesAsync(rabbitMq, Queue));
    }

    [Fact]
    public async Task Full_buffer_drops_events_instead_of_blocking_or_failing()
    {
        await using var gateway = await GatewayHost.StartAsync(fixture, ("ConnectionStrings:RabbitMq", "amqp://127.0.0.1:1"));
        var telemetry = gateway.Services.GetRequiredService<IRequestTelemetry>();
        var completed = NewEvent("overflow");

        var elapsed = Stopwatch.StartNew();
        for (var i = 0; i < 50_000; i++)
        {
            telemetry.Record(completed);
        }

        Assert.InRange(elapsed.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task Failed_write_is_retried_until_it_succeeds()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        await FailInsertsAsync(pipeline, "nextval('attempts') <= 2");

        Record(pipeline, NewEvent("flaky"));

        Assert.Equal("flaky", Assert.Single(await pipeline.WaitForLogsAsync(1)).Model);
        Assert.Equal(3, await CountAttemptsAsync(pipeline));
        Assert.Equal(0u, await RabbitMqFixture.CountMessagesAsync(pipeline.RabbitMq, DeadLetterQueue));
    }

    [Fact]
    public async Task Event_that_keeps_failing_is_dead_lettered_and_can_be_replayed()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        await FailInsertsAsync(pipeline, "NEW.\"Model\" = 'poison' AND nextval('attempts') > 0");
        var poison = NewEvent("poison");

        Record(pipeline, poison);
        Record(pipeline, NewEvent("healthy"));

        await TelemetryPipeline.WaitForAsync(
            () => RabbitMqFixture.CountMessagesAsync(pipeline.RabbitMq, DeadLetterQueue), count => count == 1);
        Assert.Equal("healthy", Assert.Single(await pipeline.WaitForLogsAsync(1)).Model);
        Assert.Equal(1 + TelemetryPipeline.RetryLimit, await CountAttemptsAsync(pipeline));
        Assert.Equal(0u, await RabbitMqFixture.CountMessagesAsync(pipeline.RabbitMq, Queue));

        // Once the cause is fixed, moving the message back is all it takes.
        await ExecuteAsync(pipeline, "DROP TRIGGER fail_inserts ON request_logs");
        var (body, headers) = await RabbitMqFixture.MoveMessageAsync(pipeline.RabbitMq, DeadLetterQueue, Queue);
        Assert.Contains(poison.Id.ToString(), body);
        Assert.Contains("simulated failure", Encoding.UTF8.GetString((byte[])headers["MT-Fault-Message"]!));
        Assert.Contains(await pipeline.WaitForLogsAsync(2), log => log.Id == poison.Id && log.Model == "poison");
    }

    [Fact]
    public async Task Redelivered_event_is_stored_once()
    {
        await using var pipeline = await TelemetryPipeline.StartAsync(fixture);
        var completed = NewEvent("twice");

        Record(pipeline, completed);
        await pipeline.WaitForLogsAsync(1);
        Record(pipeline, completed);
        Record(pipeline, NewEvent("other"));
        await pipeline.WaitForLogsAsync(2);
        await pipeline.StopWorkerAsync(); // lets it finish what it has taken

        Assert.Equal(2, (await pipeline.WaitForLogsAsync(2)).Count);
        Assert.Equal(0u, await RabbitMqFixture.CountMessagesAsync(pipeline.RabbitMq, Queue));
        Assert.Equal(0u, await RabbitMqFixture.CountMessagesAsync(pipeline.RabbitMq, DeadLetterQueue));
    }

    private static RequestCompletedEvent NewEvent(string model) => new()
    {
        Id = Guid.NewGuid(),
        ClientApiKeyId = Guid.NewGuid(),
        Provider = ProviderType.Gemini,
        Model = model,
        StatusCode = 200,
        LatencyMs = 1,
        CreatedAt = DateTimeOffset.UtcNow,
    };

    private static void Record(TelemetryPipeline pipeline, RequestCompletedEvent completed) =>
        pipeline.Gateway.Services.GetRequiredService<IRequestTelemetry>().Record(completed);

    private static async Task SendAsync(HttpClient client)
    {
        using var response = await client.PostChatAsync(Chat);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        await response.Content.ReadAsStringAsync();
    }

    /// <summary>Makes PostgreSQL reject inserts while the condition holds. Sequences survive the rollback, so they count attempts.</summary>
    private static Task FailInsertsAsync(TelemetryPipeline pipeline, string condition) =>
        ExecuteAsync(pipeline, $"""
            CREATE SEQUENCE attempts;
            CREATE FUNCTION fail_inserts() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF {condition} THEN RAISE EXCEPTION 'simulated failure'; END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER fail_inserts BEFORE INSERT ON request_logs FOR EACH ROW EXECUTE FUNCTION fail_inserts();
            """);

    private static async Task<long> CountAttemptsAsync(TelemetryPipeline pipeline)
    {
        await using var db = pipeline.Gateway.CreateDbContext();
        return await db.Database.SqlQuery<long>($"SELECT last_value AS \"Value\" FROM attempts").SingleAsync();
    }

    private static async Task ExecuteAsync(TelemetryPipeline pipeline, string sql)
    {
        await using var db = pipeline.Gateway.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(sql);
    }
}
