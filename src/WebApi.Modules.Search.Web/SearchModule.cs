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
    public ModuleManifest Manifest { get; } = new("search", "Search", "0.2.0", "search")
    {
        Description = "Full-text search of published posts, in Arabic and English, with related posts, and (with an embedding model) search by meaning.",
        DefaultSettings = new Dictionary<string, string?>
        {
            ["Search:OpenSearchUrl"] = "http://localhost:9200",
            ["Search:IndexPrefix"] = "mb",
            ["Search:ApiBaseUrl"] = "http://localhost:5080",
            ["Search:MaxPageSize"] = "50",
            ["Search:ReindexBatchSize"] = "50",
            ["Search:HybridDepth"] = "100",
            ["Search:VectorWeight"] = "1",
            ["Search:MinVectorScore"] = "0",
            // Meaning: an Ollama address turns it on (search and related posts become hybrid, similar-text finds passages).
            // Empty: BM25 only, as before. After changing the model, rebuild the index (Search page).
            ["Search:Tournaments:Enabled"] = "true",
            ["Search:Tournaments:PathPrefix"] = "tournaments",
            ["Search:Tournaments:IncludeTeams"] = "true",
            ["Search:Tournaments:MaxTeams"] = "200",
            ["Search:RealEstate:Enabled"] = "true",
            ["Search:RealEstate:PathPrefix"] = "properties",
            ["Search:Embeddings:Endpoint"] = "",
            ["Search:Embeddings:Model"] = "bge-m3",
            ["Search:Embeddings:QueryPrefix"] = "",
            ["Search:Embeddings:DocumentPrefix"] = "",
            ["Search:Embeddings:MaxInputChars"] = "1500",
            ["Search:Embeddings:PassageChars"] = "700",
            ["Search:Embeddings:MaxPassages"] = "24",
            ["Search:Embeddings:BatchSize"] = "8",
            ["Search:Embeddings:CallTimeoutSeconds"] = "30",
            ["Search:Embeddings:QueryTimeoutSeconds"] = "5",
            ["Search:Embeddings:BackgroundPauseMs"] = "250",
            ["Search:Embeddings:SlowCallMs"] = "2000",
            ["Search:Embeddings:MaxPauseMs"] = "30000",
            ["Search:Embeddings:YieldAfterQueryMs"] = "2000"
        },
        Permissions = SearchPermissions.All,
        // Integration event patterns this module handles: the host binds the module's queue to them at install.
        Subscriptions = SearchEvents.Subscriptions
    };

    public void ConfigureServices(IServiceCollection services, IConfiguration settings) => services.AddServiceConfigs(settings);
}
