using Microsoft.EntityFrameworkCore;
using Npgsql;
using OmniGate.Application.Routing;
using OmniGate.Domain.Entities;
using OmniGate.Domain.Enums;
using OmniGate.Domain.Interfaces;
using OmniGate.Infrastructure.Persistence;

namespace OmniGate.Api.Admin;

/// <summary>
/// Manages client and provider keys. A client key is readable once, in the response that creates it; a provider
/// key's secret never is.
/// </summary>
public static class KeyEndpoints
{
    private const int MaxNameLength = 128;
    private const int MaxBaseUrlLength = 512;
    private const int MaxSecretLength = 1024; // leaves room for the encryption overhead in the column

    public static void MapKeyEndpoints(this IEndpointRouteBuilder admin)
    {
        admin.MapGet("/keys", ListAsync);
        admin.MapPost("/keys/client", CreateClientKeyAsync);
        admin.MapPatch("/keys/client/{id:guid}", ToggleClientKeyAsync);
        admin.MapDelete("/keys/client/{id:guid}", DeleteClientKeyAsync);
        admin.MapPost("/keys/provider", CreateProviderKeyAsync);
        admin.MapPatch("/keys/provider/{id:guid}", ToggleProviderKeyAsync);
        admin.MapDelete("/keys/provider/{id:guid}", DeleteProviderKeyAsync);
    }

    private static async Task<IResult> ListAsync(
        OmniGateDbContext db, IKeyPoolState pool, CancellationToken cancellationToken)
    {
        var clientKeys = await db.ClientApiKeys.AsNoTracking()
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        var providerKeys = await db.ProviderKeys.AsNoTracking()
            .OrderBy(x => x.CreatedAt).ThenBy(x => x.Id).ToListAsync(cancellationToken);
        var cooldowns = await pool.GetCooldownsAsync(providerKeys.Select(x => x.Id).ToList(), cancellationToken);
        return Results.Ok(new
        {
            clientKeys = clientKeys.Select(ClientKeyView.Of),
            providerKeys = providerKeys.Select(x => ProviderKeyView.Of(x, cooldowns)),
        });
    }

    private static async Task<IResult> CreateClientKeyAsync(
        NewClientKey input, OmniGateDbContext db, IClientKeyService keys, TimeProvider clock,
        CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        CheckName(input.Name, errors);
        if (input.RequestsPerMinute < 1)
        {
            errors["requestsPerMinute"] = ["Must be at least 1."];
        }

        if (input.ExpiresAt <= clock.GetUtcNow())
        {
            errors["expiresAt"] = ["Must be in the future."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var generated = keys.Generate();
        var key = new ClientApiKey
        {
            Name = input.Name!,
            KeyHash = generated.Hash,
            KeyPrefix = generated.Prefix,
            RequestsPerMinute = input.RequestsPerMinute,
            ExpiresAt = input.ExpiresAt?.ToUniversalTime(),
        };
        db.ClientApiKeys.Add(key);
        await db.SaveChangesAsync(cancellationToken);
        return Results.Json(
            new { key = generated.PlaintextKey, clientKey = ClientKeyView.Of(key) },
            statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ToggleClientKeyAsync(
        Guid id, ClientKeyToggle input, OmniGateDbContext db, CancellationToken cancellationToken)
    {
        if (input.IsActive is not { } isActive)
        {
            return Required("isActive");
        }

        var key = await db.ClientApiKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (key is null)
        {
            return Results.NotFound();
        }

        key.IsActive = isActive;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(ClientKeyView.Of(key));
    }

    private static async Task<IResult> DeleteClientKeyAsync(
        Guid id, OmniGateDbContext db, CancellationToken cancellationToken) =>
        await db.ClientApiKeys.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken) > 0
            ? Results.NoContent()
            : Results.NotFound();

    private static async Task<IResult> CreateProviderKeyAsync(
        NewProviderKey input, OmniGateDbContext db, ISecretProtector secrets, CancellationToken cancellationToken)
    {
        var errors = new Dictionary<string, string[]>();
        CheckName(input.Name, errors);
        if (input.Provider is not { } provider)
        {
            errors["provider"] = [$"Must be one of {string.Join(", ", Enum.GetNames<ProviderType>())}."];
            provider = default;
        }

        // Spaces and line breaks are usually pasted by accident, and would make every upstream request fail.
        if (input.ApiKey is not { Length: > 0 and <= MaxSecretLength } || input.ApiKey.Any(c => c is <= ' ' or > '~'))
        {
            errors["apiKey"] = [$"Must be 1 to {MaxSecretLength} printable ASCII characters without spaces."];
        }

        if (input.BaseUrl is not null
            && !(input.BaseUrl.Length <= MaxBaseUrlLength
                && Uri.TryCreate(input.BaseUrl, UriKind.Absolute, out var url)
                && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps)))
        {
            errors["baseUrl"] = [$"Must be an absolute http or https URL of at most {MaxBaseUrlLength} characters."];
        }

        if (input.Weight < 1)
        {
            errors["weight"] = ["Must be at least 1."];
        }

        if (errors.Count > 0)
        {
            return Results.ValidationProblem(errors);
        }

        var key = new ProviderKey
        {
            Name = input.Name!,
            Provider = provider,
            EncryptedApiKey = secrets.Encrypt(input.ApiKey!),
            BaseUrl = input.BaseUrl,
            Weight = input.Weight,
        };
        db.ProviderKeys.Add(key);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex)
            when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            return Results.Problem("A provider key with this name already exists.", statusCode: StatusCodes.Status409Conflict);
        }

        return Results.Json(
            ProviderKeyView.Of(key, new Dictionary<Guid, TimeSpan>()), statusCode: StatusCodes.Status201Created);
    }

    private static async Task<IResult> ToggleProviderKeyAsync(
        Guid id, ProviderKeyToggle input, OmniGateDbContext db, IKeyPoolState pool, CancellationToken cancellationToken)
    {
        if (input.IsEnabled is not { } isEnabled)
        {
            return Required("isEnabled");
        }

        var key = await db.ProviderKeys.SingleOrDefaultAsync(x => x.Id == id, cancellationToken);
        if (key is null)
        {
            return Results.NotFound();
        }

        key.IsEnabled = isEnabled;
        await db.SaveChangesAsync(cancellationToken);
        return Results.Ok(ProviderKeyView.Of(key, await pool.GetCooldownsAsync([id], cancellationToken)));
    }

    private static async Task<IResult> DeleteProviderKeyAsync(
        Guid id, OmniGateDbContext db, CancellationToken cancellationToken) =>
        await db.ProviderKeys.Where(x => x.Id == id).ExecuteDeleteAsync(cancellationToken) > 0
            ? Results.NoContent()
            : Results.NotFound();

    private static void CheckName(string? name, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > MaxNameLength || name.Any(char.IsControl))
        {
            errors["name"] = [$"Must be 1 to {MaxNameLength} characters without control characters."];
        }
    }

    private static IResult Required(string field) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = ["Is required."] });

    private sealed record NewClientKey(string? Name, int RequestsPerMinute = 60, DateTimeOffset? ExpiresAt = null);

    private sealed record ClientKeyToggle(bool? IsActive);

    private sealed record NewProviderKey(
        string? Name, ProviderType? Provider, string? ApiKey, string? BaseUrl = null, int Weight = 1)
    {
        // The generated ToString would print the credential.
        public override string ToString() => $"{Provider} key '{Name}'";
    }

    private sealed record ProviderKeyToggle(bool? IsEnabled);

    private sealed record ClientKeyView(
        Guid Id, string Name, string KeyPrefix, int RequestsPerMinute, bool IsActive,
        DateTimeOffset CreatedAt, DateTimeOffset? ExpiresAt)
    {
        public static ClientKeyView Of(ClientApiKey key) =>
            new(key.Id, key.Name, key.KeyPrefix, key.RequestsPerMinute, key.IsActive, key.CreatedAt, key.ExpiresAt);
    }

    private sealed record ProviderKeyView(
        Guid Id, string Name, ProviderType Provider, string? BaseUrl, int Weight, bool IsEnabled,
        ProviderKeyStatus Status, int? CooldownSeconds, DateTimeOffset CreatedAt)
    {
        public static ProviderKeyView Of(ProviderKey key, IReadOnlyDictionary<Guid, TimeSpan> cooldowns)
        {
            var state = ProviderKeyState.Of(key, cooldowns);
            return new(key.Id, key.Name, key.Provider, key.BaseUrl, key.Weight, key.IsEnabled,
                state.Status, state.CooldownSeconds, key.CreatedAt);
        }
    }
}
