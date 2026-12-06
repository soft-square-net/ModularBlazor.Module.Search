using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.Web.Endpoints;

/// <summary>The body of <see cref="Query"/>. Its name is the OpenAPI schema name: keep it stable.</summary>
public sealed record SearchBody(string? Text, string? Culture = null, string? Kind = null, string? CategoryId = null, int Page = 1,
    int PageSize = 20, string? Mode = null);

/// <summary>POST /query: published posts matching a text.</summary>
public sealed class Query : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapPost("/query", HandleAsync)
            .RequirePermission(SearchPermissions.Query)
            .WithName("Search_Query")
            .WithSummary("Published posts matching a text (BM25, fused with the nearest by meaning when the index has vectors; mode bm25 leaves them out), a page at a time; in one language, or all with one hit per post.");

    private static async Task<Results<Ok<SearchPage>, ProblemHttpResult>> HandleAsync(SearchBody body, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SearchPostsQuery(body.Text, body.Culture, body.Kind, body.CategoryId, body.Page, body.PageSize, body.Mode), ct))
            .ToOkResult();
}
