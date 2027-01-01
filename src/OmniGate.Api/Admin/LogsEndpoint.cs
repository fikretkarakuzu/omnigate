using Microsoft.EntityFrameworkCore;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Api.Admin;

/// <summary>Pages through the request logs, newest first.</summary>
public static class LogsEndpoint
{
    private const int MaxPage = 100_000;
    private const int MaxPageSize = 200;

    public static void MapLogsEndpoint(this IEndpointRouteBuilder admin) => admin.MapGet("/logs", ListAsync);

    private static async Task<IResult> ListAsync(
        [AsParameters] LogFilter filter, OmniGateDbContext db, CancellationToken cancellationToken,
        int page = 1, int pageSize = 50)
    {
        var errors = new Dictionary<string, string[]>();
        if (page is < 1 or > MaxPage)
        {
            errors["page"] = [$"Must be between 1 and {MaxPage}."];
        }

        if (pageSize is < 1 or > MaxPageSize)
        {
            errors["pageSize"] = [$"Must be between 1 and {MaxPageSize}."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var logs = filter.Apply(db.RequestLogs.AsNoTracking());
        var total = await logs.CountAsync(cancellationToken);
        var items = await logs
            .OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((page - 1) * pageSize)
            .Take(pageSize)
            .Select(x => new
            {
                x.Id,
                x.CreatedAt,
                x.Model,
                x.StatusCode,
                x.LatencyMs,
                x.IsStreaming,
                x.IsCacheHit,
                x.UpstreamAttempts,
                x.PromptTokens,
                x.CompletionTokens,
                x.ErrorMessage,
                x.ClientApiKeyId,
                // Names are null once the key has been deleted.
                ClientKeyName = db.ClientApiKeys.Where(k => k.Id == x.ClientApiKeyId).Select(k => k.Name).FirstOrDefault(),
                x.Provider,
                x.ProviderKeyId,
                ProviderKeyName = db.ProviderKeys.Where(k => k.Id == x.ProviderKeyId).Select(k => k.Name).FirstOrDefault(),
            })
            .ToListAsync(cancellationToken);
        return Results.Ok(new { page, pageSize, total, items });
    }

    private sealed record LogFilter(
        string? Model, ProviderType? Provider, Guid? ProviderKeyId, Guid? ClientKeyId, int? StatusCode, bool? CacheHit,
        bool? ErrorsOnly)
    {
        public IQueryable<RequestLog> Apply(IQueryable<RequestLog> logs)
        {
            logs = Model is null ? logs : logs.Where(x => x.Model == Model);
            logs = Provider is null ? logs : logs.Where(x => x.Provider == Provider);
            logs = ProviderKeyId is null ? logs : logs.Where(x => x.ProviderKeyId == ProviderKeyId);
            logs = ClientKeyId is null ? logs : logs.Where(x => x.ClientApiKeyId == ClientKeyId);
            logs = StatusCode is null ? logs : logs.Where(x => x.StatusCode == StatusCode);
            logs = CacheHit is null ? logs : logs.Where(x => x.IsCacheHit == CacheHit);
            return ErrorsOnly is not true
                ? logs
                : logs.Where(x => x.StatusCode >= 400 && x.StatusCode != RequestLog.ClientClosedRequest);
        }
    }
}
