using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Modules.Search.Web.Configurations;

namespace soft.square.net.WebApi.Modules.Search.Web;

/// <summary>
/// The module: its manifest (id, name, version, route prefix, default settings, permissions) and its services.
/// This is the composition root: the runtime creates it, reads the manifest and calls <see cref="ConfigureServices"/>
/// on the module's own container; the endpoints are in <see cref="SearchRoutes"/>, mapped under <c>/api/search</c>.
/// The index is in the content OpenSearch cluster, one per tenant; the tenant database holds only the event inbox
/// (schema "search").
/// </summary>
public sealed class SearchModule : IRuntimeModule
{
    public ModuleManifest Manifest { get; } = new("search", "Search", "0.1.0", "search")
    {
        Description = "Full-text search of published posts, in Arabic and English, with related posts.",
        DefaultSettings = new Dictionary<string, string?>
        {
            ["Search:OpenSearchUrl"] = "http://localhost:9200",
            ["Search:IndexPrefix"] = "mb",
            ["Search:ApiBaseUrl"] = "http://localhost:5080",
            ["Search:MaxPageSize"] = "50",
            ["Search:ReindexBatchSize"] = "50"
        },
        Permissions = SearchPermissions.All,
        // Integration event patterns this module handles: the host binds the module's queue to them at install.
        Subscriptions = SearchEvents.Subscriptions
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
