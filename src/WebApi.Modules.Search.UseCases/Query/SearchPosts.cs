using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>Full-text search of the tenant's published posts.</summary>
public sealed record SearchPostsQuery(string? Text, string? Culture = null, string? Kind = null, string? CategoryId = null,
    int Page = 1, int PageSize = 20) : IQuery<Result<SearchPage>>;

public sealed partial class SearchPostsHandler(ISearchIndex index, TenantIndex tenant, IOptions<SearchOptions> options)
    : IQueryHandler<SearchPostsQuery, Result<SearchPage>>
{
    public const int MaxText = 200;

    /// <summary>OpenSearch's own limit on how deep a page may reach.</summary>
    public const int MaxDepth = 10_000;

    /// <summary>Fewer exact hits than this and the search runs again allowing typos.</summary>
    public const int FewHits = 3;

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

        var search = new TextSearch(text, culture, Clean(query.Kind), Clean(query.CategoryId), query.Page, query.PageSize);
        try
        {
            var alias = tenant.Alias;
            using var exact = await index.SearchAsync(alias, SearchQuery.Text(search, fuzzy: false), ct);
            if (exact is null) return new SearchPage(query.Page, query.PageSize, 0, []);
            var found = Hits.Total(exact);
            if (found >= FewHits) return new SearchPage(query.Page, query.PageSize, found, Hits.Read(exact));
            using var fuzzy = await index.SearchAsync(alias, SearchQuery.Text(search, fuzzy: true), ct);
            // Typos are a second chance: never fewer hits than the exact words found.
            var best = fuzzy is not null && Hits.Total(fuzzy) > found ? fuzzy : exact;
            return new SearchPage(query.Page, query.PageSize, Hits.Total(best), Hits.Read(best));
        }
        catch (SearchUnavailableException)
        {
            return Result<SearchPage>.Unavailable("Search is not available right now. Try again shortly.");
        }
    }

    private static Result<SearchPage> Invalid(string field, string message) =>
        Result<SearchPage>.Invalid(new ValidationError(field, message));

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-z0-9]{2,8}){0,2}$")]
    private static partial Regex Language();
}
