using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;

namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>
/// The only place a tenant becomes an index name: always from the tenant of the current scope, never from a request's
/// own values, so a caller can only reach their tenant's index.
/// </summary>
public sealed class TenantIndex(ITenantContext tenant, IOptions<SearchOptions> options)
{
    public string Alias => IndexNames.Alias(options.Value.IndexPrefix,
        tenant.TenantId ?? throw new InvalidOperationException("Search works inside a tenant only."));
}
