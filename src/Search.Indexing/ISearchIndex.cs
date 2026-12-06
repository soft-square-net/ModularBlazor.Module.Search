using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.Search.Indexing;

/// <summary>The cluster did not answer, or refused: try again later.</summary>
public sealed class SearchUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// The index calls the module makes. Every call names one alias: a tenant's (<see cref="IndexNames"/>). A tenant's alias
/// names one physical index; while the index is rebuilt (a new mapping, a new embedding model) a second one is filled behind
/// <see cref="IndexNames.Next"/> and the alias moves to it in one step, so searches never stop.
/// </summary>
public interface ISearchIndex
{
    /// <summary>
    /// Creates the alias's index with <see cref="IndexDefinition"/> (holding vectors when <paramref name="vectors"/> is
    /// given), or brings an existing one's text fields up to date. An existing index keeps the vectors it was made with.
    /// </summary>
    Task<IndexState> EnsureAsync(string alias, EmbeddingSpec? vectors, CancellationToken ct);

    /// <summary>The index behind an alias (the live one, or <see cref="IndexNames.Next"/>); null when there is none.</summary>
    Task<IndexState?> StateAsync(string alias, CancellationToken ct);

    /// <summary>The vector models of the indices a write to <paramref name="target"/> reaches: nothing when none holds vectors.</summary>
    Task<IReadOnlyList<EmbeddingSpec>> VectorModelsAsync(string alias, WriteTarget target, CancellationToken ct);

    /// <summary>
    /// Writes a post's documents (and passages) and removes every other document of the post, visible to searches when it
    /// returns. A target that holds no vectors, or other vectors than a document has, gets the document without them. No
    /// documents: the post is removed.
    /// </summary>
    Task ReplacePostAsync(string alias, string publicId, IReadOnlyList<SearchDocument> documents, WriteTarget target, CancellationToken ct);

    /// <summary>A search's answer; null when the tenant has no index yet.</summary>
    Task<JsonDocument?> SearchAsync(string alias, JsonObject body, CancellationToken ct);

    /// <summary>One post's documents, one per language; empty when it is not indexed. Vectors only when asked for.</summary>
    Task<IReadOnlyList<SearchDocument>> FindPostAsync(string alias, string? publicId, int? postId, bool withVectors, CancellationToken ct);

    /// <summary>The number of documents matching a query body (<c>{ "query": ... }</c>); 0 when there is no index.</summary>
    Task<long> CountAsync(string alias, JsonObject query, CancellationToken ct);

    /// <summary>
    /// Starts a rebuild: a new index of the next generation behind <see cref="IndexNames.Next"/> (one left by an abandoned
    /// rebuild is dropped first).
    /// </summary>
    Task<IndexState> BeginRebuildAsync(string alias, EmbeddingSpec? vectors, CancellationToken ct);

    /// <summary>
    /// Ends a rebuild: the alias moves to the new index in one atomic step, and generations older than the one just
    /// replaced (kept to roll back) are deleted. Fails when no rebuild is running.
    /// </summary>
    Task<IndexState> FinishRebuildAsync(string alias, CancellationToken ct);
}
