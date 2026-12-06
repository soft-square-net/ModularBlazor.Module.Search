namespace soft.square.net.Search.Indexing;

/// <summary>The embedding model an index holds vectors of, and their size.</summary>
public sealed record EmbeddingSpec(string Model, int Dimensions);

/// <summary>Which index a write goes to while the tenant's index is being rebuilt behind the live one.</summary>
public enum WriteTarget
{
    /// <summary>The live index and, when a rebuild is running, the new one too: nothing an event writes is lost by the swap.</summary>
    Live,

    /// <summary>The new index only (the rebuild's own writes).</summary>
    Next
}

/// <summary>
/// One physical index behind an alias.
/// </summary>
/// <param name="Index">Its name, <c>{alias}-v{generation}</c>.</param>
/// <param name="Generation">Grows with every rebuild; the index of a tenant that never rebuilt is <see cref="IndexDefinition.MappingVersion"/>.</param>
/// <param name="Vectors">The vectors it can hold; null for an index made without an embedder (BM25 only, whatever is configured now).</param>
public sealed record IndexState(string Index, int Generation, EmbeddingSpec? Vectors);
