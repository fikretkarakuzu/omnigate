using MassTransit;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using OmniGate.Application.Telemetry;
using OmniGate.Domain.Entities;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Worker;

/// <summary>Stores each <see cref="RequestCompletedEvent"/> as a <see cref="RequestLog"/>.</summary>
public sealed class RequestCompletedConsumer(OmniGateDbContext db) : IConsumer<RequestCompletedEvent>
{
    public async Task Consume(ConsumeContext<RequestCompletedEvent> context)
    {
        var completed = context.Message;
        db.RequestLogs.Add(new RequestLog
        {
            Id = completed.Id,
            ClientApiKeyId = completed.ClientApiKeyId,
            ProviderKeyId = completed.ProviderKeyId,
            Provider = completed.Provider,
            Model = completed.Model,
            StatusCode = completed.StatusCode,
            LatencyMs = completed.LatencyMs,
            PromptTokens = completed.PromptTokens,
            CompletionTokens = completed.CompletionTokens,
            IsStreaming = completed.IsStreaming,
            IsCacheHit = completed.IsCacheHit,
            UpstreamAttempts = completed.UpstreamAttempts,
            ErrorMessage = completed.ErrorMessage,
            CreatedAt = completed.CreatedAt,
        });

        try
        {
            await db.SaveChangesAsync(context.CancellationToken);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // Delivered before: RabbitMQ repeats messages whose acknowledgement got lost.
        }
    }
}
