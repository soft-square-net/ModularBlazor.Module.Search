using System.Text.Json.Serialization;

namespace soft.square.net.Search.Indexing;

/// <summary>What the index keeps of one post in one language: text to match and fields to filter and rank.</summary>
public sealed record SearchDocument
{
    public const string Published = "published";

    /// <summary><see cref="DocType"/> of a passage: a piece of a post's text, kept to ground a writer's draft. Posts carry no type.</summary>
    public const string Passage = "passage";

    [JsonPropertyName("publicId")] public required string PublicId { get; init; }
    [JsonPropertyName("postId")] public required int PostId { get; init; }
    /// <summary>The language of this document's text, lower case (<c>ar</c>, <c>en</c>, <c>en-gb</c>).</summary>
    [JsonPropertyName("culture")] public required string Culture { get; init; }
    [JsonPropertyName("docId")] public string DocId => Ordinal is { } n ? PassageIdOf(PublicId, Culture, n) : IdOf(PublicId, Culture);
    [JsonPropertyName("kind")] public string Kind { get; init; } = "";
    [JsonPropertyName("status")] public string Status { get; init; } = Published;
    [JsonPropertyName("categoryId")] public string? CategoryId { get; init; }
    /// <summary>The Keywords concepts the post names, for related posts.</summary>
    [JsonPropertyName("conceptIds")] public IReadOnlyList<string> ConceptIds { get; init; } = [];
    [JsonPropertyName("permalink")] public string? Permalink { get; init; }
    [JsonPropertyName("publishedAt")] public DateTimeOffset PublishedAt { get; init; }
    [JsonPropertyName("indexedAt")] public DateTimeOffset IndexedAt { get; init; }
    [JsonPropertyName("title")] public required string Title { get; init; }
    [JsonPropertyName("summary")] public string? Summary { get; init; }
    [JsonPropertyName("keywords")] public IReadOnlyList<string> Keywords { get; init; } = [];
    [JsonPropertyName("body")] public string Body { get; init; } = "";
    /// <summary>Who the post credits (author and the like): matched like the text, never part of a snippet.</summary>
    [JsonPropertyName("credits")] public string Credits { get; init; } = "";

    /// <summary>Null for a post's document; <see cref="Passage"/> for one of its passages (then <see cref="Body"/> is the passage).</summary>
    [JsonPropertyName("docType"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? DocType { get; init; }
    /// <summary>A passage's position in the post's text, from 0.</summary>
    [JsonPropertyName("ordinal"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public int? Ordinal { get; init; }
    /// <summary>The text's embedding, when the index holds vectors (<see cref="IndexState.Vectors"/>) and the embedder answered.</summary>
    [JsonPropertyName("embedding"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public float[]? Embedding { get; init; }
    /// <summary>The model that made <see cref="Embedding"/>: a query only compares vectors of its own model.</summary>
    [JsonPropertyName("embeddingModel"), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public string? EmbeddingModel { get; init; }

    public static string IdOf(string publicId, string culture) => $"{publicId}:{culture}";

    public static string PassageIdOf(string publicId, string culture, int ordinal) => $"{publicId}:{culture}:p{ordinal}";
}
