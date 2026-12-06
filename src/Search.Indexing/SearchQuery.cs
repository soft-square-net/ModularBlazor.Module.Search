using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.Search.Indexing;

/// <summary>A search, already checked.</summary>
/// <param name="Culture">The language to search (<c>ar</c>, <c>en</c>, ...); null: all languages, one hit per post.</param>
public sealed record TextSearch(string Text, string? Culture = null, string? Kind = null, string? CategoryId = null, int Page = 1,
    int PageSize = 20);

/// <summary>A piece of a title or snippet; <see cref="Match"/> when it matched the query.</summary>
public sealed record TextRun(string Text, bool Match);

/// <summary>
/// The OpenSearch queries, built here from checked values only (no caller ever sends query syntax). Ranking is BM25 over
/// the stemmed fields (title^3, keywords^2, summary^2, body), phrases in the folded fields boosted, newer posts a little
/// higher. When exact words find little, a second try allows typos (<c>fuzzy</c>).
/// </summary>
public static class SearchQuery
{
    // Private use characters: they cannot be mistaken for text, and nothing renders them as markup.
    private const string HitStart = "";
    private const string HitEnd = "";

    /// <summary>The stemmed sub-fields to match for a language; both for all languages, none for other languages.</summary>
    private static string[] Stems(string? culture) => culture?.Split('-')[0] switch
    {
        null => [".ar", ".en"],
        "ar" => [".ar"],
        "en" => [".en"],
        _ => [""]
    };

    public static JsonObject Text(TextSearch search, bool fuzzy)
    {
        var should = new JsonArray();
        foreach (var stem in Stems(search.Culture))
        {
            var match = new JsonObject
            {
                ["query"] = search.Text,
                ["fields"] = new JsonArray($"title{stem}^3", $"keywords{stem}^2", $"summary{stem}^2", $"body{stem}", $"credits{stem}"),
                ["type"] = fuzzy ? "best_fields" : "cross_fields",
                ["minimum_should_match"] = "3<75%"
            };
            if (fuzzy)
            {
                match["fuzziness"] = "AUTO:4,8";
                match["prefix_length"] = 1;
            }
            should.Add(new JsonObject { ["multi_match"] = match });
        }
        should.Add(new JsonObject
        {
            ["multi_match"] = new JsonObject
            {
                ["query"] = search.Text, ["type"] = "phrase", ["boost"] = 2,
                ["fields"] = new JsonArray("title^4", "keywords^2", "summary^2", "body", "credits")
            }
        });

        var filters = new JsonArray();
        if (search.Culture is { } culture) filters.Add(Term("culture", culture));
        if (search.Kind is { } kind) filters.Add(Term("kind", kind));
        if (search.CategoryId is { } category) filters.Add(Term("categoryId", category));

        var highlighted = new JsonObject
        {
            ["title"] = new JsonObject { ["number_of_fragments"] = 0 },
            ["body"] = new JsonObject { ["fragment_size"] = 160, ["number_of_fragments"] = 1 },
            ["summary"] = new JsonObject { ["fragment_size"] = 160, ["number_of_fragments"] = 1 }
        };
        foreach (var stem in Stems(search.Culture).Where(s => s.Length > 0))
        {
            highlighted[$"title{stem}"] = new JsonObject { ["number_of_fragments"] = 0 };
            highlighted[$"body{stem}"] = new JsonObject { ["fragment_size"] = 160, ["number_of_fragments"] = 1 };
            highlighted[$"summary{stem}"] = new JsonObject { ["fragment_size"] = 160, ["number_of_fragments"] = 1 };
        }

        var body = new JsonObject
        {
            ["from"] = (search.Page - 1) * search.PageSize,
            ["size"] = search.PageSize,
            ["query"] = Recent(new JsonObject
            {
                ["bool"] = new JsonObject { ["filter"] = filters, ["should"] = should, ["minimum_should_match"] = 1 }
            }),
            ["_source"] = Source(),
            ["highlight"] = new JsonObject
            {
                ["pre_tags"] = new JsonArray(HitStart), ["post_tags"] = new JsonArray(HitEnd),
                ["require_field_match"] = false, ["fields"] = highlighted
            }
        };
        if (search.Culture is null) OnePerPost(body);
        return body;
    }

    /// <summary>
    /// Posts like this one, in its language: its title and the start of its text (BM25, "more like this"), and each
    /// Keywords concept both name adds to the score.
    /// </summary>
    public static JsonObject Related(SearchDocument source, int take)
    {
        var stem = Stems(source.Culture)[0];
        var should = new JsonArray(new JsonObject
        {
            ["more_like_this"] = new JsonObject
            {
                ["fields"] = new JsonArray($"title{stem}", $"summary{stem}", $"body{stem}", $"keywords{stem}", $"credits{stem}"),
                ["like"] = new JsonArray(
                    $"{source.Title}\n{source.Summary}\n{string.Join(' ', source.Keywords)}\n{source.Credits}\n{Start(source.Body, 4000)}"),
                ["min_term_freq"] = 1,
                ["min_doc_freq"] = 1,
                ["max_query_terms"] = 40,
                ["minimum_should_match"] = "10%"
            }
        });
        foreach (var concept in source.ConceptIds.Take(30))
            should.Add(new JsonObject
            {
                ["constant_score"] = new JsonObject { ["filter"] = Term("conceptIds", concept), ["boost"] = 5 }
            });

        return new JsonObject
        {
            ["size"] = take,
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["filter"] = new JsonArray(Term("culture", source.Culture)),
                    ["must_not"] = new JsonArray(Term("publicId", source.PublicId)),
                    ["should"] = should,
                    ["minimum_should_match"] = 1
                }
            },
            ["_source"] = Source()
        };
    }

    /// <summary>The hit's highlighted title (else its title) and best snippet, as runs of text.</summary>
    public static (IReadOnlyList<TextRun> Title, IReadOnlyList<TextRun> Snippet) Highlights(JsonElement hit, string title, string? summary)
    {
        var marked = First(hit, "title", "title.ar", "title.en") ?? title;
        var snippet = First(hit, "body", "body.ar", "body.en", "summary", "summary.ar", "summary.en") ?? Start(summary ?? "", 160);
        return (Runs(marked), Runs(snippet));
    }

    private static string? First(JsonElement hit, params string[] fields)
    {
        if (!hit.TryGetProperty("highlight", out var highlight)) return null;
        foreach (var field in fields)
            if (highlight.TryGetProperty(field, out var values) && values.GetArrayLength() > 0) return values[0].GetString();
        return null;
    }

    private static IReadOnlyList<TextRun> Runs(string marked)
    {
        var runs = new List<TextRun>();
        var match = false;
        // The marks pair up, as OpenSearch writes them, so the parts alternate.
        foreach (var part in marked.Split([HitStart, HitEnd], StringSplitOptions.None))
        {
            if (part.Length > 0) runs.Add(new TextRun(part, match));
            match = !match;
        }
        return runs;
    }

    /// <summary>1 to 1.5 times the text score: newer posts win ties, old ones are not buried.</summary>
    private static JsonObject Recent(JsonObject query) => new()
    {
        ["function_score"] = new JsonObject
        {
            ["query"] = query,
            ["functions"] = new JsonArray(
                new JsonObject { ["weight"] = 1 },
                new JsonObject
                {
                    ["gauss"] = new JsonObject
                    {
                        ["publishedAt"] = new JsonObject { ["origin"] = "now", ["offset"] = "7d", ["scale"] = "180d", ["decay"] = 0.5 }
                    },
                    ["weight"] = 0.5
                }),
            ["score_mode"] = "sum",
            ["boost_mode"] = "multiply"
        }
    };

    private static void OnePerPost(JsonObject body)
    {
        body["collapse"] = new JsonObject { ["field"] = "publicId" };
        // hits.total counts documents (one per language); this counts posts.
        body["aggs"] = new JsonObject { ["posts"] = new JsonObject { ["cardinality"] = new JsonObject { ["field"] = "publicId" } } };
    }

    private static JsonArray Source() =>
        new("publicId", "postId", "culture", "kind", "categoryId", "title", "summary", "permalink", "publishedAt");

    private static string Start(string text, int max) => text.Length <= max ? text : text[..max];

    private static JsonObject Term(string field, string value) => new() { ["term"] = new JsonObject { [field] = value } };
}
