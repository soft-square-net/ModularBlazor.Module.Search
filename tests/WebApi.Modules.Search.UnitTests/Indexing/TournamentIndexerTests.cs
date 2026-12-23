using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Events;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

/// <summary>Published tournaments in the index: what is written for one, what removes it, and the events that cause it.</summary>
public sealed class TournamentIndexerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IPublishedTournaments _tournaments = Substitute.For<IPublishedTournaments>();
    private readonly ISearchIndex _index = Substitute.For<ISearchIndex>();
    private readonly SearchOptions _settings = new();
    private IReadOnlyList<SearchDocument>? _written;
    private string? _writtenId;

    public TournamentIndexerTests() =>
        _index.ReplacePostAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Do<IReadOnlyList<SearchDocument>>(d => _written = d), Arg.Any<WriteTarget>(), Arg.Any<CancellationToken>())
            .Returns(call => { _writtenId = call.ArgAt<string>(1); return Task.CompletedTask; });

    private TournamentIndexer Indexer()
    {
        var options = Options.Create(_settings);
        var posts = new PostIndexer(Substitute.For<IPublishedContent>(), _index, Fixtures.Index("acme"), Fixtures.NoEmbedder, options, TimeProvider.System, NullLoggerFactory.Instance);
        return new TournamentIndexer(_tournaments, posts, options, TimeProvider.System);
    }

    private static PublishedTournament Page(string name, int id = 7) => new(id, name, "football", new DateOnly(2027, 1, 1), new DateOnly(2027, 5, 30), 3,
        new Dictionary<string, string>
        {
            ["teams"] = "<section class=\"tournament-teams\"><h2>Teams</h2><ul><li><bdi>Al Ahly</bdi></li><li><bdi>Zamalek &amp; Co</bdi></li></ul></section>",
            ["standings"] = "<table><tr><td>Al Ahly</td><td>9</td></tr></table>"
        });

    [Fact]
    public async Task A_published_tournament_becomes_a_document_per_language_with_its_text_and_address()
    {
        _tournaments.GetAsync(7, "ar", Ct).Returns(Page("الدوري"));
        _tournaments.GetAsync(7, "en", Ct).Returns(Page("League"));

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeTrue();

        _writtenId.ShouldBe("tournament-7");
        _written!.Select(d => (d.Culture, d.Title, d.Permalink)).ShouldBe([("ar", "الدوري", "/ar/tournaments/7"), ("en", "League", "/en/tournaments/7")]);
        var english = _written![1];
        english.Kind.ShouldBe("tournament");
        english.PostId.ShouldBe(0);
        english.PublicId.ShouldBe("tournament-7");
        english.Body.ShouldContain("Al Ahly");
        english.Body.ShouldContain("Zamalek & Co");
        english.Body.ShouldNotContain("<");
        english.Summary.ShouldBe("football · 2027-01-01 – 2027-05-30");
        await _index.Received(1).EnsureAsync("mb-acme-docs", Arg.Any<EmbeddingSpec?>(), Ct);
    }

    [Fact]
    public async Task A_tournament_with_one_name_gets_one_document_not_a_twin()
    {
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(Page("الدوري"));

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        _written!.Select(d => d.Culture).ShouldBe(["ar"]);
    }

    [Fact]
    public async Task A_tournament_that_is_not_published_any_more_is_removed()
    {
        _tournaments.GetAsync(7, "ar", Ct).Returns(Page("الدوري"));
        _tournaments.GetAsync(7, "en", Ct).Returns((PublishedTournament?)null);

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeFalse();

        _written!.ShouldBeEmpty();
        await _index.DidNotReceive().EnsureAsync(Arg.Any<string>(), Arg.Any<EmbeddingSpec?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_address_follows_the_path_prefix_setting()
    {
        _settings.Tournaments.PathPrefix = "/competitions/";
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(Page("الدوري"));

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        _written![0].Permalink.ShouldBe("/ar/competitions/7");
    }

    [Fact]
    public async Task Turned_off_nothing_is_read_and_anything_held_is_removed()
    {
        _settings.Tournaments.Enabled = false;

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeFalse();

        await _tournaments.DidNotReceiveWithAnyArgs().GetAsync(default, default!, default);
        _written!.ShouldBeEmpty();
    }

    [Fact]
    public async Task Tournament_failing_changes_nothing_and_the_event_is_retried()
    {
        _tournaments.GetAsync(7, "ar", Ct).Returns(Task.FromException<PublishedTournament?>(new TournamentsUnavailableException("down")));

        await Should.ThrowAsync<TournamentsUnavailableException>(() => Handle("tournament.tournament-changed.v1", new { id = 7 }));

        await _index.DidNotReceiveWithAnyArgs().ReplacePostAsync(default!, default!, default!, default, default);
    }

    [Fact]
    public async Task The_event_names_the_tournament_by_id_and_it_is_read_again()
    {
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(Page("الدوري"));

        await Handle("tournament.tournament-published.v1", new { id = 7, version = 2, nameAr = "stale", nameEn = "stale", sport = "football" });

        await _tournaments.Received().GetAsync(7, "ar", Ct);
        _written![0].Title.ShouldBe("الدوري");
    }

    [Fact]
    public async Task An_event_without_an_id_is_ignored()
    {
        await Handle("tournament.tournament-changed.v1", new { });

        await _tournaments.DidNotReceiveWithAnyArgs().GetAsync(default, default!, default);
    }

    private static PublishedTournament WithTeams(string name, params int[] teams) => Page(name) with { Teams = teams };

    private static PublishedTeam Team(int id, string name, params string[] players) =>
        new(7, id, name, [.. players.Select((p, i) => new PublishedSquadMember(p, i + 1, "forward"))]);

    private void HeldInIndex(params string[] publicIds) =>
        _index.SearchAsync(Arg.Any<string>(), Arg.Any<System.Text.Json.Nodes.JsonObject>(), Arg.Any<CancellationToken>()).Returns(
            JsonDocument.Parse("""{"aggregations":{"ids":{"buckets":[""" + string.Join(",", publicIds.Select(p => $$"""{"key":"{{p}}"}""")) + "]}}}"));

    private IReadOnlyList<SearchDocument>? WrittenFor(string publicId) =>
        _index.ReceivedCalls().Where(c => c.GetMethodInfo().Name == nameof(ISearchIndex.ReplacePostAsync) && (string)c.GetArguments()[1]! == publicId)
            .Select(c => (IReadOnlyList<SearchDocument>)c.GetArguments()[2]!).LastOrDefault();

    [Fact]
    public async Task Each_team_gets_a_page_document_per_language_with_its_squad_as_the_text()
    {
        _tournaments.GetAsync(7, "ar", Ct).Returns(WithTeams("الدوري", 3, 2, 2));
        _tournaments.GetAsync(7, "en", Ct).Returns(WithTeams("League", 3, 2, 2));
        _tournaments.GetTeamAsync(7, 2, "ar", Ct).Returns(Team(2, "الأهلي", "أحمد", "خالد"));
        _tournaments.GetTeamAsync(7, 2, "en", Ct).Returns(Team(2, "Al Ahly", "Ahmed", "Khaled"));
        _tournaments.GetTeamAsync(7, 3, "ar", Ct).Returns(Team(3, "الزمالك"));
        _tournaments.GetTeamAsync(7, 3, "en", Ct).Returns(Team(3, "Zamalek"));

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        var ahly = WrittenFor("tournament-7-team-2")!;
        ahly.Select(d => (d.Culture, d.Title, d.Permalink, d.Kind, d.PostId)).ShouldBe(
            [("ar", "الأهلي", "/ar/tournaments/7/teams/2", "team", 0), ("en", "Al Ahly", "/en/tournaments/7/teams/2", "team", 0)]);
        ahly[1].Body.ShouldBe("Ahmed\nKhaled");
        ahly[1].Summary.ShouldBe("League");
        WrittenFor("tournament-7-team-3")!.Count.ShouldBe(2); // once each: a repeated id is read once
        await _tournaments.Received(1).GetTeamAsync(7, 2, "ar", Ct);
    }

    [Fact]
    public async Task A_team_that_left_the_tournament_is_removed_from_the_index()
    {
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(WithTeams("الدوري", 2));
        _tournaments.GetTeamAsync(7, 2, Arg.Any<string>(), Ct).Returns(Team(2, "الأهلي"));
        HeldInIndex("tournament-7-team-2", "tournament-7-team-9");

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        WrittenFor("tournament-7-team-9")!.ShouldBeEmpty();
        WrittenFor("tournament-7-team-2")!.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Taking_the_tournament_down_removes_its_teams_too()
    {
        _tournaments.GetAsync(7, "ar", Ct).Returns((PublishedTournament?)null);
        HeldInIndex("tournament-7-team-2", "tournament-7-team-3");

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeFalse();

        WrittenFor("tournament-7-team-2")!.ShouldBeEmpty();
        WrittenFor("tournament-7-team-3")!.ShouldBeEmpty();
        await _tournaments.DidNotReceiveWithAnyArgs().GetTeamAsync(default, default, default!, default);
    }

    [Fact]
    public async Task A_team_page_that_is_gone_between_reads_leaves_nothing_of_it()
    {
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(WithTeams("الدوري", 2));
        _tournaments.GetTeamAsync(7, 2, "ar", Ct).Returns(Team(2, "الأهلي"));
        _tournaments.GetTeamAsync(7, 2, "en", Ct).Returns((PublishedTeam?)null);

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        WrittenFor("tournament-7-team-2")!.ShouldBeEmpty();
    }

    [Fact]
    public async Task Teams_can_be_left_out_and_are_capped()
    {
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(WithTeams("الدوري", 1, 2, 3));
        _tournaments.GetTeamAsync(7, Arg.Any<int>(), Arg.Any<string>(), Ct).Returns(call => Team(call.ArgAt<int>(1), "T"));

        _settings.Tournaments.MaxTeams = 2;
        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);
        WrittenFor("tournament-7-team-2").ShouldNotBeNull();
        WrittenFor("tournament-7-team-3").ShouldBeNull();

        _tournaments.ClearReceivedCalls();
        _settings.Tournaments.IncludeTeams = false;
        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);
        await _tournaments.DidNotReceiveWithAnyArgs().GetTeamAsync(default, default, default!, default);
    }

    [Fact]
    public async Task A_rebuild_writes_teams_into_the_new_index_without_looking_for_stale_ones()
    {
        _tournaments.GetAsync(7, Arg.Any<string>(), Ct).Returns(WithTeams("الدوري", 2));
        _tournaments.GetTeamAsync(7, 2, Arg.Any<string>(), Ct).Returns(Team(2, "الأهلي"));

        await Indexer().SyncAsync(7, WriteTarget.Next, Ct);

        await _index.DidNotReceiveWithAnyArgs().SearchAsync(default!, default!, default);
        WrittenFor("tournament-7-team-2")!.ShouldNotBeEmpty();
    }

    private Task Handle(string type, object data) =>
        new TournamentHandler(Indexer()).HandleAsync(
            new IntegrationEnvelope(Guid.NewGuid(), type, "acme", "tournament:7", DateTimeOffset.UtcNow, "c", "tournament", JsonSerializer.SerializeToElement(data)), Ct);

    [Theory]
    [InlineData("<td>a</td><td>b</td>", "a b")]
    [InlineData("<p>Zamalek &amp; Co &lt;b&gt;</p>", "Zamalek & Co <b>")]
    [InlineData("  <h2>x</h2>\n\n<li> y </li> ", "x y")]
    [InlineData("", "")]
    public void Plain_text_has_no_tags_and_decoded_entities(string html, string text) => TournamentIndexer.PlainText(html).ShouldBe(text);

    [Fact]
    public void The_module_subscribes_to_the_three_tournament_events_besides_the_post_ones()
    {
        SearchEvents.Subscriptions.ShouldContain("tournament.tournament-published.v1");
        SearchEvents.Subscriptions.ShouldContain("tournament.tournament-unpublished.v1");
        SearchEvents.Subscriptions.ShouldContain("tournament.tournament-changed.v1");
        SearchEvents.Subscriptions.ShouldContain("content.post-published.v1");
        SearchEvents.Subscriptions.Count.ShouldBe(7);
    }
}
