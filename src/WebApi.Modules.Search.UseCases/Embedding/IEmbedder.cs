namespace soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

/// <summary>
/// The module's one source of embeddings. Two lanes share one model call at a time: <b>interactive</b> (the text of a search
/// or of a draft, someone is waiting) always goes first; <b>background</b> (indexing) waits its turn, pauses between calls
/// and slows down when calls get slow, so it never takes the GPU from the studio's models. Neither lane ever throws for the
/// model being down: a failure is an answer of null, and the caller does without vectors.
/// </summary>
public interface IEmbedder
{
    /// <summary>False when no embedding endpoint is configured: every call answers null and the module is BM25 only.</summary>
    bool Enabled { get; }

    /// <summary>The configured model, or null when not <see cref="Enabled"/>.</summary>
    string? Model { get; }

    /// <summary>The last failure, without any text of a post or draft; null after a call that worked.</summary>
    string? LastError { get; }

    /// <summary>The model and the size of its vectors (found by embedding a probe); null when the model does not answer.</summary>
    /// <param name="fresh">Ask the model again, rather than answer from the last time it did.</param>
    Task<EmbeddingSpec?> SpecAsync(CancellationToken ct, bool fresh = false);

    /// <summary>The vector of a search text or a draft (interactive lane); null when disabled, slow or down.</summary>
    Task<float[]?> EmbedQueryAsync(string text, CancellationToken ct);

    /// <summary>Vectors for texts to index, in order (background lane); null for all when any call failed.</summary>
    Task<IReadOnlyList<float[]>?> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct);
}
