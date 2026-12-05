using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts;
using soft.square.net.WebApi.Modules.Search.Web.Configurations;

namespace soft.square.net.WebApi.Modules.Search.Web;

/// <summary>
/// The module: its manifest (id, name, version, route prefix, default settings, permissions) and its services.
/// This is the composition root (the Ardalis template's Program.cs): the runtime creates it, reads the manifest and
/// calls <see cref="ConfigureServices"/> on the module's own container; the endpoints are in
/// <see cref="SearchRoutes"/>, mapped under <c>/api/search</c>. Tenant data, schema "search".
/// </summary>
public sealed class SearchModule : IRuntimeModule
{
    public ModuleManifest Manifest { get; } = new("search", "Search", "0.1.0", "search")
    {
        Description = "Search: notes per tenant (the template's example; replace with the module's own features).",
        DefaultSettings = new Dictionary<string, string?> { ["Search:MaxPageSize"] = "100" },
        Permissions = SearchPermissions.All,
        // Integration event patterns this module handles: the host binds the module's queue to them at install.
        Subscriptions = SearchEvents.Subscriptions,
        // Live topic kinds (search:note:{id}) and the permission a browser needs to subscribe to one.
        LiveTopics = SearchEvents.LiveTopicKinds
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
