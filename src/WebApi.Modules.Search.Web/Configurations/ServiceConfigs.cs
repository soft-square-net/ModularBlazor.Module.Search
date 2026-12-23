using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Infrastructure;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Events;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Web.Configurations;

public static class ServiceConfigs
{
    /// <summary>
    /// Everything the module registers, in the module's own container (never the host's): settings, infrastructure, the
    /// indexer, the event handlers and the mediator with every handler.
    /// </summary>
    public static IServiceCollection AddServiceConfigs(this IServiceCollection services, IConfiguration settings)
    {
        services.Configure<SearchOptions>(settings.GetSection("Search"));
        services.AddInfrastructureServices();

        services.AddScoped<TenantIndex>();
        services.AddScoped<PostIndexer>();
        services.AddScoped<TournamentIndexer>();
        services.AddScoped<PropertyIndexer>();

        // Integration event handlers, by event type; the same types are the manifest's Subscriptions.
        foreach (var type in SearchEvents.PostEvents)
            services.AddIntegrationHandler<PublicationHandler>(type);
        foreach (var type in SearchEvents.TournamentEvents)
            services.AddIntegrationHandler<TournamentHandler>(type);

        services.AddIntegrationHandler<PropertyHandler>(SearchEvents.AnyListingEvent);

        services.AddMediatorSourceGen();
        return services;
    }
}
