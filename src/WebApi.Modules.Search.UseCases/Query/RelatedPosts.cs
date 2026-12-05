namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>Published posts like this one, in one of its languages (the one asked for, else its first).</summary>
public sealed record RelatedPostsQuery(string? PublicId = null, int? PostId = null, string? Culture = null, int Take = 5)
    : IQuery<Result<IReadOnlyList<SearchHit>>>;

public sealed class RelatedPostsHandler(ISearchIndex index, TenantIndex tenant)
    : IQueryHandler<RelatedPostsQuery, Result<IReadOnlyList<SearchHit>>>
{
    public const int MaxTake = 20;

    public async ValueTask<Result<IReadOnlyList<SearchHit>>> Handle(RelatedPostsQuery query, CancellationToken ct)
    {
        var publicId = string.IsNullOrWhiteSpace(query.PublicId) ? null : query.PublicId.Trim();
        if (publicId is null && query.PostId is not > 0)
            return Result<IReadOnlyList<SearchHit>>.Invalid(new ValidationError(nameof(query.PostId), "Name the post by postId or publicId."));
        if (query.Take is < 1 or > MaxTake)
            return Result<IReadOnlyList<SearchHit>>.Invalid(new ValidationError(nameof(query.Take), $"Take 1 to {MaxTake} posts."));
        try
        {
            var alias = tenant.Alias;
            var documents = await index.FindPostAsync(alias, publicId, query.PostId, ct);
            if (documents.Count == 0)
                return Result<IReadOnlyList<SearchHit>>.NotFound("The post is not in the search index (is it published?).");
            var culture = query.Culture?.Trim().ToLowerInvariant();
            var source = documents.FirstOrDefault(d => d.Culture == culture)
                ?? documents.OrderBy(d => d.Culture, StringComparer.Ordinal).First();
            using var answer = await index.SearchAsync(alias, SearchQuery.Related(source, query.Take), ct);
            return Result<IReadOnlyList<SearchHit>>.Success(answer is null ? [] : Hits.Read(answer));
        }
        catch (SearchUnavailableException)
        {
            return Result<IReadOnlyList<SearchHit>>.Unavailable("Search is not available right now. Try again shortly.");
        }
    }
}
