using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

/// <summary>The rebuild's tournament step: after the posts, before the swap.</summary>
public sealed class ReindexTournamentsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IPublishedContent _content = Substitute.For<IPublishedContent>();
    private readonly IPublishedTournaments _tournaments = Substitute.For<IPublishedTournaments>();
    private readonly ISearchIndex _index = Substitute.For<ISearchIndex>();
    private readonly SearchOptions _settings = new() { ReindexBatchSize = 2 };
    private readonly List<(string Id, WriteTarget Target, int Count)> _writes = [];

    public ReindexTournamentsTests()
    {
        _index.StateAsync("mb-acme-docs-next", Ct).ReturnsForAnyArgs(new IndexState("mb-acme-docs-v2", 2, null));
        _index.ReplacePostAsync(default!, default!, default!, default, default).ReturnsForAnyArgs(call =>
        {
            _writes.Add((call.ArgAt<string>(1), call.ArgAt<WriteTarget>(3), call.ArgAt<IReadOnlyList<SearchDocument>>(2).Count));
            return Task.CompletedTask;
        });
    }

    private ReindexHandler Handler()
    {
        var options = Options.Create(_settings);
        var tenant = Fixtures.Index("acme");
        var posts = new PostIndexer(_content, _index, tenant, Fixtures.NoEmbedder, options, TimeProvider.System, NullLoggerFactory.Instance);
        var properties = Substitute.For<IPublishedProperties>();
        properties.ListAsync(default, default, default).ReturnsForAnyArgs(new PublishedPropertyList(0, []));
        return new ReindexHandler(_content, _tournaments, new TournamentIndexer(_tournaments, posts, options, TimeProvider.System), properties,
            new PropertyIndexer(properties, posts, options, TimeProvider.System), _index, tenant, posts,
            Fixtures.NoEmbedder, new VectorSupport(_index, TimeProvider.System), TimeProvider.System, options);
    }

    private static PublishedTournament Page(int id, string name) => new(id, name, "football", null, null, 1, new Dictionary<string, string>());

    [Fact]
    public async Task The_last_page_of_posts_leads_to_the_tournaments_not_the_swap()
    {
        _content.ListAsync(1, 2, Ct).Returns(new PublishedList(0, []));

        var step = (await Handler().Handle(new ReindexCommand("list:1:100:1"), Ct)).Value;

        step.Cursor.ShouldBe("tour:1:100:1");
    }

    [Fact]
    public async Task Tournaments_are_written_to_the_new_index_page_by_page_and_then_the_swap_follows()
    {
        _tournaments.ListAsync(1, 2, Ct).Returns(new PublishedTournamentList(3, [7, 8]));
        _tournaments.ListAsync(2, 2, Ct).Returns(new PublishedTournamentList(3, [9]));
        _tournaments.GetAsync(Arg.Any<int>(), Arg.Any<string>(), Ct).Returns(call => Page(call.ArgAt<int>(0), "الدوري " + call.ArgAt<int>(0)));
        _tournaments.GetAsync(8, Arg.Any<string>(), Ct).Returns((PublishedTournament?)null);

        var first = (await Handler().Handle(new ReindexCommand("tour:1:100:1"), Ct)).Value;
        var second = (await Handler().Handle(new ReindexCommand(first.Cursor), Ct)).Value;

        first.ShouldBe(new ReindexStep("tour:2:100:1", 1, 1));
        second.ShouldBe(new ReindexStep("prop:1:100:1", 1, 0));
        _writes.Select(w => (w.Id, w.Target)).ShouldBe([("tournament-7", WriteTarget.Next), ("tournament-8", WriteTarget.Next), ("tournament-9", WriteTarget.Next)]);
        _writes[1].Count.ShouldBe(0); // 8 was taken down: removed
    }

    [Fact]
    public async Task Turned_off_the_step_reads_no_tournament_and_goes_on_to_the_swap()
    {
        _settings.Tournaments.Enabled = false;

        var step = (await Handler().Handle(new ReindexCommand("tour:1:100:1"), Ct)).Value;

        step.ShouldBe(new ReindexStep("prop:1:100:1", 0, 0));
        await _tournaments.DidNotReceiveWithAnyArgs().ListAsync(default, default, default);
    }

    [Fact]
    public async Task Tournament_not_answering_is_unavailable_and_the_step_can_be_repeated()
    {
        _tournaments.ListAsync(1, 2, Ct).Returns(Task.FromException<PublishedTournamentList>(new TournamentsUnavailableException("Tournament answered 503.")));

        var result = await Handler().Handle(new ReindexCommand("tour:1:100:1"), Ct);

        result.Status.ShouldBe(ResultStatus.Unavailable);
    }
}
