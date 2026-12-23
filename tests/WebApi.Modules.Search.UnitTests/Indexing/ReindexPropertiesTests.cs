using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

/// <summary>The rebuild's listing step: after the tournaments, before the swap.</summary>
public sealed class ReindexPropertiesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IPublishedContent _content = Substitute.For<IPublishedContent>();
    private readonly IPublishedTournaments _tournaments = Substitute.For<IPublishedTournaments>();
    private readonly IPublishedProperties _properties = Substitute.For<IPublishedProperties>();
    private readonly ISearchIndex _index = Substitute.For<ISearchIndex>();
    private readonly SearchOptions _settings = new() { ReindexBatchSize = 2 };
    private readonly List<(string Id, WriteTarget Target, int Count)> _writes = [];

    public ReindexPropertiesTests()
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
        return new ReindexHandler(_content, _tournaments, new TournamentIndexer(_tournaments, posts, options, TimeProvider.System), _properties,
            new PropertyIndexer(_properties, posts, options, TimeProvider.System), _index, tenant, posts,
            Fixtures.NoEmbedder, new VectorSupport(_index, TimeProvider.System), TimeProvider.System, options);
    }

    private static PublishedProperty Page(int id, string title) => new(id, title, "s", "<p>t</p>", DateTimeOffset.UtcNow);

    [Fact]
    public async Task The_last_page_of_tournaments_leads_to_the_listings_not_the_swap()
    {
        _tournaments.ListAsync(1, 2, Ct).Returns(new PublishedTournamentList(0, []));

        var step = (await Handler().Handle(new ReindexCommand("tour:1:100:1"), Ct)).Value;

        step.Cursor.ShouldBe("prop:1:100:1");
    }

    [Fact]
    public async Task Listings_are_written_to_the_new_index_page_by_page_and_then_the_swap_follows()
    {
        _properties.ListAsync(1, 2, Ct).Returns(new PublishedPropertyList(3, [7, 8]));
        _properties.ListAsync(2, 2, Ct).Returns(new PublishedPropertyList(3, [9]));
        _properties.GetAsync(Arg.Any<int>(), Arg.Any<string>(), Ct).Returns(call => Page(call.ArgAt<int>(0), "شقة " + call.ArgAt<int>(0)));
        _properties.GetAsync(8, Arg.Any<string>(), Ct).Returns((PublishedProperty?)null);

        var first = (await Handler().Handle(new ReindexCommand("prop:1:100:1"), Ct)).Value;
        var second = (await Handler().Handle(new ReindexCommand(first.Cursor), Ct)).Value;

        first.ShouldBe(new ReindexStep("prop:2:100:1", 1, 1));
        second.ShouldBe(new ReindexStep("swap:1:100:1", 1, 0));
        _writes.Select(w => (w.Id, w.Target)).ShouldBe([("listing-7", WriteTarget.Next), ("listing-8", WriteTarget.Next), ("listing-9", WriteTarget.Next)]);
        _writes[1].Count.ShouldBe(0); // 8 left the market: removed
    }

    [Fact]
    public async Task Turned_off_the_step_reads_no_listing_and_goes_on_to_the_swap()
    {
        _settings.RealEstate.Enabled = false;

        var step = (await Handler().Handle(new ReindexCommand("prop:1:100:1"), Ct)).Value;

        step.ShouldBe(new ReindexStep("swap:1:100:1", 0, 0));
        await _properties.DidNotReceiveWithAnyArgs().ListAsync(default, default, default);
    }

    [Fact]
    public async Task RealEstate_not_answering_is_unavailable_and_the_step_can_be_repeated()
    {
        _properties.ListAsync(1, 2, Ct).Returns(Task.FromException<PublishedPropertyList>(new PropertiesUnavailableException("RealEstate answered 503.")));

        var result = await Handler().Handle(new ReindexCommand("prop:1:100:1"), Ct);

        result.Status.ShouldBe(ResultStatus.Unavailable);
    }
}
