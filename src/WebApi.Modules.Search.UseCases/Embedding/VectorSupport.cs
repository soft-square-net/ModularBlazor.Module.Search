using System.Collections.Concurrent;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

/// <summary>
/// Which vector model a tenant's live index holds, kept a few seconds so a search does not ask the cluster each time. A
/// search uses vectors only when the index holds vectors of the embedder's own model: after the embedding model is
/// changed, searches stay on BM25 until the rebuild has moved the alias.
/// </summary>
public sealed class VectorSupport(ISearchIndex index, TimeProvider clock)
{
    private static readonly TimeSpan Keep = TimeSpan.FromSeconds(10);
    private readonly ConcurrentDictionary<string, (EmbeddingSpec? Spec, long At)> _known = new();

    public async Task<EmbeddingSpec?> OfAsync(string alias, CancellationToken ct)
    {
        if (_known.TryGetValue(alias, out var known) && clock.GetElapsedTime(known.At) < Keep) return known.Spec;
        var spec = (await index.StateAsync(alias, ct))?.Vectors;
        _known[alias] = (spec, clock.GetTimestamp());
        return spec;
    }

    /// <summary>The alias just changed (a rebuild moved it).</summary>
    public void Forget(string alias) => _known.TryRemove(alias, out _);
}
