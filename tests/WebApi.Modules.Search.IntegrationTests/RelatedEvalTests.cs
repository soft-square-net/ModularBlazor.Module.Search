using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using OllamaSharp;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;
using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>
/// The labeled sample (eval/corpus.json: Arabic and English posts, six topics, written so that posts of one topic share
/// few words) scored with a real embedding model: does "related posts" find the other posts of a post's topic better with
/// hybrid search than with BM25 alone? Skipped unless SEARCH_TEST_OLLAMA names an Ollama with the model
/// (SEARCH_TEST_OLLAMA_MODEL, default bge-m3). Run it with eval/Run-Eval.ps1, which prints the table.
/// </summary>
public sealed class RelatedEvalTests : IAsyncLifetime
{
    private readonly string _prefix = $"e{Guid.NewGuid():N}"[..13];
    private readonly FakeContent _content = new();
    private readonly ModuleHttp _http = new();
    private readonly HttpClient _ollamaHttp = new();

    public ValueTask InitializeAsync() => default;

    public async ValueTask DisposeAsync()
    {
        await TestCluster.DeleteAsync(_prefix);
        _ollamaHttp.Dispose();
        _http.Dispose();
        _content.Dispose();
    }

    private sealed record Sample(string Id, string Topic, string Language, string Title, string Text);

    private static string CorpusPath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, "eval", "corpus.json"))) return Path.Combine(dir.FullName, "eval", "corpus.json");
        throw new FileNotFoundException("eval/corpus.json");
    }

    private static double Cosine(float[] a, float[] b)
    {
        double dot = 0, x = 0, y = 0;
        for (var i = 0; i < a.Length; i++) { dot += a[i] * b[i]; x += a[i] * a[i]; y += b[i] * b[i]; }
        return dot / Math.Sqrt(x * y);
    }

    [Fact]
    public async Task Hybrid_related_posts_beat_bm25_on_the_labeled_sample()
    {
        var ollama = Environment.GetEnvironmentVariable("SEARCH_TEST_OLLAMA");
        Assert.SkipWhen(string.IsNullOrWhiteSpace(ollama), "Set SEARCH_TEST_OLLAMA to an Ollama with the embedding model.");
        var model = Environment.GetEnvironmentVariable("SEARCH_TEST_OLLAMA_MODEL") is { Length: > 0 } m ? m : "bge-m3";
        var ct = TestContext.Current.CancellationToken;

        using var corpus = JsonDocument.Parse(await File.ReadAllTextAsync(CorpusPath(), ct));
        var samples = corpus.RootElement.GetProperty("posts").EnumerateArray().Select(p => new Sample(
            p.GetProperty("id").GetString()!, p.GetProperty("topic").GetString()!, p.GetProperty("language").GetString()!,
            p.GetProperty("title").GetString()!, p.GetProperty("text").GetString()!)).ToList();

        var settings = new SearchOptions
        {
            OpenSearchUrl = TestCluster.Url, IndexPrefix = _prefix, ApiBaseUrl = _content.Url,
            Embeddings = { Endpoint = ollama!, Model = model, BackgroundPauseMs = 1, YieldAfterQueryMs = 0, CallTimeoutSeconds = 120 }
        };
        var options = Options.Create(settings);
        _ollamaHttp.BaseAddress = new Uri(ollama!.TrimEnd('/') + "/");
        _ollamaHttp.Timeout = TimeSpan.FromMinutes(5);
        var embedder = new Embedder(new OllamaApiClient(_ollamaHttp, model), options, TimeProvider.System, NullLoggerFactory.Instance);
        var index = new OpenSearchClient(_http.Client, new Uri(settings.OpenSearchUrl));
        var context = new FixedTenant("eval");
        var alias = new TenantIndex(context, options);
        var indexer = new PostIndexer(new ContentHttp(_http.Client, context, options), index, alias, embedder, options, TimeProvider.System,
            NullLoggerFactory.Instance);
        var support = new VectorSupport(index, TimeProvider.System);
        var related = new RelatedPostsHandler(index, alias, options, NullLoggerFactory.Instance);

        var id = 0;
        foreach (var s in samples)
        {
            _content.Posts[("eval", s.Id)] = [Fixtures.Post(s.Id, s.Language, s.Title, s.Text, ++id, languages: [s.Language], original: s.Language)];
            (await indexer.SyncAsync(s.Id, ct)).ShouldBeTrue();
        }
        await Task.Delay(1500, ct); // the index refreshes

        const int Take = 2; // each post has two relevant ones in its language
        var report = new StringBuilder($"Model {model}, {samples.Count} posts, P@{Take} / MRR / posts with a relevant one first\n\n");
        var score = new Dictionary<string, (double P, double Mrr, int First)>();
        foreach (var mode in new[] { SearchModes.Bm25, SearchModes.Hybrid })
        {
            double p = 0, mrr = 0;
            var first = 0;
            foreach (var s in samples)
            {
                var hits = (await related.Handle(new RelatedPostsQuery(s.Id, Culture: s.Language, Take: 5, Mode: mode), ct)).Value;
                var relevant = hits.Select(h => samples.First(x => x.Id == h.PublicId)).Select(x => x.Topic == s.Topic && x.Language == s.Language).ToList();
                p += relevant.Take(Take).Count(r => r) / (double)Take;
                var rank = relevant.FindIndex(r => r);
                if (rank >= 0) mrr += 1.0 / (rank + 1);
                if (rank == 0) first++;
            }
            score[mode] = (p / samples.Count, mrr / samples.Count, first);
            report.AppendLine($"{mode,-7} P@{Take} {p / samples.Count:0.000}   MRR {mrr / samples.Count:0.000}   first {first}/{samples.Count}");
        }

        // For picking Search:MinVectorScore: the index's kNN score is (1 + cosine) / 2.
        var vectors = (await embedder.EmbedDocumentsAsync([.. samples.Select(s => $"{s.Title}\n{s.Text}")], ct))!;
        var same = new List<double>();
        var other = new List<double>();
        for (var i = 0; i < samples.Count; i++)
            for (var j = i + 1; j < samples.Count; j++)
            {
                if (samples[i].Language != samples[j].Language) continue;
                ((samples[i].Topic == samples[j].Topic) ? same : other).Add((1 + Cosine(vectors[i], vectors[j])) / 2);
            }
        report.AppendLine().AppendLine($"kNN score, same topic:      min {same.Min():0.000}  mean {same.Average():0.000}");
        report.AppendLine($"kNN score, different topic: max {other.Max():0.000}  mean {other.Average():0.000}");
        report.AppendLine($"Suggested Search:MinVectorScore: {(same.Min() + other.Max()) / 2:0.00} (between the two)");

        var output = Environment.GetEnvironmentVariable("SEARCH_EVAL_OUT");
        if (!string.IsNullOrWhiteSpace(output)) await File.WriteAllTextAsync(output, report.ToString(), ct);

        score[SearchModes.Hybrid].P.ShouldBeGreaterThan(score[SearchModes.Bm25].P, report.ToString());
        _ = support;
    }
}
