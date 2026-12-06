namespace soft.square.net.Search.Indexing;

/// <summary>Documents as one index can hold them.</summary>
public static class IndexDocuments
{
    /// <summary>
    /// What an index of the given vector model keeps of documents: vectors of that model and passages only when it holds
    /// vectors; without them, plain documents (BM25 only). The same documents go to a live index and to the one being built
    /// behind it, whatever model either has.
    /// </summary>
    public static IReadOnlyList<SearchDocument> Fit(IReadOnlyList<SearchDocument> documents, EmbeddingSpec? vectors)
    {
        bool Fits(SearchDocument d) =>
            vectors is not null && d.Embedding is { } v && v.Length == vectors.Dimensions
            && string.Equals(d.EmbeddingModel, vectors.Model, StringComparison.Ordinal);

        var fitted = new List<SearchDocument>(documents.Count);
        foreach (var document in documents)
        {
            if (Fits(document)) fitted.Add(document);
            else if (document.DocType is null)
                fitted.Add(document with { Embedding = null, EmbeddingModel = null }); // a passage without its vector is no use
        }
        return fitted;
    }
}
