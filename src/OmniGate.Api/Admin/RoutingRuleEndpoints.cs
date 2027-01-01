using Microsoft.EntityFrameworkCore;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Api.Admin;

/// <summary>Manages which provider serves a model. Changes apply to the next request.</summary>
public static class RoutingRuleEndpoints
{
    private const int MaxModelLength = 128;

    public static void MapRoutingRuleEndpoints(this IEndpointRouteBuilder admin)
    {
        admin.MapGet("/routing-rules", ListAsync);
        admin.MapPost("/routing-rules", CreateAsync);
        admin.MapPatch("/routing-rules/{id:guid}", UpdateAsync);
        admin.MapDelete("/routing-rules/{id:guid}", DeleteAsync);
    }

    private static async Task<IResult> ListAsync(OmniGateDbContext db, CancellationToken cancellationToken)
    {
        var rules = await db.RoutingRules.AsNoTracking()
            .OrderBy(x => x.Model).ThenBy(x => x.Priority).ToListAsync(cancellationToken);
        return Results.Ok(new { routingRules = rules.Select(RoutingRuleView.Of) });
    }

    private static async Task<IResult> CreateAsync(
        NewRoutingRule input, OmniGateDbContext db, CancellationToken cancellationToken)
    {
        if (input.Model is null)
        {
            return AdminErrors.Required("model");
        }

        if (input.Provider is not { } provider)
        {
            return AdminErrors.Required("provider");
        }

        var rule = new RoutingRule { Model = input.Model, Provider = provider };
        db.RoutingRules.Add(rule);
        return await SaveAsync(
            rule, new(null, null, input.UpstreamModel, input.Priority, input.IsEnabled), db,
            StatusCodes.Status201Created, cancellationToken);
    }

    private static async Task<IResult> UpdateAsync(
        Guid id, RoutingRuleChange input, OmniGateDbContext db, CancellationToken cancellationToken)
    {
        if (input == RoutingRuleChange.None)
        {
            return Results.Problem("Nothing to change.", statusCode: StatusCodes.Status400BadRequest);
        }

        var rule = await db.RoutingRules.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        return rule is null
            ? Results.NotFound()
            : await SaveAsync(rule, input, db, StatusCodes.Status200OK, cancellationToken);
    }

    private static async Task<IResult> DeleteAsync(
        Guid id, OmniGateDbContext db, CancellationToken cancellationToken) =>
        await db.RoutingRules.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken) > 0
            ? Results.NoContent()
            : Results.NotFound();

    private static async Task<IResult> SaveAsync(
        RoutingRule rule, RoutingRuleChange change, OmniGateDbContext db, int successStatus,
        CancellationToken cancellationToken)
    {
        rule.Model = change.Model ?? rule.Model;
        rule.Provider = change.Provider ?? rule.Provider;
        rule.UpstreamModel = change.UpstreamModel is null ? rule.UpstreamModel
            : change.UpstreamModel.Length == 0 ? null
            : change.UpstreamModel;
        rule.Priority = change.Priority ?? rule.Priority;
        rule.IsEnabled = change.IsEnabled ?? rule.IsEnabled;

        var errors = new Dictionary<string, string[]>();
        CheckModelName("model", rule.Model, errors);
        if (rule.UpstreamModel is not null)
        {
            CheckModelName("upstreamModel", rule.UpstreamModel, errors);
        }

        if (rule.Priority < 0)
        {
            errors["priority"] = ["Must be at least 0."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (ex.IsUniqueViolation())
        {
            return AdminErrors.Conflict($"The model '{rule.Model}' already has a rule with priority {rule.Priority}.");
        }

        return Results.Json(RoutingRuleView.Of(rule), statusCode: successStatus);
    }

    private static void CheckModelName(string field, string name, Dictionary<string, string[]> errors)
    {
        // Names must match exactly, so a pasted space would make the rule silently useless.
        if (name.Length is 0 or > MaxModelLength || name.Any(c => char.IsWhiteSpace(c) || char.IsControl(c)))
        {
            errors[field] = [$"Must be 1 to {MaxModelLength} characters without spaces."];
        }
    }

    private sealed record NewRoutingRule(
        string? Model, ProviderType? Provider, string? UpstreamModel = null, int Priority = 0, bool IsEnabled = true);

    /// <summary>Absent fields stay as they are. An empty <see cref="UpstreamModel"/> removes the override.</summary>
    private sealed record RoutingRuleChange(
        string? Model, ProviderType? Provider, string? UpstreamModel, int? Priority, bool? IsEnabled)
    {
        public static readonly RoutingRuleChange None = new(null, null, null, null, null);
    }

    private sealed record RoutingRuleView(
        Guid Id, string Model, ProviderType Provider, string? UpstreamModel, int Priority, bool IsEnabled,
        DateTimeOffset CreatedAt)
    {
        public static RoutingRuleView Of(RoutingRule rule) =>
            new(rule.Id, rule.Model, rule.Provider, rule.UpstreamModel, rule.Priority, rule.IsEnabled, rule.CreatedAt);
    }
}
