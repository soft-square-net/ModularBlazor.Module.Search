using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;
using soft.square.net.WebApi.Modules.Search.UseCases.Events;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;
using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>
/// Embeddings against a real OpenSearch and the real Ollama client, with a fake Ollama (<see cref="FakeOllama"/>) whose
/// vectors put words of one topic on one axis: hybrid search, related posts, similar-text, tenants, and a rebuild that
/// changes the embedding model while searches go on.
/// </summary>
public sealed class HybridSearchTests : IAsyncLifetime
{
    private readonly string _prefix = $"h{Guid.NewGuid():N}"[..13];
    private readonly FakeContent _content = new();
    private readonly FakeOllama _ollama = new();
    private readonly ModuleHttp _http = new();
    private SearchOptions _options = default!;
    private ISearchIndex _index = default!;
    private readonly List<HttpClient> _clients = [];

    public ValueTask InitializeAsync()
    {
        _options = new SearchOptions
        {
            OpenSearchUrl = TestCluster.Url, IndexPrefix = _prefix, ApiBaseUrl = _content.Url, ReindexBatchSize = 2,
            // Unrelated posts score 0.5 (cosine 0); the fake's topics put related ones near 1.
            MinVectorScore = 0.75,
            Embeddings = { Endpoint = _ollama.Url, Model = "concept-5", BackgroundPauseMs = 1, YieldAfterQueryMs = 0 }
        };
        _index = new OpenSearchClient(_http.Client, new Uri(_options.OpenSearchUrl));
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        await TestCluster.DeleteAsync(_prefix);
        foreach (var client in _clients) client.Dispose();
        _http.Dispose();
        _content.Dispose();
        _ollama.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Scope(PostIndexer Indexer, SearchPostsHandler Search, RelatedPostsHandler Related, SimilarTextHandler Similar,
        ReindexHandler Reindex, SearchStatusHandler Status);

    /// <summary>What the module's container builds for one tenant's scope; the embedder (one per "start of the module") is shared.</summary>
    private Scope For(string tenant, IEmbedder? embedder = null)
    {
        embedder ??= _embedder ??= NewEmbedder();
        var context = new FixedTenant(tenant);
        var options = Options.Create(_options);
        var alias = new TenantIndex(context, options);
        var content = new ContentHttp(_http.Client, context, options);
        var tournaments = new TournamentsHttp(_http.Client, context, options);
        var properties = new PropertiesHttp(_http.Client, context, options);
        var support = _support ??= new VectorSupport(_index, TimeProvider.System);
        var indexer = new PostIndexer(content, _index, alias, embedder, options, TimeProvider.System, NullLoggerFactory.Instance);
        return new Scope(indexer,
            new SearchPostsHandler(_index, alias, embedder, support, options, NullLoggerFactory.Instance),
            new RelatedPostsHandler(_index, alias, options, NullLoggerFactory.Instance),
            new SimilarTextHandler(_index, alias, embedder, support, options, NullLoggerFactory.Instance),
            new ReindexHandler(content, tournaments, new TournamentIndexer(tournaments, indexer, options, TimeProvider.System), properties, new PropertyIndexer(properties, indexer, options, TimeProvider.System), _index, alias, indexer, embedder, support, TimeProvider.System, options),
            new SearchStatusHandler(_index, alias, embedder));
    }

    private IEmbedder? _embedder;
    private VectorSupport? _support;

    private Embedder NewEmbedder(string? model = null)
    {
        var http = new HttpClient { BaseAddress = new Uri(_ollama.Url + "/") };
        _clients.Add(http);
        var options = Options.Create(new SearchOptions { Embeddings = { Endpoint = _ollama.Url, Model = model ?? _options.Embeddings.Model, BackgroundPauseMs = 1, YieldAfterQueryMs = 0 } });
        return new Embedder(new OllamaApiClient(http, options.Value.Embeddings.Model), options, TimeProvider.System, NullLoggerFactory.Instance);
    }

    private async Task PublishAsync(string tenant, string publicId, params PublishedPost[] languages)
    {
        if (languages.Length > 0) _content.Posts[(tenant, publicId)] = languages;
        else _content.Posts.TryRemove((tenant, publicId), out _);
        var envelope = new IntegrationEnvelope(Guid.NewGuid(), "content.post-published.v1", tenant, "post:1",
            DateTimeOffset.UtcNow, "c", "content", JsonSerializer.SerializeToElement(new { publicId }));
        await new PublicationHandler(For(tenant).Indexer).HandleAsync(envelope, Ct);
    }

    private static PublishedPost[] Post(string publicId, int id, string language, string title, string text) =>
        [Fixtures.Post(publicId, language, title, text, id, languages: [language], original: language)];

    // None of these use the words "heavy" or "rainfall" (or anything close), yet the first two are about the same thing.
    private Task PublishCorpusAsync(string tenant = "acme") => Task.WhenAll(
        PublishAsync(tenant, "river", Post("river", 1, "en", "The river overflowed",
            "Villages were evacuated after the storm. Rescue crews reached the dam at night and boats crossed the streets.")),
        PublishAsync(tenant, "dam", Post("dam", 2, "en", "Engineers open the new dam",
            "The dam holds back the river and protects the villages from a flood.")),
        PublishAsync(tenant, "bank", Post("bank", 3, "en", "Bank raises rates as inflation climbs",
            "Prices keep rising and the market expects another rise in rates.")),
        PublishAsync(tenant, "final", Post("final", 4, "en", "League final ends with a late goal",
            "The striker scored in the last minute and the coach praised the team.")));

    private async Task<SearchPage> SearchAsync(string tenant, string text, string? mode = null, string? culture = null)
    {
        var result = await For(tenant).Search.Handle(new SearchPostsQuery(text, culture, Mode: mode), Ct);
        result.IsSuccess.ShouldBeTrue(string.Join("; ", result.Errors));
        return result.Value;
    }

    [Fact]
    public async Task A_post_with_no_word_in_common_is_found_by_meaning()
    {
        await PublishCorpusAsync();

        var text = await SearchAsync("acme", "heavy rainfall", SearchModes.Bm25);
        var hybrid = await SearchAsync("acme", "heavy rainfall");

        text.Items.ShouldBeEmpty();
        text.Mode.ShouldBe(SearchModes.Bm25);
        hybrid.Mode.ShouldBe(SearchModes.Hybrid);
        hybrid.Items.Select(h => h.PublicId).ShouldBe(["river", "dam"], ignoreOrder: true); // the other topics fall under the minimum score
    }

    [Fact]
    public async Task A_post_both_rankings_like_comes_first()
    {
        await PublishCorpusAsync();

        var page = await SearchAsync("acme", "river flood");

        page.Mode.ShouldBe(SearchModes.Hybrid);
        page.Items[0].PublicId.ShouldBe("dam"); // words (river, flood) and meaning agree
        page.Items.Select(h => h.PublicId).ShouldNotContain("bank");
        page.Items[0].Title.ShouldNotBeEmpty();
    }

    [Fact]
    public async Task Related_posts_are_found_by_meaning_and_can_be_asked_by_words_alone()
    {
        await PublishCorpusAsync();

        // Says nothing of the river, the storm or the villages, but is about the same thing.
        await PublishAsync("acme", "forecast", Post("forecast", 5, "en", "Forecasters expect a downpour", "Rainfall will continue all week."));

        var hybrid = (await For("acme").Related.Handle(new RelatedPostsQuery("river", Take: 5), Ct)).Value;
        var text = (await For("acme").Related.Handle(new RelatedPostsQuery("river", Take: 5, Mode: SearchModes.Bm25), Ct)).Value;

        hybrid.Select(h => h.PublicId).ShouldBe(["dam", "forecast"], ignoreOrder: true);
        hybrid.Select(h => h.PublicId).ShouldNotContain("river");
        text.Select(h => h.PublicId).ShouldNotContain("forecast");
    }

    [Fact]
    public async Task Similar_text_gives_capped_passages_and_posts_of_the_drafts_language()
    {
        var paragraphs = string.Concat(Enumerable.Range(1, 12).Select(i =>
            $"Paragraph {i}: the river rose again and the villages were evacuated, the storm kept the rescue teams busy near the dam. "));
        await PublishAsync("acme", "river", Post("river", 1, "en", "The river overflowed", paragraphs));
        await PublishAsync("acme", "dam", Post("dam", 2, "en", "The new dam", "The dam holds back the river and protects the villages from a flood."));
        await PublishAsync("acme", "bank", Post("bank", 3, "en", "Bank raises rates", "Prices keep rising and the market expects another rise."));
        await PublishAsync("acme", "river-ar", Post("river-ar", 4, "ar", "فيضان النهر", "فيضان النهر يغمر القرى بعد عاصفة وأمطار."));

        var result = (await For("acme").Similar.Handle(new SimilarTextQuery(
            "Our draft says the river is flooding and the villages are in danger after the storm.",
            MaxPassages: 3, MaxPosts: 2, MaxPassageChars: 200, MaxTotalChars: 500), Ct)).Value;

        result.Mode.ShouldBe(SearchModes.Hybrid);
        result.Culture.ShouldBe("en");
        result.Passages.Count.ShouldBeInRange(1, 3);
        result.Passages.ShouldAllBe(p => p.Text.Length <= 200);
        result.Passages.Sum(p => p.Text.Length).ShouldBeLessThanOrEqualTo(500);
        result.Passages.GroupBy(p => p.PublicId).ShouldAllBe(g => g.Count() <= SimilarTextHandler.PerPost);
        result.Passages.ShouldAllBe(p => p.Culture == "en" && p.PublicId != "bank");
        result.Passages.ShouldContain(p => p.Ordinal != null);
        result.Posts.Count.ShouldBeLessThanOrEqualTo(2);
        result.Posts.ShouldAllBe(p => p.Culture == "en" && p.PublicId != "bank" && p.PublicId != "river-ar");

        var without = (await For("acme").Similar.Handle(new SimilarTextQuery(
            "Our draft says the river is flooding and the villages are in danger after the storm.", ExcludePublicId: "river"), Ct)).Value;
        without.Posts.ShouldNotContain(p => p.PublicId == "river");
        without.Passages.ShouldNotContain(p => p.PublicId == "river");

        var arabic = (await For("acme").Similar.Handle(new SimilarTextQuery("مسودتنا تقول إن النهر يفيض والقرى في خطر بعد العاصفة"), Ct)).Value;
        arabic.Culture.ShouldBe("ar");
        arabic.Posts.Select(p => p.PublicId).ShouldBe(["river-ar"]);
    }

    [Fact]
    public async Task Similar_text_validates_its_input_and_answers_by_words_when_asked()
    {
        await PublishCorpusAsync();
        var handler = For("acme").Similar;

        (await handler.Handle(new SimilarTextQuery("short"), Ct)).Status.ShouldBe(ResultStatus.Invalid);
        (await handler.Handle(new SimilarTextQuery(new string('x', 4001)), Ct)).Status.ShouldBe(ResultStatus.Invalid);
        (await handler.Handle(new SimilarTextQuery("The river flooded the villages again", MaxPassages: 11), Ct)).Status.ShouldBe(ResultStatus.Invalid);
        (await handler.Handle(new SimilarTextQuery("The river flooded the villages again", MaxPassageChars: 50), Ct)).Status.ShouldBe(ResultStatus.Invalid);

        var words = (await handler.Handle(new SimilarTextQuery("The river flooded the villages again", Mode: SearchModes.Bm25), Ct)).Value;
        words.Mode.ShouldBe(SearchModes.Bm25);
        words.Passages.ShouldNotBeEmpty(); // the best fragment of each post
        words.Passages.ShouldAllBe(p => p.Ordinal == null);
    }

    [Fact]
    public async Task Another_tenant_never_sees_the_vectors()
    {
        await PublishCorpusAsync("acme");
        await PublishAsync("globex", "cruise", Post("cruise", 1, "en", "River cruise tickets", "Tickets for the boat trip are cheaper this season."));

        // The same meaning, asked in the other tenant: only its own post can answer, whatever the vectors say.
        var page = await SearchAsync("globex", "heavy rainfall");
        page.Items.Select(h => h.PublicId).ShouldNotContain("river");
        page.Items.Select(h => h.PublicId).ShouldNotContain("dam");
        var similar = (await For("globex").Similar.Handle(new SimilarTextQuery("The river overflowed after the storm and the villages were evacuated"), Ct)).Value;
        similar.Posts.ShouldAllBe(p => p.PublicId == "cruise");
        similar.Passages.ShouldAllBe(p => p.PublicId == "cruise");

        // And in the index itself: a vector search of globex's alias holds only globex's documents.
        var alias = Fixtures.Index("globex", _prefix).Alias;
        var vector = FakeOllama.Embed("concept-5", "river storm villages evacuated");
        using var answer = await _index.SearchAsync(alias, SearchQuery.Nearest(vector, "concept-5", 50), Ct);
        answer!.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray()
            .ShouldAllBe(h => h.GetProperty("_source").GetProperty("publicId").GetString() == "cruise");
        (await For("acme").Related.Handle(new RelatedPostsQuery("cruise"), Ct)).Status.ShouldBe(ResultStatus.NotFound);
    }

    [Fact]
    public async Task The_model_being_down_changes_nothing_but_the_vectors()
    {
        _ollama.Down = true;
        await PublishCorpusAsync(); // indexed without vectors: the index was made without them too
        var status = (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value;

        status.Mode.ShouldBe(SearchModes.Bm25);
        status.RebuildNeeded.ShouldBeTrue();
        status.EmbedderError.ShouldNotBeNull();
        (await SearchAsync("acme", "river")).Items.ShouldNotBeEmpty();
        (await SearchAsync("acme", "river")).Mode.ShouldBe(SearchModes.Bm25);

        // The model comes back: the next rebuild adds what was missed, and searches become hybrid.
        _ollama.Down = false;
        await RebuildAsync("acme");
        (await SearchAsync("acme", "heavy rainfall")).Mode.ShouldBe(SearchModes.Hybrid);
        (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value.RebuildNeeded.ShouldBeFalse();

        // Down again while a post changes: it is indexed without its vector, and searches by words still find it.
        _ollama.Down = true;
        await PublishAsync("acme", "storm", Post("storm", 5, "en", "Storm warning issued", "Authorities warn of a coming storm."));
        _ollama.Down = false;
        (await SearchAsync("acme", "storm warning", SearchModes.Bm25)).Items.ShouldContain(h => h.PublicId == "storm");
    }

    [Fact]
    public async Task An_index_made_without_vectors_keeps_working_when_an_embedder_is_added()
    {
        // The state of every tenant that indexed before this version: BM25 only, whatever is configured now.
        _embedder = new Embedder(null, Options.Create(new SearchOptions()), TimeProvider.System, NullLoggerFactory.Instance);
        await PublishCorpusAsync();
        _embedder = null;
        _support = null;

        await PublishAsync("acme", "extra", Post("extra", 9, "en", "Another flood story", "The flood returned."));
        var page = await SearchAsync("acme", "flood");
        var status = (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value;

        page.Mode.ShouldBe(SearchModes.Bm25);
        page.Items.ShouldNotBeEmpty();
        status.IndexModel.ShouldBeNull();
        status.RebuildNeeded.ShouldBeTrue();
        status.Vectors.ShouldBe(0);
        (await For("acme").Related.Handle(new RelatedPostsQuery("river"), Ct)).IsSuccess.ShouldBeTrue();
        (await For("acme").Similar.Handle(new SimilarTextQuery("The river flooded the villages again"), Ct)).Value.Mode.ShouldBe(SearchModes.Bm25);
    }

    [Fact]
    public async Task Swapping_the_embedding_model_rebuilds_behind_the_alias_with_no_downtime()
    {
        await PublishCorpusAsync();
        var before = (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value;
        before.IndexModel.ShouldBe("concept-5");
        before.Vectors.ShouldBe(4);
        before.Passages.ShouldBeGreaterThan(0);

        // The model is changed in the settings (another model, another size) and the module restarts.
        _options.Embeddings.Model = "concept-9";
        _embedder = NewEmbedder("concept-9");
        _support = null;
        var status = (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value;
        status.RebuildNeeded.ShouldBeTrue();
        status.Mode.ShouldBe(SearchModes.Bm25); // the old vectors are no longer compared
        (await SearchAsync("acme", "river")).Items.ShouldNotBeEmpty();

        // The rebuild, step by step. Between the steps searches never fail or come back empty, and what the events say
        // meanwhile (a new post, a post taken down) ends up in the new index too.
        var scope = For("acme");
        string? cursor = null;
        var steps = 0;
        do
        {
            var step = (await scope.Reindex.Handle(new ReindexCommand(cursor), Ct)).Value;
            cursor = step.Cursor;
            (await SearchAsync("acme", "river")).Items.ShouldNotBeEmpty("a search during the rebuild found nothing");
            (await SearchAsync("acme", "flood", culture: "en")).Items.ShouldNotBeEmpty();
            if (steps == 0)
            {
                (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value.Rebuilding.ShouldBeTrue();
                await PublishAsync("acme", "late", Post("late", 7, "en", "Late flood report", "Another flood hit the river villages."));
                await PublishAsync("acme", "bank");
            }
            (++steps).ShouldBeLessThan(20);
        }
        while (cursor is not null);

        var after = (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value;
        after.IndexModel.ShouldBe("concept-9");
        after.IndexDimensions.ShouldBe(12);
        after.Generation.ShouldBe(before.Generation + 1);
        after.Rebuilding.ShouldBeFalse();
        after.RebuildNeeded.ShouldBeFalse();
        after.Mode.ShouldBe(SearchModes.Hybrid);
        after.Documents.ShouldBe(4); // river, dam, final, late; bank was taken down meanwhile
        after.Vectors.ShouldBe(4);
        (await SearchAsync("acme", "late flood report", SearchModes.Bm25)).Items.ShouldContain(h => h.PublicId == "late");
        (await SearchAsync("acme", "bank rates", SearchModes.Bm25)).Items.ShouldBeEmpty();
        (await SearchAsync("acme", "heavy rainfall")).Mode.ShouldBe(SearchModes.Hybrid);

        // The generation just replaced stays for a rollback; the alias is the new one.
        var alias = Fixtures.Index("acme", _prefix).Alias;
        using var http = new HttpClient();
        var cat = await http.GetStringAsync($"{TestCluster.Url}/_cat/indices/{alias}-v*?h=index&format=json", Ct);
        JsonNode.Parse(cat)!.AsArray().Select(i => (string)i!["index"]!).Order().ToList()
            .ShouldBe([$"{alias}-v{before.Generation}", $"{alias}-v{after.Generation}"]);
    }

    [Fact]
    public async Task A_rebuild_without_a_model_that_answers_does_not_start()
    {
        await PublishCorpusAsync();
        await SearchAsync("acme", "river"); // the embedder has answered once: its last answer must not be taken for now's
        _ollama.Down = true;

        var started = await For("acme").Reindex.Handle(new ReindexCommand(), Ct);

        started.Status.ShouldBe(ResultStatus.Unavailable);
        (await For("acme").Status.Handle(new SearchStatusQuery(), Ct)).Value.Rebuilding.ShouldBeFalse();
        _ollama.Down = false;
    }

    private async Task RebuildAsync(string tenant)
    {
        string? cursor = null;
        var steps = 0;
        do
        {
            cursor = (await For(tenant).Reindex.Handle(new ReindexCommand(cursor), Ct)).Value.Cursor;
            (++steps).ShouldBeLessThan(20);
        }
        while (cursor is not null);
    }
}
