using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>The embedding model did not answer where a document must have its vector (a rebuild's): try again later.</summary>
public sealed class EmbeddingUnavailableException(string message) : Exception(message);

/// <summary>
/// Makes the tenant's index say what Content serves now about one post. What an event says never decides what is
/// written (it may be late or repeated): the post is read again, in each language it has, and its documents replaced; a
/// post that is no longer published is removed.
/// </summary>
public sealed class PostIndexer(IPublishedContent content, ISearchIndex index, TenantIndex tenant, IEmbedder embedder,
    IOptions<SearchOptions> options, TimeProvider clock, ILoggerFactory loggers)
{
    // By name: the host's logger factory keeps ILogger<T> by type, and a module type would stop the unload.
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Search.UseCases.Indexing");

    /// <summary>True when the post is indexed, false when it is not published and was removed.</summary>
    /// <param name="target">Where it is written: the live index (and the one being built behind it, if any), or the new one only.</param>
    public async Task<bool> SyncAsync(string publicId, CancellationToken ct) => await SyncAsync(publicId, WriteTarget.Live, ct);

    public async Task<bool> SyncAsync(string publicId, WriteTarget target, CancellationToken ct)
    {
        var documents = new List<SearchDocument>();
        if (await content.GetAsync(publicId, null, ct) is { } post)
        {
            var original = Culture(post.OriginalLanguage) ?? Culture(post.Language) ?? Guess(post);
            documents.Add(Document(publicId, post, original));
            foreach (var language in (post.Languages ?? []).Select(Culture).OfType<string>().Where(l => l != original).Distinct())
            {
                // Taken down between two reads: nothing of it stays.
                if (await content.GetAsync(publicId, language, ct) is not { } translated)
                {
                    documents.Clear();
                    break;
                }
                documents.Add(Document(publicId, translated, language));
            }
        }

        return await WriteAsync(publicId, documents, target, ct);
    }

    /// <summary>
    /// Replaces everything the index holds under <paramref name="publicId"/> with <paramref name="documents"/> (none: removes it),
    /// with vectors when the index holds them. What <see cref="SyncAsync(string, WriteTarget, CancellationToken)"/> and the
    /// tournaments' indexer share. True when something was written.
    /// </summary>
    public async Task<bool> WriteAsync(string publicId, List<SearchDocument> documents, WriteTarget target, CancellationToken ct)
    {
        var alias = tenant.Alias;
        if (documents.Count > 0 && target == WriteTarget.Live) await EnsureIndexAsync(alias, ct);
        var written = documents.Count > 0 ? await WithVectorsAsync(alias, documents, target, ct) : documents;
        await index.ReplacePostAsync(alias, publicId, written, target, ct);
        _log.LogDebug("Indexed {PublicId}: {Count} language(s), {Documents} document(s)", publicId, documents.Count, written.Count);
        return documents.Count > 0;
    }

    /// <summary>
    /// The public ids in the live index that start with <paramref name="prefix"/> (a tournament's team pages are found this way
    /// when the tournament no longer says which it had). Empty when the tenant has no index.
    /// </summary>
    public async Task<IReadOnlyList<string>> PublicIdsStartingWithAsync(string prefix, int max, CancellationToken ct)
    {
        using var answer = await index.SearchAsync(tenant.Alias, new System.Text.Json.Nodes.JsonObject
        {
            ["size"] = 0,
            ["query"] = new System.Text.Json.Nodes.JsonObject { ["prefix"] = new System.Text.Json.Nodes.JsonObject { ["publicId"] = prefix } },
            ["aggs"] = new System.Text.Json.Nodes.JsonObject { ["ids"] = new System.Text.Json.Nodes.JsonObject
                { ["terms"] = new System.Text.Json.Nodes.JsonObject { ["field"] = "publicId", ["size"] = Math.Max(max, 1) } } }
        }, ct);
        return answer is null ? [] : [.. answer.RootElement.GetProperty("aggregations").GetProperty("ids").GetProperty("buckets")
            .EnumerateArray().Select(b => b.GetProperty("key").GetString()!)];
    }

    /// <summary>
    /// The tenant's first post makes its index, with vectors when the embedder answers. When it does not (down at that
    /// moment), the index is made without them rather than holding up publishing: a rebuild adds them.
    /// </summary>
    private async Task EnsureIndexAsync(string alias, CancellationToken ct)
    {
        EmbeddingSpec? vectors = null;
        if (embedder.Enabled && await index.StateAsync(alias, ct) is null)
        {
            vectors = await embedder.SpecAsync(ct);
            if (vectors is null)
                _log.LogWarning("Index {Alias} is made without vectors: the embedding model did not answer. Rebuild the index to add them.", alias);
        }
        await index.EnsureAsync(alias, vectors, ct);
    }

    /// <summary>
    /// Each language's document gets its vector, and its passages theirs, when an index it goes to holds vectors of the
    /// embedder's model. The embedder may be slow or down: then the documents are written as they are (BM25 only) and a
    /// rebuild adds the vectors.
    /// </summary>
    private async Task<IReadOnlyList<SearchDocument>> WithVectorsAsync(string alias, List<SearchDocument> documents, WriteTarget target,
        CancellationToken ct)
    {
        if (!embedder.Enabled || !(await index.VectorModelsAsync(alias, target, ct)).Any(m => m.Model == embedder.Model)) return documents;
        var settings = options.Value.Embeddings;
        var all = new List<SearchDocument>();
        var texts = new List<string>();
        foreach (var document in documents)
        {
            all.Add(document);
            texts.Add(PostEmbeddingText(document, settings.MaxInputChars));
            var ordinal = 0;
            foreach (var passage in Passages.Split(document.Body, settings.PassageChars, settings.MaxPassages))
            {
                all.Add(document with
                {
                    DocType = SearchDocument.Passage, Ordinal = ordinal++, Body = passage, Summary = null, Keywords = [], Credits = "", ConceptIds = []
                });
                texts.Add(passage);
            }
        }

        if (await embedder.EmbedDocumentsAsync(texts, ct) is not { } vectors)
        {
            // A rebuild never writes a vector-less document into the new index: the step is repeated when the model is back.
            if (target == WriteTarget.Next) throw new EmbeddingUnavailableException("The embedding model stopped answering during the rebuild.");
            _log.LogInformation("Indexing without vectors: the embedding model did not answer.");
            return documents;
        }
        var model = embedder.Model!;
        return [.. all.Select((d, i) => d with { Embedding = vectors[i], EmbeddingModel = model })];
    }

    /// <summary>What stands for a post as a whole: its title, summary, keywords and the start of its text.</summary>
    public static string PostEmbeddingText(SearchDocument document, int max)
    {
        var text = string.Join("\n", new[] { document.Title, document.Summary, string.Join(", ", document.Keywords), document.Body }
            .Where(p => !string.IsNullOrWhiteSpace(p)));
        return text.Length <= max ? text : text[..max];
    }

    private SearchDocument Document(string publicId, PublishedPost post, string culture)
    {
        var words = PostText.Read(post);
        var language = culture.Split('-')[0];
        var concepts = post.Concepts ?? [];
        return new SearchDocument
        {
            PublicId = publicId,
            PostId = post.Id,
            Culture = culture,
            Kind = post.PostKind,
            CategoryId = post.CategoryId,
            ConceptIds = [.. concepts.Select(c => c.Id).Distinct()],
            Keywords = [.. concepts.SelectMany(c => c.Labels ?? [])
                .Where(l => l.Language.Split('-')[0].Equals(language, StringComparison.OrdinalIgnoreCase))
                .SelectMany(l => (l.Alternates ?? []).Prepend(l.Name))
                .Where(n => !string.IsNullOrWhiteSpace(n)).Distinct().Take(100)],
            Permalink = post.CanonicalPath,
            PublishedAt = post.PublishedAt,
            IndexedAt = clock.GetUtcNow(),
            Title = words.Title,
            Summary = words.Summary,
            Body = words.Body,
            Credits = words.Credits
        };
    }

    private static string? Culture(string? language) =>
        string.IsNullOrWhiteSpace(language) ? null : language.Trim().ToLowerInvariant();

    /// <summary>For a Content that does not name the post's own language: Arabic letters, else English.</summary>
    private static string Guess(PublishedPost post)
    {
        var words = PostText.Read(post);
        return LanguageGuess.Of(words.Title + words.Body);
    }
}
