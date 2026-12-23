using System.Net;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// Makes the tenant's index say what Module.Tournament serves now about one tournament, as <see cref="PostIndexer"/> does for
/// a post: it is read again (never taken from the event), once per language (<c>ar</c>, and <c>en</c> when its name differs),
/// and its documents replaced; one that is not published any more is removed. Its public id is <c>tournament-{id}</c>, its
/// kind <c>tournament</c> and its post id 0 (it is no post: related-posts lookups by post id never meet it).
/// Each of its teams has a page too, and is indexed with it: public id <c>tournament-{id}-team-{teamId}</c>, kind <c>team</c>, its
/// name, and its squad's names as the text. A team that left the tournament, or all of them when it is taken down, are removed.
/// </summary>
public sealed partial class TournamentIndexer(IPublishedTournaments tournaments, PostIndexer indexer, IOptions<SearchOptions> options, TimeProvider clock)
{
    public const string Kind = "tournament";
    public const string TeamKind = "team";
    public static readonly string[] Languages = ["ar", "en"];

    public static string PublicIdOf(int id) => $"tournament-{id}";

    public static string TeamPublicIdOf(int id, int teamId) => $"tournament-{id}-team-{teamId}";

    private static string TeamPrefixOf(int id) => $"tournament-{id}-team-";

    /// <summary>True when the tournament is indexed, false when it is not published and was removed.</summary>
    public async Task<bool> SyncAsync(int id, WriteTarget target, CancellationToken ct)
    {
        var documents = new List<SearchDocument>();
        var settings = options.Value.Tournaments;
        IReadOnlyList<int> teams = [];
        var names = new Dictionary<string, string>(StringComparer.Ordinal);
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
                names[language] = page.Name;
                if (language == Languages[0] && settings.IncludeTeams) teams = page.Teams ?? [];
                var document = Document(page, language, settings.PathPrefix);
                if (seen.Add(document.Title)) documents.Add(document); // one language's name only: no twin documents
            }
        }
        var written = await indexer.WriteAsync(PublicIdOf(id), documents, target, ct);
        await SyncTeamsAsync(id, written ? teams : [], names, target, ct);
        return written;
    }

    /// <summary>Writes the pages of <paramref name="teamIds"/> and removes those the index still holds of teams that are no longer in the list.</summary>
    private async Task SyncTeamsAsync(int id, IReadOnlyList<int> teamIds, IReadOnlyDictionary<string, string> names, WriteTarget target, CancellationToken ct)
    {
        var settings = options.Value.Tournaments;
        var wanted = teamIds.Distinct().Order().Take(Math.Max(settings.MaxTeams, 0)).ToList();
        // A rebuild writes into an empty index: nothing stale there. The live index may hold teams the tournament no longer has.
        var held = target == WriteTarget.Live ? await indexer.PublicIdsStartingWithAsync(TeamPrefixOf(id), Math.Max(settings.MaxTeams, 0) + 50, ct) : [];
        foreach (var teamId in wanted) await SyncTeamAsync(id, teamId, names, target, ct);
        var keep = wanted.Select(t => TeamPublicIdOf(id, t)).ToHashSet(StringComparer.Ordinal);
        foreach (var stale in held.Where(h => !keep.Contains(h)))
            await indexer.WriteAsync(stale, [], target, ct);
    }

    private async Task SyncTeamAsync(int id, int teamId, IReadOnlyDictionary<string, string> names, WriteTarget target, CancellationToken ct)
    {
        var settings = options.Value.Tournaments;
        var documents = new List<SearchDocument>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var language in Languages)
        {
            if (await tournaments.GetTeamAsync(id, teamId, language, ct) is not { } page)
            {
                documents.Clear(); // the team left, or the tournament was taken down, between two reads
                break;
            }
            var document = TeamDocument(page, language, names.GetValueOrDefault(language), settings.PathPrefix);
            if (seen.Add(document.Title)) documents.Add(document);
        }
        await indexer.WriteAsync(TeamPublicIdOf(id, teamId), documents, target, ct);
    }

    private SearchDocument TeamDocument(PublishedTeam page, string language, string? tournamentName, string prefix) => new()
    {
        PublicId = TeamPublicIdOf(page.TournamentId, page.TeamId),
        PostId = 0,
        Culture = language,
        Kind = TeamKind,
        Permalink = $"/{language}/{prefix.Trim('/')}/{page.TournamentId}/teams/{page.TeamId}",
        PublishedAt = clock.GetUtcNow(),
        IndexedAt = clock.GetUtcNow(),
        Title = page.Name,
        Summary = tournamentName,
        Body = string.Join("\n", (page.Squad ?? []).Select(m => m.Name).Where(n => !string.IsNullOrWhiteSpace(n)))
    };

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
