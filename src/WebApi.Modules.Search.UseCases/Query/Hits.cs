using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>One post found, in the language that matched.</summary>
/// <param name="Title">The title as runs of text, the matched words marked.</param>
/// <param name="Snippet">A piece of the text around a match, or the start of the summary.</param>
public sealed record SearchHit(string PublicId, int PostId, string Culture, string Kind, string? CategoryId,
    IReadOnlyList<TextRun> Title, IReadOnlyList<TextRun> Snippet, string? Permalink, DateTimeOffset PublishedAt, double Score);

/// <param name="Mode"><c>hybrid</c>: the text ranking and the meaning ranking fused; <c>bm25</c>: text only (no embedder, an index without vectors for it, or it was asked for).</param>
public sealed record SearchPage(int Page, int PageSize, int Total, IReadOnlyList<SearchHit> Items, string Mode = SearchModes.Bm25);

public static class SearchModes
{
    public const string Bm25 = "bm25";
    public const string Hybrid = "hybrid";
}

internal static class Hits
{
    private sealed record Source(string PublicId, int PostId, string Culture, string? Kind, string? CategoryId, string? Title,
        string? Summary, string? Permalink, DateTimeOffset PublishedAt);

    public static IReadOnlyList<SearchHit> Read(JsonDocument answer) =>
    [
        .. answer.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray().Select(hit =>
        {
            var source = hit.GetProperty("_source").Deserialize<Source>(ModuleJson.Web)!;
            var (title, snippet) = SearchQuery.Highlights(hit, source.Title ?? "", source.Summary);
            var score = hit.TryGetProperty("_score", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetDouble() : 0;
            return new SearchHit(source.PublicId, source.PostId, source.Culture, source.Kind ?? "", source.CategoryId, title,
                snippet, source.Permalink, source.PublishedAt, score);
        })
    ];

    /// <summary>
    /// The text ranking and the vector ranking as one, a post once (its first language in either list). The text hit is kept
    /// when there is one: it has the highlights. Scores become the fusion's.
    /// </summary>
    public static IReadOnlyList<SearchHit> Fuse(IReadOnlyList<SearchHit> text, IReadOnlyList<SearchHit> vectors, double vectorWeight)
    {
        var byPost = new Dictionary<string, SearchHit>(StringComparer.Ordinal);
        foreach (var hit in text.Concat(vectors)) byPost.TryAdd(hit.PublicId, hit);
        var fused = RankFusion.Fuse([[.. text.Select(h => h.PublicId)], [.. vectors.Select(h => h.PublicId)]], [1, vectorWeight]);
        return [.. fused.Select(f => byPost[f.Key] with { Score = f.Score })];
    }

    /// <summary>Posts found: the count of posts when hits are one per post, else the hits' total.</summary>
    public static int Total(JsonDocument answer) =>
        answer.RootElement.TryGetProperty("aggregations", out var aggregations) && aggregations.TryGetProperty("posts", out var posts)
            ? posts.GetProperty("value").GetInt32()
            : answer.RootElement.GetProperty("hits").GetProperty("total").GetProperty("value").GetInt32();
}
