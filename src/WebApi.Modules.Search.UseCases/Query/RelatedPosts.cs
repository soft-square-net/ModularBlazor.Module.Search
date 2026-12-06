using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>
/// Published posts like this one, in one of its languages (the one asked for, else its first): words in common and shared
/// Keywords concepts (BM25), fused with the nearest posts by meaning when the post has a vector.
/// </summary>
/// <param name="Mode"><see cref="SearchModes.Bm25"/> to leave out the vectors (to compare); anything else: hybrid when possible.</param>
public sealed record RelatedPostsQuery(string? PublicId = null, int? PostId = null, string? Culture = null, int Take = 5, string? Mode = null)
    : IQuery<Result<IReadOnlyList<SearchHit>>>;

public sealed class RelatedPostsHandler(ISearchIndex index, TenantIndex tenant, IOptions<SearchOptions> options, ILoggerFactory loggers)
    : IQueryHandler<RelatedPostsQuery, Result<IReadOnlyList<SearchHit>>>
{
    public const int MaxTake = 20;

    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Search.UseCases.Query");

    public async ValueTask<Result<IReadOnlyList<SearchHit>>> Handle(RelatedPostsQuery query, CancellationToken ct)
    {
        var publicId = string.IsNullOrWhiteSpace(query.PublicId) ? null : query.PublicId.Trim();
        if (publicId is null && query.PostId is not > 0)
            return Result<IReadOnlyList<SearchHit>>.Invalid(new ValidationError(nameof(query.PostId), "Name the post by postId or publicId."));
        if (query.Take is < 1 or > MaxTake)
            return Result<IReadOnlyList<SearchHit>>.Invalid(new ValidationError(nameof(query.Take), $"Take 1 to {MaxTake} posts."));
        var mode = string.IsNullOrWhiteSpace(query.Mode) ? null : query.Mode.Trim().ToLowerInvariant();
        if (mode is not (null or SearchModes.Bm25 or SearchModes.Hybrid))
            return Result<IReadOnlyList<SearchHit>>.Invalid(new ValidationError(nameof(query.Mode), "The mode is hybrid or bm25."));
        try
        {
            var alias = tenant.Alias;
            var documents = await index.FindPostAsync(alias, publicId, query.PostId, withVectors: mode != SearchModes.Bm25, ct);
            if (documents.Count == 0)
                return Result<IReadOnlyList<SearchHit>>.NotFound("The post is not in the search index (is it published?).");
            var culture = query.Culture?.Trim().ToLowerInvariant();
            var source = documents.FirstOrDefault(d => d.Culture == culture)
                ?? documents.OrderBy(d => d.Culture, StringComparer.Ordinal).First();

            var hybrid = mode != SearchModes.Bm25 && source.Embedding is not null && source.EmbeddingModel is not null;
            var depth = hybrid ? Math.Max(query.Take, options.Value.HybridDepth) : query.Take;
            using var answer = await index.SearchAsync(alias, SearchQuery.Related(source, depth), ct);
            var texts = answer is null ? [] : Hits.Read(answer);
            if (!hybrid) return Result<IReadOnlyList<SearchHit>>.Success(texts);

            IReadOnlyList<SearchHit> neighbours = [];
            try
            {
                using var near = await index.SearchAsync(alias,
                    SearchQuery.Nearest(source.Embedding!, source.EmbeddingModel!, depth, source.Culture, exclude: source.PublicId, minScore: options.Value.MinVectorScore), ct);
                neighbours = near is null ? [] : Hits.Read(near);
            }
            catch (SearchUnavailableException e) when (e.Message.Contains("400", StringComparison.Ordinal))
            {
                _log.LogWarning("The vector search was refused ({Error}); related posts by text only", e.Message[..Math.Min(200, e.Message.Length)]);
            }
            return Result<IReadOnlyList<SearchHit>>.Success([.. Hits.Fuse(texts, neighbours, options.Value.VectorWeight).Take(query.Take)]);
        }
        catch (SearchUnavailableException)
        {
            return Result<IReadOnlyList<SearchHit>>.Unavailable("Search is not available right now. Try again shortly.");
        }
    }
}
