using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases.Events;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

public sealed class PostIndexerTests
{
    private readonly IPublishedContent _content = Substitute.For<IPublishedContent>();
    private readonly ISearchIndex _index = Substitute.For<ISearchIndex>();
    private IReadOnlyList<SearchDocument>? _written;

    public PostIndexerTests() =>
        _index.ReplacePostAsync("mb-acme-docs", "p1", Arg.Do<IReadOnlyList<SearchDocument>>(d => _written = d), Arg.Any<WriteTarget>(), Arg.Any<CancellationToken>())
            .Returns(Task.CompletedTask);

    private PostIndexer Indexer() =>
        new(_content, _index, Fixtures.Index("acme"), Fixtures.NoEmbedder, Options.Create(new SearchOptions()), TimeProvider.System,
            NullLoggerFactory.Instance);

    private void Serves(string? culture, PublishedPost? post) =>
        _content.GetAsync("p1", culture, Arg.Any<CancellationToken>()).Returns(Task.FromResult(post));

    [Fact]
    public async Task Each_language_becomes_a_document_with_its_concept_names()
    {
        var concept = new PublishedConcept("c1", [new("en", "Water", ["H2O"]), new("ar", "ماء", null)]);
        Serves(null, Fixtures.Post("p1", "en", "Water", "Rivers", languages: ["en", "ar"], concepts: [concept]));
        Serves("ar", Fixtures.Post("p1", "ar", "المياه", "الأنهار", concepts: [concept]));

        (await Indexer().SyncAsync("p1", TestContext.Current.CancellationToken)).ShouldBeTrue();

        _written!.Select(d => d.Culture).ShouldBe(["en", "ar"]);
        _written![0].Keywords.ShouldBe(["Water", "H2O"]);
        _written![1].Keywords.ShouldBe(["ماء"]);
        _written![1].ConceptIds.ShouldBe(["c1"]);
        await _index.Received(1).EnsureAsync("mb-acme-docs", Arg.Any<EmbeddingSpec?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_post_no_longer_published_is_removed()
    {
        Serves(null, null);

        (await Indexer().SyncAsync("p1", TestContext.Current.CancellationToken)).ShouldBeFalse();

        _written!.ShouldBeEmpty();
        await _index.DidNotReceive().EnsureAsync(Arg.Any<string>(), Arg.Any<EmbeddingSpec?>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task Content_failing_changes_nothing_and_the_event_is_retried()
    {
        _content.GetAsync("p1", null, Arg.Any<CancellationToken>())
            .Returns(Task.FromException<PublishedPost?>(new ContentUnavailableException("down")));
        var envelope = new IntegrationEnvelope(Guid.NewGuid(), "content.post-published.v1", "acme", "post:1",
            DateTimeOffset.UtcNow, "c", "content", JsonSerializer.SerializeToElement(new { publicId = "p1" }));

        await Should.ThrowAsync<ContentUnavailableException>(() =>
            new PublicationHandler(Indexer()).HandleAsync(envelope, TestContext.Current.CancellationToken));

        await _index.DidNotReceiveWithAnyArgs().ReplacePostAsync(default!, default!, default!, default, TestContext.Current.CancellationToken);
    }
}
