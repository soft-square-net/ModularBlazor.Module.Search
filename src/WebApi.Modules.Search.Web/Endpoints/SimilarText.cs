using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.Web.Endpoints;

/// <summary>The body of <see cref="SimilarText"/>. Its name is the OpenAPI schema name: keep it stable (Module.Ai codes against it).</summary>
public sealed record SimilarTextBody(string? Text, string? Culture = null, int MaxPassages = 5, int MaxPosts = 5, int MaxPassageChars = 600,
    int MaxTotalChars = 4000, string? ExcludePublicId = null, string? Mode = null);

/// <summary>POST /similar-text: published passages and posts close to a text.</summary>
public sealed class SimilarText : IEndpoint
{
    public static RouteHandlerBuilder Map(IEndpointRouteBuilder app) =>
        app.MapPost("/similar-text", HandleAsync)
            .RequirePermission(SearchPermissions.Query)
            .WithName("Search_SimilarText")
            .WithSummary("Published passages and posts close to a text (a draft): capped in number and length, for grounding a writer's draft. The text is never stored or logged.");

    private static async Task<Results<Ok<SimilarTextResult>, ProblemHttpResult>> HandleAsync(SimilarTextBody body, ISender sender, CancellationToken ct) =>
        (await sender.Send(new SimilarTextQuery(body.Text, body.Culture, body.MaxPassages, body.MaxPosts, body.MaxPassageChars,
            body.MaxTotalChars, body.ExcludePublicId, body.Mode), ct)).ToOkResult();
}
