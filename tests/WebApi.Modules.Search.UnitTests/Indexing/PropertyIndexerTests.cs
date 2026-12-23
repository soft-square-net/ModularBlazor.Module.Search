using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Events;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

/// <summary>Listings on the market in the index: what is written for one, what removes it, and the events that cause it.</summary>
public sealed class PropertyIndexerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private readonly IPublishedProperties _properties = Substitute.For<IPublishedProperties>();
    private readonly ISearchIndex _index = Substitute.For<ISearchIndex>();
    private readonly SearchOptions _settings = new();
    private IReadOnlyList<SearchDocument>? _written;
    private string? _writtenId;

    public PropertyIndexerTests() =>
        _index.ReplacePostAsync(Arg.Any<string>(), Arg.Any<string>(), Arg.Do<IReadOnlyList<SearchDocument>>(d => _written = d), Arg.Any<WriteTarget>(), Arg.Any<CancellationToken>())
            .Returns(call => { _writtenId = call.ArgAt<string>(1); return Task.CompletedTask; });

    private PropertyIndexer Indexer()
    {
        var options = Options.Create(_settings);
        var posts = new PostIndexer(Substitute.For<IPublishedContent>(), _index, Fixtures.Index("acme"), Fixtures.NoEmbedder, options, TimeProvider.System, NullLoggerFactory.Instance);
        return new PropertyIndexer(_properties, posts, options, TimeProvider.System);
    }

    private static PublishedProperty Page(string title, int id = 7) =>
        new(id, title, "Apartment for sale in Maadi", "<p>Three bedrooms &amp; a balcony</p><p>Near the metro</p>", new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task A_listing_on_the_market_becomes_a_document_per_language_with_its_text_and_address()
    {
        _properties.GetAsync(7, "ar", Ct).Returns(Page("شقة في المعادي"));
        _properties.GetAsync(7, "en", Ct).Returns(Page("Maadi apartment"));

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeTrue();

        _writtenId.ShouldBe("listing-7");
        _written!.Select(d => (d.Culture, d.Title, d.Permalink)).ShouldBe([("ar", "شقة في المعادي", "/ar/properties/7"), ("en", "Maadi apartment", "/en/properties/7")]);
        var english = _written![1];
        english.Kind.ShouldBe("property");
        english.PostId.ShouldBe(0);
        english.PublicId.ShouldBe("listing-7");
        english.Body.ShouldBe("Three bedrooms & a balcony Near the metro");
        english.Summary.ShouldBe("Apartment for sale in Maadi");
        english.PublishedAt.ShouldBe(new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero));
        await _index.Received(1).EnsureAsync("mb-acme-docs", Arg.Any<EmbeddingSpec?>(), Ct);
    }

    [Fact]
    public async Task A_listing_with_one_title_gets_one_document_not_a_twin()
    {
        _properties.GetAsync(7, Arg.Any<string>(), Ct).Returns(Page("Maadi"));

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        _written!.Select(d => d.Culture).ShouldBe(["ar"]);
    }

    [Fact]
    public async Task A_listing_that_left_the_market_is_removed()
    {
        _properties.GetAsync(7, "ar", Ct).Returns(Page("شقة"));
        _properties.GetAsync(7, "en", Ct).Returns((PublishedProperty?)null);

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeFalse();

        _written!.ShouldBeEmpty();
        await _index.DidNotReceive().EnsureAsync(Arg.Any<string>(), Arg.Any<EmbeddingSpec?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task The_address_follows_the_path_prefix_setting()
    {
        _settings.RealEstate.PathPrefix = "/listings/";
        _properties.GetAsync(7, Arg.Any<string>(), Ct).Returns(Page("شقة"));

        await Indexer().SyncAsync(7, WriteTarget.Live, Ct);

        _written![0].Permalink.ShouldBe("/ar/listings/7");
    }

    [Fact]
    public async Task Turned_off_nothing_is_read_and_anything_held_is_removed()
    {
        _settings.RealEstate.Enabled = false;

        (await Indexer().SyncAsync(7, WriteTarget.Live, Ct)).ShouldBeFalse();

        await _properties.DidNotReceiveWithAnyArgs().GetAsync(default, default!, default);
        _written!.ShouldBeEmpty();
    }

    [Fact]
    public async Task RealEstate_failing_changes_nothing_and_the_event_is_retried()
    {
        _properties.GetAsync(7, "ar", Ct).Returns(Task.FromException<PublishedProperty?>(new PropertiesUnavailableException("down")));

        await Should.ThrowAsync<PropertiesUnavailableException>(() => Handle("realestate.listing-changed.v1", new { id = 7 }));

        await _index.DidNotReceiveWithAnyArgs().ReplacePostAsync(default!, default!, default!, default, default);
    }

    [Theory]
    [InlineData("realestate.listing-changed.v1")]
    [InlineData("realestate.listing-status-changed.v1")]
    public async Task The_event_names_the_listing_by_id_and_it_is_read_again(string type)
    {
        _properties.GetAsync(7, Arg.Any<string>(), Ct).Returns(Page("شقة"));

        await Handle(type, new { id = 7, version = 2, title = "stale", from = "Draft", to = "Active" });

        await _properties.Received().GetAsync(7, "ar", Ct);
        _written![0].Title.ShouldBe("شقة");
    }

    [Fact]
    public async Task An_event_without_an_id_is_ignored()
    {
        await Handle("realestate.listing-changed.v1", new { });

        await _properties.DidNotReceiveWithAnyArgs().GetAsync(default, default!, default);
    }

    private Task Handle(string type, object data) =>
        new PropertyHandler(Indexer()).HandleAsync(
            new IntegrationEnvelope(Guid.NewGuid(), type, "acme", "listing:7", DateTimeOffset.UtcNow, "c", "realestate", JsonSerializer.SerializeToElement(data)), Ct);

    [Fact]
    public void The_module_subscribes_to_every_listing_event()
    {
        SearchEvents.Subscriptions.ShouldContain("realestate.listing-*.v1");
    }
}
