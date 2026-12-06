using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Embedding;

public sealed class EmbedderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>A model that answers each text with a 3-number vector, after a gate the test opens, and notes what it was asked.</summary>
    private sealed class FakeModel : IEmbeddingGenerator<string, Embedding<float>>
    {
        public List<string> Asked { get; } = [];
        public Func<IReadOnlyList<string>, CancellationToken, Task>? Before { get; set; }
        public Exception? Fails { get; set; }

        public async Task<GeneratedEmbeddings<Embedding<float>>> GenerateAsync(IEnumerable<string> values, EmbeddingGenerationOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var inputs = values.ToList();
            lock (Asked) Asked.AddRange(inputs);
            if (Before is not null) await Before(inputs, cancellationToken);
            if (Fails is not null) throw Fails;
            cancellationToken.ThrowIfCancellationRequested();
            return new GeneratedEmbeddings<Embedding<float>>(inputs.Select(t => new Embedding<float>(new float[] { t.Length, 1, 0 })));
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }
    }

    private static Embedder Make(FakeModel? model, Action<EmbeddingOptions>? configure = null)
    {
        var options = new SearchOptions { Embeddings = { Endpoint = "http://x", Model = "m", BackgroundPauseMs = 1, YieldAfterQueryMs = 0, SlowCallMs = 20 } };
        configure?.Invoke(options.Embeddings);
        return new Embedder(model, Options.Create(options), TimeProvider.System, NullLoggerFactory.Instance);
    }

    [Fact]
    public async Task Without_an_endpoint_there_is_no_embedder_and_nothing_is_called()
    {
        var embedder = new Embedder(new FakeModel(), Options.Create(new SearchOptions()), TimeProvider.System, NullLoggerFactory.Instance);

        embedder.Enabled.ShouldBeFalse();
        (await embedder.SpecAsync(Ct)).ShouldBeNull();
        (await embedder.EmbedQueryAsync("hello", Ct)).ShouldBeNull();
        (await embedder.EmbedDocumentsAsync(["a"], Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task The_size_of_the_vectors_is_found_once_by_a_probe()
    {
        var model = new FakeModel();
        var embedder = Make(model);

        (await embedder.SpecAsync(Ct)).ShouldBe(new EmbeddingSpec("m", 3));
        await embedder.SpecAsync(Ct);

        model.Asked.Count.ShouldBe(1);
    }

    [Fact]
    public async Task Texts_get_their_prefix_and_are_cut_and_sent_in_batches()
    {
        var model = new FakeModel();
        var embedder = Make(model, o => { o.DocumentPrefix = "passage: "; o.QueryPrefix = "query: "; o.BatchSize = 2; o.MaxInputChars = 100; });

        var vectors = await embedder.EmbedDocumentsAsync(["a", "b", "c", new string('z', 500)], Ct);
        await embedder.EmbedQueryAsync("q", Ct);

        vectors!.Count.ShouldBe(4);
        model.Asked.Take(2).ShouldBe(["passage: a", "passage: b"]);
        model.Asked[3].Length.ShouldBe("passage: ".Length + 100);
        model.Asked[^1].ShouldBe("query: q");
    }

    [Fact]
    public async Task A_model_that_fails_gives_null_and_a_message_without_the_text()
    {
        var embedder = Make(new FakeModel { Fails = new HttpRequestException("connection refused") });

        (await embedder.EmbedQueryAsync("secret draft text", Ct)).ShouldBeNull();
        (await embedder.EmbedDocumentsAsync(["secret draft text"], Ct)).ShouldBeNull();

        embedder.LastError.ShouldContain("connection refused");
        embedder.LastError.ShouldNotContain("secret");
    }

    [Fact]
    public async Task A_query_that_takes_too_long_gives_up_and_the_caller_goes_on_without_vectors()
    {
        var embedder = Make(new FakeModel { Before = (_, token) => Task.Delay(TimeSpan.FromSeconds(30), token) }, o => o.QueryTimeoutSeconds = 1);

        (await embedder.EmbedQueryAsync("hello", Ct)).ShouldBeNull();
    }

    [Fact]
    public async Task Cancelling_is_not_a_failure()
    {
        var embedder = Make(new FakeModel());
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => embedder.EmbedQueryAsync("hello", cancelled.Token));
    }

    [Fact]
    public async Task A_search_goes_before_indexing_that_is_waiting()
    {
        var opened = new TaskCompletionSource();
        var started = new TaskCompletionSource();
        var model = new FakeModel
        {
            Before = async (inputs, _) =>
            {
                if (inputs[0] == "first") { started.TrySetResult(); await opened.Task; }
            }
        };
        var embedder = Make(model);

        var first = embedder.EmbedDocumentsAsync(["first"], Ct);
        await started.Task;
        var indexing = embedder.EmbedDocumentsAsync(["indexing"], Ct);
        await Task.Delay(100, Ct); // indexing is in line
        var search = embedder.EmbedQueryAsync("search", Ct);
        await Task.Delay(100, Ct);
        opened.SetResult();
        await Task.WhenAll(first, indexing, search);

        model.Asked.ShouldBe(["first", "search", "indexing"]);
    }

    [Fact]
    public async Task Slow_calls_lengthen_the_pause_and_quick_ones_shorten_it_again()
    {
        var slow = true;
        var embedder = Make(new FakeModel { Before = (_, token) => slow ? Task.Delay(60, token) : Task.CompletedTask },
            o => { o.SlowCallMs = 20; o.BackgroundPauseMs = 5; o.MaxPauseMs = 40; });

        await embedder.EmbedDocumentsAsync(["a"], Ct);
        var after1 = embedder.BackgroundPauseMs;
        await embedder.EmbedDocumentsAsync(["a"], Ct);
        await embedder.EmbedDocumentsAsync(["a"], Ct);
        await embedder.EmbedDocumentsAsync(["a"], Ct);
        var capped = embedder.BackgroundPauseMs;
        slow = false;
        for (var i = 0; i < 6; i++) await embedder.EmbedDocumentsAsync(["a"], Ct);

        after1.ShouldBeGreaterThan(5);
        capped.ShouldBe(40);
        embedder.BackgroundPauseMs.ShouldBe(5);
    }
}
