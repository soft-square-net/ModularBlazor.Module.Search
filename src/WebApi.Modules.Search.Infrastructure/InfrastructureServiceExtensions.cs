using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using soft.square.net.Search.Indexing;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Data;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Infrastructure;

public static class InfrastructureServiceExtensions
{
    /// <summary>
    /// The module's infrastructure, in the module's own container (it unloads with the module): the tenant DbContext with
    /// the integration inbox, Content's published side, and the content OpenSearch cluster.
    /// </summary>
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        services.AddTenantDbContext<SearchDbContext>();
        services.AddIntegrationEvents<SearchDbContext>(o => o.Source = "search");

        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ModuleHttp>();
        services.AddSingleton<ISearchIndex>(sp => new OpenSearchClient(sp.GetRequiredService<ModuleHttp>().Client,
            new Uri(sp.GetRequiredService<IOptions<SearchOptions>>().Value.OpenSearchUrl)));
        services.AddScoped<IPublishedContent>(sp => new ContentHttp(sp.GetRequiredService<ModuleHttp>().Client,
            sp.GetRequiredService<ITenantContext>(), sp.GetRequiredService<IOptions<SearchOptions>>()));
        return services;
    }
}
