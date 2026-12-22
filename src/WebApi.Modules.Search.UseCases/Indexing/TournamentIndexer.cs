using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// Makes the tenant's index say what Module.Tournament serves now about one tournament, as <see cref="PostIndexer"/> does for
/// a post: it is read again (never taken from the event), once per language (<c>ar</c>, and <c>en</c> when its name differs),
/// and its documents replaced; one that is not published any more is removed. Its public id is <c>tournament-{id}</c>, its
/// kind <c>tournament</c> and its post id 0 (it is no post: related-posts lookups by post id never meet it).
/// </summary>
public sealed partial class TournamentIndexer(IPublishedTournaments tournaments, PostIndexer indexer, IOptions<SearchOptions> options, TimeProvider clock)
{
    public const string Kind = "tournament";
    public static readonly string[] Languages = ["ar", "en"];

    public static string PublicIdOf(int id) => $"tournament-{id}";

    /// <summary>True when the tournament is indexed, false when it is not published and was removed.</summary>
    public async Task<bool> SyncAsync(int id, WriteTarget target, CancellationToken ct)
    {
        var documents = new List<SearchDocument>();
        var settings = options.Value.Tournaments;
        if (settings.Enabled)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var language in Languages)
            {
                if (await tournaments.GetAsync(id, language, ct) is not { } page)
                {
                    documents.Clear(); // taken down between two reads: nothing of it stays
                    break;
                }
                var document = Document(page, language, settings.PathPrefix);
                if (seen.Add(document.Title)) documents.Add(document); // one language's name only: no twin documents
            }
        }
        return await indexer.WriteAsync(PublicIdOf(id), documents, target, ct);
    }

    private SearchDocument Document(PublishedTournament page, string language, string prefix)
    {
        var sections = page.Sections ?? new Dictionary<string, string>();
        var body = string.Join("\n", new[] { "teams", "standings", "fixtures", "bracket" }
            .Where(sections.ContainsKey).Select(k => PlainText(sections[k])).Where(t => t.Length > 0));
        var dates = string.Join(" – ", new[] { page.StartsOn, page.EndsOn }.Where(d => d is not null).Select(d => d!.Value.ToString("yyyy-MM-dd")));
        return new SearchDocument
        {
            PublicId = PublicIdOf(page.Id),
            PostId = 0,
            Culture = language,
            Kind = Kind,
            Permalink = $"/{language}/{prefix.Trim('/')}/{page.Id}",
            PublishedAt = page.StartsOn is { } start ? new DateTimeOffset(start.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) : clock.GetUtcNow(),
            IndexedAt = clock.GetUtcNow(),
            Title = page.Name,
            Summary = string.Join(" · ", new[] { page.Sport, dates }.Where(p => !string.IsNullOrWhiteSpace(p))),
            Body = body
        };
    }

    /// <summary>The text of a finished fragment: tags gone (a cell, item or heading ends a word), entities decoded, spaces joined.</summary>
    public static string PlainText(string html)
    {
        var spaced = Tags().Replace(html, " ");
        return Spaces().Replace(WebUtility.HtmlDecode(spaced), " ").Trim();
    }

    [GeneratedRegex("<[^>]*>")] private static partial Regex Tags();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
