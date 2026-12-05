using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.Web.Endpoints;

/// <summary>The body of <see cref="Related"/>.</summary>
public sealed record RelatedBody(string? PublicId = null, int? PostId = null, string? Culture = null, int Take = 5);

/// <summary>POST /related: published posts like one post.</summary>
public sealed class Related : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapPost("/related", HandleAsync)
            .RequirePermission(SearchPermissions.Query)
            .WithName("Search_Related")
            .WithSummary("Published posts like one post: similar text, and Keywords concepts both name.");

    private static async Task<Results<Ok<IReadOnlyList<SearchHit>>, ProblemHttpResult>> HandleAsync(RelatedBody body, ISender sender,
        CancellationToken ct) =>
        (await sender.Send(new RelatedPostsQuery(body.PublicId, body.PostId, body.Culture, body.Take), ct)).ToOkResult();
}
