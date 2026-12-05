using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Web.Endpoints;

/// <summary>The body of <see cref="Reindex"/>: no cursor to start.</summary>
public sealed record ReindexBody(string? Cursor = null);

/// <summary>POST /reindex: one step of rebuilding the tenant's index.</summary>
public sealed class Reindex : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapPost("/reindex", HandleAsync)
            .RequirePermission(SearchPermissions.Admin)
            .WithName("Search_Reindex")
            .WithSummary("One step of rebuilding the tenant's index from Content; call again with the cursor until there is none.");

    private static async Task<Results<Ok<ReindexStep>, ProblemHttpResult>> HandleAsync(ReindexBody body, ISender sender, CancellationToken ct) =>
        (await sender.Send(new ReindexCommand(body.Cursor), ct)).ToOkResult();
}
