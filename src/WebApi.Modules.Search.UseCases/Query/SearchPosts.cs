using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>Full-text search of the tenant's published posts, fused with a search by meaning when the index has vectors.</summary>
/// <param name="Mode"><see cref="SearchModes.Bm25"/> to leave out the vectors (to compare); anything else: hybrid when possible.</param>
public sealed record SearchPostsQuery(string? Text, string? Culture = null, string? Kind = null, string? CategoryId = null,
    int Page = 1, int PageSize = 20, string? Mode = null) : IQuery<Result<SearchPage>>;

public sealed partial class SearchPostsHandler(ISearchIndex index, TenantIndex tenant, IEmbedder embedder, VectorSupport support,
    IOptions<SearchOptions> options, ILoggerFactory loggers) : IQueryHandler<SearchPostsQuery, Result<SearchPage>>
{
    public const int MaxText = 200;

    /// <summary>OpenSearch's own limit on how deep a page may reach.</summary>
    public const int MaxDepth = 10_000;

    /// <summary>Fewer exact hits than this and the search runs again allowing typos.</summary>
    public const int FewHits = 3;

    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Search.UseCases.Query");

    public async ValueTask<Result<SearchPage>> Handle(SearchPostsQuery query, CancellationToken ct)
    {
        var text = (query.Text ?? "").Trim();
        if (text.Length is < 2 or > MaxText) return Invalid(nameof(query.Text), $"Search for 2 to {MaxText} characters.");
        var max = Math.Clamp(options.Value.MaxPageSize, 1, 100);
        if (query.PageSize < 1 || query.PageSize > max) return Invalid(nameof(query.PageSize), $"A page has 1 to {max} posts.");
        if (query.Page < 1 || (long)query.Page * query.PageSize > MaxDepth)
            return Invalid(nameof(query.Page), $"Only the first {MaxDepth} results can be paged through; narrow the search.");
        var culture = Clean(query.Culture)?.ToLowerInvariant();
        if (culture is not null && !Language().IsMatch(culture))
            return Invalid(nameof(query.Culture), "The language is a tag such as ar or en-gb.");
        var mode = Clean(query.Mode)?.ToLowerInvariant();
        if (mode is not (null or SearchModes.Bm25 or SearchModes.Hybrid))
            return Invalid(nameof(query.Mode), "The mode is hybrid or bm25.");

        var kind = Clean(query.Kind);
        var category = Clean(query.CategoryId);
        try
        {
            var alias = tenant.Alias;
            var depth = Math.Max(query.PageSize, options.Value.HybridDepth);
            var vectors = mode == SearchModes.Bm25 || !embedder.Enabled || (long)query.Page * query.PageSize > depth
                ? null
                : await support.OfAsync(alias, ct);
            if (vectors is null || vectors.Model != embedder.Model)
                return await Bm25Async(alias, new TextSearch(text, culture, kind, category, query.Page, query.PageSize), ct);

            // The text ranking as deep as the fusion reaches.
            var window = new TextSearch(text, culture, kind, category, 1, depth);
            var texts = await TextHitsAsync(alias, window, ct);
            if (texts is null) return new SearchPage(query.Page, query.PageSize, 0, []);
            var vector = await embedder.EmbedQueryAsync(text, ct);
            IReadOnlyList<SearchHit>? neighbours = null;
            if (vector is not null)
                try
                {
                    using var answer = await index.SearchAsync(alias, SearchQuery.Nearest(vector, vectors.Model, depth, culture, kind, category, minScore: options.Value.MinVectorScore), ct);
                    neighbours = answer is null ? null : Hits.Read(answer);
                }
                catch (SearchUnavailableException e) when (e.Message.Contains("400", StringComparison.Ordinal))
                {
                    // The index took the vector for another size: the text ranking answers alone until it is rebuilt.
                    _log.LogWarning("The vector search was refused ({Error}); answering by text only", e.Message[..Math.Min(200, e.Message.Length)]);
                }

            if (neighbours is null)
                return new SearchPage(query.Page, query.PageSize, texts.Value.Total, Slice(texts.Value.Hits, query));
            var fused = Hits.Fuse(texts.Value.Hits, neighbours, options.Value.VectorWeight);
            return new SearchPage(query.Page, query.PageSize, fused.Count, Slice(fused, query), SearchModes.Hybrid);
        }
        catch (SearchUnavailableException)
        {
            return Result<SearchPage>.Unavailable("Search is not available right now. Try again shortly.");
        }
    }

    private static IReadOnlyList<SearchHit> Slice(IReadOnlyList<SearchHit> hits, SearchPostsQuery query) =>
        [.. hits.Skip((query.Page - 1) * query.PageSize).Take(query.PageSize)];

    private async Task<Result<SearchPage>> Bm25Async(string alias, TextSearch search, CancellationToken ct)
    {
        var found = await TextHitsAsync(alias, search, ct);
        return found is null
            ? new SearchPage(search.Page, search.PageSize, 0, [])
            : new SearchPage(search.Page, search.PageSize, found.Value.Total, found.Value.Hits);
    }

    /// <summary>The text search: exact words, then typos when few posts matched. Null when the tenant has no index.</summary>
    private async Task<(int Total, IReadOnlyList<SearchHit> Hits)?> TextHitsAsync(string alias, TextSearch search, CancellationToken ct)
    {
        using var exact = await index.SearchAsync(alias, SearchQuery.Text(search, fuzzy: false), ct);
        if (exact is null) return null;
        var found = Hits.Total(exact);
        if (found >= FewHits) return (found, Hits.Read(exact));
        using var fuzzy = await index.SearchAsync(alias, SearchQuery.Text(search, fuzzy: true), ct);
        // Typos are a second chance: never fewer hits than the exact words found.
        var best = fuzzy is not null && Hits.Total(fuzzy) > found ? fuzzy : exact;
        return (Hits.Total(best), Hits.Read(best));
    }

    private static Result<SearchPage> Invalid(string field, string message) =>
        Result<SearchPage>.Invalid(new ValidationError(field, message));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-z0-9]{2,8}){0,2}$")]
    private static partial Regex Language();
}
