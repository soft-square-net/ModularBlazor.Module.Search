using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.Web.Endpoints;

/// <summary>GET /status: how the tenant's index and the embedder stand.</summary>
public sealed class Status : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapGet("/status", HandleAsync)
            .RequirePermission(SearchPermissions.Admin)
            .WithName("Search_Status")
            .WithSummary("The tenant's index (its generation, documents, vectors and model), the configured embedding model, and whether a rebuild is needed.");

    private static async Task<Results<Ok<SearchStatus>, ProblemHttpResult>> HandleAsync(ISender sender, CancellationToken ct) =>
        (await sender.Send(new SearchStatusQuery(), ct)).ToOkResult();
}
