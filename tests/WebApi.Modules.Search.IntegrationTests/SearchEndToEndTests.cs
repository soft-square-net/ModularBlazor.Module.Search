using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.Search.Indexing;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;
using soft.square.net.WebApi.Modules.Search.UseCases.Events;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;
using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>From a content event to a search hit, with the real index client, Content client and handlers.</summary>
public sealed class SearchEndToEndTests : IAsyncLifetime
{
    private readonly string _prefix = $"t{Guid.NewGuid():N}"[..13];
    private readonly FakeContent _content = new();
    private readonly ModuleHttp _http = new();
    private SearchOptions? _options;
    private ISearchIndex _index = default!;

    public ValueTask InitializeAsync()
    {
        _options = new SearchOptions { OpenSearchUrl = TestCluster.Url, IndexPrefix = _prefix, ApiBaseUrl = _content.Url, ReindexBatchSize = 1 };
        _index = new OpenSearchClient(_http.Client, new Uri(_options.OpenSearchUrl));
        return default;
    }

    public async ValueTask DisposeAsync()
    {
        if (_options is not null) await TestCluster.DeleteAsync(_prefix);
        _http.Dispose();
        _content.Dispose();
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>What the module's container builds for one tenant's scope.</summary>
    private sealed record Scope(PostIndexer Indexer, SearchPostsHandler Search, RelatedPostsHandler Related, ReindexHandler Reindex);

    private Scope For(string tenant)
    {
        var context = new FixedTenant(tenant);
        var options = Options.Create(_options!);
        var alias = new TenantIndex(context, options);
        var content = new ContentHttp(_http.Client, context, options);
        var tournaments = new TournamentsHttp(_http.Client, context, options);
        var properties = new PropertiesHttp(_http.Client, context, options);
        var embedder = Fixtures.NoEmbedder; // S1 as it was: no embedding endpoint
        var support = new VectorSupport(_index, TimeProvider.System);
        var indexer = new PostIndexer(content, _index, alias, embedder, options, TimeProvider.System, NullLoggerFactory.Instance);
        return new Scope(indexer, new SearchPostsHandler(_index, alias, embedder, support, options, NullLoggerFactory.Instance),
            new RelatedPostsHandler(_index, alias, options, NullLoggerFactory.Instance),
            new ReindexHandler(content, tournaments, new TournamentIndexer(tournaments, indexer, options, TimeProvider.System), properties, new PropertyIndexer(properties, indexer, options, TimeProvider.System), _index, alias, indexer, embedder, support, TimeProvider.System, options));
    }

    /// <summary>Content now serves these languages of the post (none: unpublished), and says so with an event.</summary>
    private async Task PublishAsync(string tenant, string publicId, params PublishedPost[] languages)
    {
        if (languages.Length > 0) _content.Posts[(tenant, publicId)] = languages;
        else _content.Posts.TryRemove((tenant, publicId), out _);
        var envelope = new IntegrationEnvelope(Guid.NewGuid(), "content.post-published.v1", tenant, "post:1",
            DateTimeOffset.UtcNow, "c", "content", JsonSerializer.SerializeToElement(new { publicId }));
        await new PublicationHandler(For(tenant).Indexer).HandleAsync(envelope, Ct);
    }

    private static PublishedPost[] Bilingual(string publicId, int id, string title, string text, string arabicTitle,
        string arabicText, params PublishedConcept[] concepts) =>
    [
        Fixtures.Post(publicId, "en", title, text, id, languages: ["en", "ar"], concepts: concepts),
        Fixtures.Post(publicId, "ar", arabicTitle, arabicText, id, languages: ["en", "ar"], concepts: concepts)
    ];

    private async Task<IReadOnlyList<SearchHit>> FindAsync(string tenant, string text, string? culture = null)
    {
        var result = await For(tenant).Search.Handle(new SearchPostsQuery(text, culture), Ct);
        result.IsSuccess.ShouldBeTrue(string.Join("; ", result.Errors));
        return result.Value.Items;
    }

    private Task PublishRiverAsync(string tenant = "acme") => PublishAsync(tenant, "river", Bilingual("river", 1,
        "The river floods the villages", "Farmers were evacuated after heavy rains.",
        "فيضان النهر يغمر القرى", "أُجلي المزارعون بعد أمطارٍ غزيرة في المدينة."));

    [Fact]
    public async Task A_published_post_is_found_in_both_languages_at_once()
    {
        await PublishRiverAsync();

        // English stemming: "flood" and "village" for "floods" and "villages".
        var english = (await FindAsync("acme", "flood village", "en")).ShouldHaveSingleItem();
        english.Culture.ShouldBe("en");
        english.Title.ShouldContain(r => r.Match && r.Text == "floods");

        // Arabic: no hamza or harakat typed; the article and plural endings do not matter.
        foreach (var words in new[] { "امطار غزيرة", "مزارعين", "مدينة", "نهر" })
            (await FindAsync("acme", words, "ar")).ShouldHaveSingleItem(words).Culture.ShouldBe("ar");

        // All languages: one hit for the post, in the language that matched.
        (await FindAsync("acme", "فيضان")).ShouldHaveSingleItem().Culture.ShouldBe("ar");
        (await FindAsync("acme", "farmers")).ShouldHaveSingleItem().Culture.ShouldBe("en");
        // A typo still finds it.
        (await FindAsync("acme", "farmrs", "en")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Another_tenant_never_sees_it()
    {
        await PublishRiverAsync("acme");

        // Before the other tenant has an index at all.
        (await FindAsync("globex", "river")).ShouldBeEmpty();
        (await For("globex").Related.Handle(new RelatedPostsQuery("river"), Ct)).Status.ShouldBe(ResultStatus.NotFound);

        // And with one of its own, holding a post under the same public id.
        await PublishAsync("globex", "river", Bilingual("river", 1, "River cruise prices", "Tickets are cheaper.",
            "أسعار الرحلات", "التذاكر أرخص."));
        (await FindAsync("globex", "floods farmers")).ShouldBeEmpty();
        (await FindAsync("globex", "فيضان")).ShouldBeEmpty();
        (await FindAsync("globex", "river")).ShouldHaveSingleItem().Title.Select(r => r.Text).ShouldContain(t => t.Contains("cruise"));
        (await FindAsync("acme", "cruise tickets")).ShouldBeEmpty();
        // Ids that only differ in what an index name cannot hold stay apart too.
        (await FindAsync("Acme", "river")).ShouldBeEmpty();

        // Removing it in one tenant leaves the other's.
        await PublishAsync("globex", "river");
        (await FindAsync("globex", "river")).ShouldBeEmpty();
        (await FindAsync("acme", "river")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_translation_or_a_post_taken_down_leaves_the_index()
    {
        await PublishRiverAsync();

        await PublishAsync("acme", "river", Fixtures.Post("river", "en", "The river floods the villages", "Update."));
        (await FindAsync("acme", "فيضان")).ShouldBeEmpty();
        (await FindAsync("acme", "river")).ShouldHaveSingleItem();

        await PublishAsync("acme", "river");
        (await FindAsync("acme", "river")).ShouldBeEmpty();
    }

    [Fact]
    public async Task Related_posts_share_words_or_keywords()
    {
        var water = new PublishedConcept("c-water", [new("en", "Water", null)]);
        await PublishAsync("acme", "river", Bilingual("river", 1, "The river floods the villages", "Heavy rains.",
            "فيضان النهر", "أمطار غزيرة.", water));
        await PublishAsync("acme", "dam", Bilingual("dam", 2, "A new dam opens", "Engineers celebrate.",
            "افتتاح سد جديد", "المهندسون يحتفلون.", water));
        await PublishAsync("acme", "rain", Bilingual("rain", 3, "Rains return", "Heavy rains expected.",
            "عودة الأمطار", "أمطار غزيرة متوقعة."));
        await PublishAsync("acme", "film", Bilingual("film", 4, "Film festival", "Actors arrive.",
            "مهرجان سينمائي", "وصول الممثلين."));

        var result = await For("acme").Related.Handle(new RelatedPostsQuery(PostId: 1, Culture: "en"), Ct);

        var ids = result.Value.Select(h => h.PublicId).ToList();
        ids[0].ShouldBe("dam"); // the shared keyword concept weighs most
        ids.ShouldContain("rain");
        ids.ShouldNotContain("river");
        ids.ShouldNotContain("film");
        result.Value.ShouldAllBe(h => h.Culture == "en");

        var arabic = await For("acme").Related.Handle(new RelatedPostsQuery("river", Culture: "ar"), Ct);
        arabic.Value.Select(h => h.PublicId).ShouldContain("rain");
        arabic.Value.ShouldAllBe(h => h.Culture == "ar");
    }

    [Fact]
    public async Task A_rebuild_indexes_what_is_published_and_removes_the_rest()
    {
        await PublishRiverAsync();
        // Missed events: one post disappeared and two appeared without the module hearing of it.
        _content.Posts.TryRemove(("acme", "river"), out _);
        _content.Posts[("acme", "dam")] = [Fixtures.Post("dam", "en", "A new dam opens", "Engineers celebrate.", 2)];
        _content.Posts[("acme", "film")] = [Fixtures.Post("film", "en", "Film festival", "Actors arrive.", 3)];

        int indexed = 0, removed = 0, steps = 0;
        string? cursor = null;
        await Task.Delay(20, Ct);
        do
        {
            var step = (await For("acme").Reindex.Handle(new ReindexCommand(cursor), Ct)).Value;
            (cursor, indexed, removed) = (step.Cursor, indexed + step.Indexed, removed + step.Removed);
            (++steps).ShouldBeLessThan(20);
        }
        while (cursor is not null);

        // The new index only holds what is published now: the vanished post is just not there (nothing to remove from it).
        (indexed, removed).ShouldBe((2, 0));
        (await FindAsync("acme", "river")).ShouldBeEmpty();
        (await FindAsync("acme", "dam")).ShouldHaveSingleItem();
        (await FindAsync("acme", "festival")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task A_credited_name_finds_the_post_but_is_not_in_its_snippet()
    {
        await PublishAsync("acme", "river", Fixtures.Post("river", "en", "The river floods the villages",
            "Farmers were evacuated after heavy rains.", authors: ["Newsroom"]));

        var byText = (await FindAsync("acme", "farmers", "en")).ShouldHaveSingleItem();
        string.Concat(byText.Snippet.Select(r => r.Text)).ShouldNotContain("Newsroom");
        (await FindAsync("acme", "newsroom", "en")).ShouldHaveSingleItem();
        (await FindAsync("acme", "newsroom")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_index_made_without_credits_gets_the_field_in_place()
    {
        var alias = Fixtures.Index("acme", _prefix).Alias;
        var old = IndexDefinition.Build(alias);
        old["mappings"]!["properties"]!.AsObject().Remove("credits");
        using var http = new HttpClient();
        (await http.PutAsync(new Uri(new Uri(TestCluster.Url), IndexNames.Index(alias, IndexDefinition.MappingVersion)),
            new StringContent(old.ToJsonString(), Encoding.UTF8, "application/json"), Ct)).EnsureSuccessStatusCode();

        await PublishAsync("acme", "river", Fixtures.Post("river", "en", "The river floods the villages", "Update.",
            authors: ["Newsroom"]));

        (await FindAsync("acme", "newsroom", "en")).ShouldHaveSingleItem();
    }

    [Fact]
    public async Task An_answer_that_is_not_Contents_own_removes_nothing()
    {
        // A 404 from something else (here the cluster, which has no such path) is not "unpublished".
        var options = Options.Create(new SearchOptions { ApiBaseUrl = _options!.OpenSearchUrl, IndexPrefix = _prefix });
        var content = new ContentHttp(_http.Client, new FixedTenant("acme"), options);

        await Should.ThrowAsync<ContentUnavailableException>(() => content.GetAsync("river", null, Ct));
    }
}
