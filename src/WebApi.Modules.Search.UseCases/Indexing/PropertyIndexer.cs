using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// Makes the tenant's index say what Module.RealEstate serves now about one listing, as <see cref="TournamentIndexer"/> does for
/// a tournament: it is read again (never taken from the event), once per language (<c>ar</c>, and <c>en</c> when its title
/// differs), and its documents replaced; one that is not on the market any more is removed. Its public id is
/// <c>listing-{id}</c>, its kind <c>property</c> and its post id 0. The owner's and the buyers' data are never in the feed.
/// </summary>
public sealed class PropertyIndexer(IPublishedProperties properties, PostIndexer indexer, IOptions<SearchOptions> options, TimeProvider clock)
{
    public const string Kind = "property";
    public static readonly string[] Languages = ["ar", "en"];

    public static string PublicIdOf(int id) => $"listing-{id}";

    /// <summary>True when the listing is indexed, false when it is not on the market and was removed.</summary>
    public async Task<bool> SyncAsync(int id, WriteTarget target, CancellationToken ct)
    {
        var documents = new List<SearchDocument>();
        var settings = options.Value.RealEstate;
        if (settings.Enabled)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var language in Languages)
            {
                if (await properties.GetAsync(id, language, ct) is not { } page)
                {
                    documents.Clear(); // taken off the market between two reads: nothing of it stays
                    break;
                }
                var document = Document(page, language, settings.PathPrefix);
                if (seen.Add(document.Title)) documents.Add(document); // one language's title only: no twin documents
            }
        }
        return await indexer.WriteAsync(PublicIdOf(id), documents, target, ct);
    }

    private SearchDocument Document(PublishedProperty page, string language, string prefix) => new()
    {
        PublicId = PublicIdOf(page.Id),
        PostId = 0,
        Culture = language,
        Kind = Kind,
        Permalink = $"/{language}/{prefix.Trim('/')}/{page.Id}",
        PublishedAt = page.ModifiedAt,
        IndexedAt = clock.GetUtcNow(),
        Title = page.Title,
        Summary = page.Summary,
        Body = TournamentIndexer.PlainText(page.Text)
    };
}
