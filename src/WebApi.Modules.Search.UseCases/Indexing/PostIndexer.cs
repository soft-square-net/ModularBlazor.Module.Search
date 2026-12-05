using Microsoft.Extensions.Logging;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// Makes the tenant's index say what Content serves now about one post. What an event says never decides what is
/// written (it may be late or repeated): the post is read again, in each language it has, and its documents replaced; a
/// post that is no longer published is removed.
/// </summary>
public sealed class PostIndexer(IPublishedContent content, ISearchIndex index, TenantIndex tenant, TimeProvider clock,
    ILoggerFactory loggers)
{
    // By name: the host's logger factory keeps ILogger<T> by type, and a module type would stop the unload.
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Search.UseCases.Indexing");

    /// <summary>True when the post is indexed, false when it is not published and was removed.</summary>
    public async Task<bool> SyncAsync(string publicId, CancellationToken ct)
    {
        var alias = tenant.Alias;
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

        if (documents.Count > 0) await index.EnsureAsync(alias, ct);
        await index.ReplacePostAsync(alias, publicId, documents, ct);
        _log.LogDebug("Indexed {PublicId}: {Count} language(s)", publicId, documents.Count);
        return documents.Count > 0;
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
        var letters = (words.Title + words.Body).Where(char.IsLetter).Take(500).ToList();
        return letters.Count(c => c is >= '؀' and <= 'ۿ') * 2 > letters.Count ? "ar" : "en";
    }
}
