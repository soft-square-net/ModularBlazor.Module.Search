using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// The words of a published post document (<c>{ schemaId, content, style, children }</c>): the title, the summary and
/// the rest of the text, whatever the post kind's fields are. The people it credits are kept apart: they are searched,
/// but a snippet of the text must not open with a name. Only text is kept: ids, addresses, numbers and dates are
/// left out, markup is removed. Styles are not content and are never read.
/// </summary>
public static partial class PostText
{
    /// <summary>Text kept per post; the rest of a very long one adds little to ranking.</summary>
    public const int MaxBody = 30_000;

    private const int MaxDepth = 24;
    private static readonly string[] TitleKeys = ["headline", "title", "name"];
    private static readonly string[] SummaryKeys = ["description", "summary", "standfirst", "excerpt"];

    /// <summary>Fields of the post that name who made it.</summary>
    private static readonly string[] CreditKeys =
        ["author", "byline", "editor", "creator", "contributor", "publisher", "credit", "creditText"];

    /// <summary>Values that name things rather than say them.</summary>
    private static readonly HashSet<string> Skipped = new(StringComparer.OrdinalIgnoreCase)
    {
        "anchor", "url", "href", "src", "slug", "id", "itemId", "mediaId", "fileId", "language", "format", "layout", "variant"
    };

    public sealed record Words(string Title, string? Summary, string Body, string Credits);

    public static Words Read(PublishedPost post)
    {
        var document = post.Document;
        string? title = null, summary = null;
        var used = new HashSet<string>(StringComparer.Ordinal);
        var credits = new StringBuilder();
        if (document.ValueKind == JsonValueKind.Object && document.TryGetProperty("content", out var root)
            && root.ValueKind == JsonValueKind.Object)
        {
            if (Pick(root, TitleKeys) is { } headline)
            {
                title = headline.Text;
                used.Add(headline.Key);
            }
            if (Pick(root, SummaryKeys) is { } description)
            {
                summary = description.Text;
                used.Add(description.Key);
            }
            foreach (var key in CreditKeys)
                if (root.TryGetProperty(key, out var credited))
                {
                    Value(credited, credits, 0);
                    used.Add(key);
                }
        }

        var body = new StringBuilder();
        Node(document, used, body, 0);
        if (body.Length == 0 && !string.IsNullOrWhiteSpace(post.Body)) Add(body, post.Body);
        return new Words(title ?? post.Title, summary, Cut(body.ToString()), Cut(credits.ToString()));
    }

    private static (string Key, string Text)? Pick(JsonElement content, string[] keys)
    {
        foreach (var key in keys)
            if (content.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String
                && Plain(value.GetString()) is { Length: > 0 } text)
                return (key, text);
        return null;
    }

    private static void Node(JsonElement node, HashSet<string>? used, StringBuilder body, int depth)
    {
        if (node.ValueKind != JsonValueKind.Object || depth > MaxDepth || body.Length > MaxBody) return;
        if (node.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Object)
            foreach (var property in content.EnumerateObject())
                if (!Skipped.Contains(property.Name) && used?.Contains(property.Name) != true)
                    Value(property.Value, body, depth);
        if (node.TryGetProperty("children", out var children) && children.ValueKind == JsonValueKind.Array)
            foreach (var child in children.EnumerateArray()) Node(child, null, body, depth + 1);
    }

    private static void Value(JsonElement value, StringBuilder body, int depth)
    {
        if (depth > MaxDepth || body.Length > MaxBody) return;
        switch (value.ValueKind)
        {
            case JsonValueKind.String:
                Add(body, value.GetString());
                break;
            case JsonValueKind.Array:
                foreach (var item in value.EnumerateArray()) Value(item, body, depth + 1);
                break;
            case JsonValueKind.Object:
                foreach (var property in value.EnumerateObject())
                    if (!Skipped.Contains(property.Name)) Value(property.Value, body, depth + 1);
                break;
        }
    }

    private static void Add(StringBuilder body, string? value)
    {
        var text = Plain(value);
        // Ids, addresses, dates, numbers and colours are not words.
        if (text.Length == 0 || !text.Any(char.IsLetter) || Guid.TryParse(text, out _) || NotWords().IsMatch(text)) return;
        if (body.Length > 0) body.Append('\n');
        body.Append(text);
    }

    /// <summary>No markup, scripts or styles; entities decoded; spaces collapsed.</summary>
    public static string Plain(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        if (text.Contains('<'))
        {
            text = Dropped().Replace(text, " ");
            text = Tag().Replace(text, " ");
        }
        return Space().Replace(WebUtility.HtmlDecode(text), " ").Trim();
    }

    private static string Cut(string text)
    {
        if (text.Length <= MaxBody) return text;
        var cut = text.LastIndexOf(' ', MaxBody);
        return text[..(cut > MaxBody / 2 ? cut : MaxBody)];
    }

    [GeneratedRegex(@"<(script|style|template|noscript|svg|math)\b[^>]*>.*?</\1\s*>", RegexOptions.IgnoreCase | RegexOptions.Singleline, 1000)]
    private static partial Regex Dropped();

    [GeneratedRegex("</?[a-zA-Z!][^>]*>", RegexOptions.None, 1000)]
    private static partial Regex Tag();

    [GeneratedRegex(@"\s+", RegexOptions.None, 1000)]
    private static partial Regex Space();

    [GeneratedRegex(@"^(https?://\S+|mailto:\S+|/\S+|#[0-9a-fA-F]{3,8}|\d{4}-\d{2}-\d{2}T\S+)$", RegexOptions.None, 1000)]
    private static partial Regex NotWords();
}
