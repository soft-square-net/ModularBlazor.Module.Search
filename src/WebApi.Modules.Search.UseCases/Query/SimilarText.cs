using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>
/// What the tenant has published that is close to a text (a draft, a paragraph being written): capped passages to quote or
/// ground a writer's draft with, and the posts they come from. Only published posts, only in one language, never more than
/// the caps ask for, so a caller (Module.Ai's compose) can size its context before it asks.
/// </summary>
/// <param name="Text">The text, 20 to <see cref="SimilarTextHandler.MaxText"/> characters. It is only embedded and matched: never stored or logged.</param>
/// <param name="Culture">The language to search in; null: the text's own (Arabic or English, from its letters).</param>
/// <param name="MaxPassages">1 to 10.</param>
/// <param name="MaxPosts">1 to 10.</param>
/// <param name="MaxPassageChars">100 to 1000: a passage is cut at a word to fit.</param>
/// <param name="MaxTotalChars">200 to 8000: all passages together.</param>
/// <param name="ExcludePublicId">A post left out (the published version of the post being written).</param>
/// <param name="Mode"><see cref="SearchModes.Bm25"/> to leave out the vectors; anything else: hybrid when possible.</param>
public sealed record SimilarTextQuery(string? Text, string? Culture = null, int MaxPassages = 5, int MaxPosts = 5, int MaxPassageChars = 600,
    int MaxTotalChars = 4000, string? ExcludePublicId = null, string? Mode = null) : IQuery<Result<SimilarTextResult>>;

/// <param name="Mode"><c>hybrid</c> or <c>bm25</c>: how the answer was found.</param>
/// <param name="Culture">The language searched.</param>
public sealed record SimilarTextResult(string Mode, string Culture, IReadOnlyList<SimilarPassage> Passages, IReadOnlyList<SimilarPost> Posts);

/// <summary>A piece of a published post's text. Best first; the order is the ranking, the score only for comparing within one answer.</summary>
/// <param name="Ordinal">Its place in the post's text; null when it is the best fragment found by words (no vectors).</param>
public sealed record SimilarPassage(string PublicId, int PostId, string Culture, string Title, string? Permalink, int? Ordinal, string Text,
    double Score);

public sealed record SimilarPost(string PublicId, int PostId, string Culture, string Kind, string Title, string? Permalink,
    DateTimeOffset PublishedAt, double Score);

public sealed partial class SimilarTextHandler(ISearchIndex index, TenantIndex tenant, IEmbedder embedder, VectorSupport support,
    IOptions<SearchOptions> options, ILoggerFactory loggers) : IQueryHandler<SimilarTextQuery, Result<SimilarTextResult>>
{
    public const int MinText = 20;
    public const int MaxText = 4000;

    /// <summary>At most this many passages of one post: grounding from several posts says more than one post's whole text.</summary>
    public const int PerPost = 2;

    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Search.UseCases.Query");

    public async ValueTask<Result<SimilarTextResult>> Handle(SimilarTextQuery query, CancellationToken ct)
    {
        var text = (query.Text ?? "").Trim();
        if (text.Length < MinText || text.Length > MaxText) return Invalid(nameof(query.Text), $"Send {MinText} to {MaxText} characters.");
        if (query.MaxPassages is < 1 or > 10) return Invalid(nameof(query.MaxPassages), "Ask for 1 to 10 passages.");
        if (query.MaxPosts is < 1 or > 10) return Invalid(nameof(query.MaxPosts), "Ask for 1 to 10 posts.");
        if (query.MaxPassageChars is < 100 or > 1000) return Invalid(nameof(query.MaxPassageChars), "A passage is 100 to 1000 characters.");
        if (query.MaxTotalChars is < 200 or > 8000) return Invalid(nameof(query.MaxTotalChars), "The passages together are 200 to 8000 characters.");
        var culture = string.IsNullOrWhiteSpace(query.Culture) ? LanguageGuess.Of(text) : query.Culture.Trim().ToLowerInvariant();
        if (!Language().IsMatch(culture)) return Invalid(nameof(query.Culture), "The language is a tag such as ar or en-gb.");
        var mode = string.IsNullOrWhiteSpace(query.Mode) ? null : query.Mode.Trim().ToLowerInvariant();
        if (mode is not (null or SearchModes.Bm25 or SearchModes.Hybrid)) return Invalid(nameof(query.Mode), "The mode is hybrid or bm25.");
        var exclude = string.IsNullOrWhiteSpace(query.ExcludePublicId) ? null : query.ExcludePublicId.Trim();

        try
        {
            var alias = tenant.Alias;
            var depth = Math.Max(options.Value.HybridDepth, 10);
            var vectors = mode == SearchModes.Bm25 || !embedder.Enabled ? null : await support.OfAsync(alias, ct);
            var vector = vectors is not null && vectors.Model == embedder.Model ? await embedder.EmbedQueryAsync(text, ct) : null;

            // Posts by their words, with each one's best fragment: the passages when there are no vectors to find passages with.
            using var byWords = await index.SearchAsync(alias, SearchQuery.SimilarPosts(text, culture, depth, query.MaxPassageChars, exclude), ct);
            var wordHits = byWords is null ? [] : Hits.Read(byWords);
            var fragments = byWords is null ? new Dictionary<string, string>() : Fragments(byWords);

            IReadOnlyList<SearchHit> posts = wordHits;
            List<SimilarPassage>? passages = null;
            if (vector is not null)
            {
                using var near = await TryAsync(SearchQuery.Nearest(vector, vectors!.Model, depth, culture, exclude: exclude, minScore: options.Value.MinVectorScore), alias, ct);
                using var passagesNear = await TryAsync(SearchQuery.NearestPassages(vector, vectors.Model, depth, culture, exclude, options.Value.MinVectorScore), alias, ct);
                if (near is not null && passagesNear is not null)
                {
                    posts = Hits.Fuse(wordHits, Hits.Read(near), options.Value.VectorWeight);
                    using var passagesByWords = await index.SearchAsync(alias, SearchQuery.SimilarPassages(text, culture, depth, exclude), ct);
                    passages = FusePassages(passagesByWords is null ? [] : ReadPassages(passagesByWords), ReadPassages(passagesNear),
                        options.Value.VectorWeight);
                }
            }

            var hybrid = passages is not null;
            passages ??= FromFragments(posts, fragments);
            return new SimilarTextResult(hybrid ? SearchModes.Hybrid : SearchModes.Bm25, culture, Cap(passages, query),
                [.. posts.Take(query.MaxPosts).Select(p => new SimilarPost(p.PublicId, p.PostId, p.Culture, p.Kind,
                    string.Concat(p.Title.Select(r => r.Text)), p.Permalink, p.PublishedAt, p.Score))]);
        }
        catch (SearchUnavailableException)
        {
            return Result<SimilarTextResult>.Unavailable("Search is not available right now. Try again shortly.");
        }
    }

    /// <summary>A vector search; null when there is no index, or the index refused the vector (it is of another size than the index's).</summary>
    private async Task<JsonDocument?> TryAsync(JsonObject body, string alias, CancellationToken ct)
    {
        try
        {
            return await index.SearchAsync(alias, body, ct);
        }
        catch (SearchUnavailableException e) when (e.Message.Contains("400", StringComparison.Ordinal))
        {
            _log.LogWarning("The vector search was refused ({Error}); answering by words only", e.Message[..Math.Min(200, e.Message.Length)]);
            return null;
        }
    }

    private sealed record PassageSource(string PublicId, int PostId, string Culture, string? Title, string? Permalink, int? Ordinal, string? Body);

    private static List<SimilarPassage> ReadPassages(JsonDocument answer) =>
    [
        .. answer.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray().Select(hit =>
        {
            var source = hit.GetProperty("_source").Deserialize<PassageSource>(ModuleJson.Web)!;
            return new SimilarPassage(source.PublicId, source.PostId, source.Culture, source.Title ?? "", source.Permalink, source.Ordinal,
                source.Body ?? "", hit.TryGetProperty("_score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0);
        })
    ];

    /// <summary>Per post, the best highlighted fragment of its text.</summary>
    private static Dictionary<string, string> Fragments(JsonDocument answer)
    {
        var fragments = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var hit in answer.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray())
            if (SearchQuery.Fragment(hit) is { Length: > 0 } fragment)
                fragments.TryAdd(hit.GetProperty("_source").GetProperty("publicId").GetString()!, fragment);
        return fragments;
    }

    /// <summary>Without vectors a post's passage is its best fragment by words, or the start of its summary.</summary>
    private static List<SimilarPassage> FromFragments(IReadOnlyList<SearchHit> posts, Dictionary<string, string> fragments) =>
    [
        .. posts.Where(p => fragments.ContainsKey(p.PublicId)).Select(p => new SimilarPassage(p.PublicId, p.PostId, p.Culture,
            string.Concat(p.Title.Select(r => r.Text)), p.Permalink, null, fragments[p.PublicId], p.Score))
    ];

    private static List<SimilarPassage> FusePassages(IReadOnlyList<SimilarPassage> words, IReadOnlyList<SimilarPassage> vectors, double vectorWeight)
    {
        static string Key(SimilarPassage p) => $"{p.PublicId}:{p.Culture}:{p.Ordinal}";
        var byKey = new Dictionary<string, SimilarPassage>(StringComparer.Ordinal);
        foreach (var passage in words.Concat(vectors)) byKey.TryAdd(Key(passage), passage);
        return [.. RankFusion.Fuse([[.. words.Select(Key)], [.. vectors.Select(Key)]], [1, vectorWeight])
            .Select(f => byKey[f.Key] with { Score = f.Score })];
    }

    /// <summary>The caps: a few passages of a post, of a length that can be quoted, all together within the total.</summary>
    private static List<SimilarPassage> Cap(List<SimilarPassage> passages, SimilarTextQuery query)
    {
        var kept = new List<SimilarPassage>();
        var perPost = new Dictionary<string, int>(StringComparer.Ordinal);
        var total = 0;
        foreach (var passage in passages)
        {
            if (kept.Count >= query.MaxPassages) break;
            if (perPost.GetValueOrDefault(passage.PublicId) >= PerPost) continue;
            var text = CutAtWord(passage.Text, Math.Min(query.MaxPassageChars, query.MaxTotalChars - total));
            if (text.Length < 40) break; // no room left for anything worth quoting
            kept.Add(passage with { Text = text });
            perPost[passage.PublicId] = perPost.GetValueOrDefault(passage.PublicId) + 1;
            total += text.Length;
        }
        return kept;
    }

    private static string CutAtWord(string text, int max)
    {
        if (text.Length <= max) return text;
        var cut = text.LastIndexOf(' ', Math.Max(0, max - 1));
        return text[..(cut > max / 2 ? cut : Math.Max(0, max - 1))].TrimEnd() + "…";
    }

    private static Result<SimilarTextResult> Invalid(string field, string message) =>
        Result<SimilarTextResult>.Invalid(new ValidationError(field, message));

    [GeneratedRegex(@"^[a-z]{2,3}(-[a-z0-9]{2,8}){0,2}$")]
    private static partial Regex Language();
}
