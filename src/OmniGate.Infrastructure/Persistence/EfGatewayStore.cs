using Microsoft.EntityFrameworkCore;
using OmniGate.Application.Routing;
using OmniGate.Domain.Entities;

namespace OmniGate.Infrastructure.Persistence;

public sealed class EfGatewayStore(OmniGateDbContext db) : IGatewayStore
{
    public Task<ClientApiKey?> FindClientKeyAsync(string keyHash, CancellationToken cancellationToken) =>
        db.ClientApiKeys.AsNoTracking().SingleOrDefaultAsync(x => x.KeyHash == keyHash, cancellationToken);

    public async Task<IReadOnlyList<ProviderRoute>> FindRoutesAsync(string model, CancellationToken cancellationToken) =>
        await (
            from rule in db.RoutingRules
            join key in db.ProviderKeys on rule.Provider equals key.Provider
            where rule.Model == model && rule.IsEnabled && key.IsEnabled
            orderby rule.Priority, key.CreatedAt, key.Id
            select new ProviderRoute(
                key.Id, key.Name, key.Provider, key.EncryptedApiKey, key.BaseUrl, rule.UpstreamModel ?? rule.Model,
                rule.Priority, key.Weight))
            .ToListAsync(cancellationToken);

    public Task<bool> IsModelConfiguredAsync(string model, CancellationToken cancellationToken) =>
        db.RoutingRules.AnyAsync(x => x.Model == model && x.IsEnabled, cancellationToken);

    public async Task<IReadOnlyList<AvailableModel>> ListModelsAsync(CancellationToken cancellationToken) =>
        await db.RoutingRules
            .Where(rule => rule.IsEnabled && db.ProviderKeys.Any(key => key.IsEnabled && key.Provider == rule.Provider))
            .GroupBy(rule => rule.Model)
            .OrderBy(group => group.Key)
            .Select(group => new AvailableModel(group.Key, group.Min(rule => rule.CreatedAt)))
            .ToListAsync(cancellationToken);
}
