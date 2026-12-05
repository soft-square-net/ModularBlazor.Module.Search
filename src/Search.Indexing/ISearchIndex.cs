using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.Search.Indexing;

/// <summary>The cluster did not answer, or refused: try again later.</summary>
public sealed class SearchUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>The index calls the module makes. Every call names one alias: a tenant's (<see cref="IndexNames"/>).</summary>
public interface ISearchIndex
{
    /// <summary>Creates the alias's index with <see cref="IndexDefinition"/>, or brings an existing one's fields up to date.</summary>
    Task EnsureAsync(string alias, CancellationToken ct);

    /// <summary>
    /// Writes a post's documents and removes those of every other language, visible to searches when it returns.
    /// No documents: the post is removed.
    /// </summary>
    Task ReplacePostAsync(string alias, string publicId, IReadOnlyList<SearchDocument> documents, CancellationToken ct);

    /// <summary>A search's answer; null when the tenant has no index yet.</summary>
    Task<JsonDocument?> SearchAsync(string alias, JsonObject body, CancellationToken ct);

    /// <summary>One post's documents, one per language; empty when it is not indexed.</summary>
    Task<IReadOnlyList<SearchDocument>> FindPostAsync(string alias, string? publicId, int? postId, CancellationToken ct);

    /// <summary>Public ids of posts with a document written before <paramref name="before"/>.</summary>
    Task<IReadOnlyList<string>> StalePostsAsync(string alias, DateTimeOffset before, int take, CancellationToken ct);
}
