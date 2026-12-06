using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>
/// Ollama's <c>/api/embed</c> on a local port, answering with vectors of <i>meaning</i> that a test can predict: words of
/// the same topic (flood, rain, river; market, prices, bank; match, goal, league; in English and Arabic) land on the same
/// axis, so a text about "heavy rainfall" is close to one about "the river overflowed" although they share no word. Any
/// other word falls into a hash bucket, a little. The model's name sets the size: <c>concept-N</c> has N buckets, so two
/// names are two models, of two sizes.
/// </summary>
public sealed class FakeOllama : IDisposable
{
    private static readonly string[][] Topics =
    [
        ["flood", "floods", "flooding", "river", "rain", "rains", "rainfall", "overflow", "overflowed", "storm", "villages", "evacuated", "dam",
         "فيضان", "نهر", "أمطار", "مطر", "عاصفة", "سد", "القرى", "الأنهار", "المياه"],
        ["market", "markets", "prices", "price", "inflation", "bank", "banks", "stocks", "currency", "rates", "economy",
         "سوق", "أسعار", "بنك", "الاقتصاد", "التضخم", "العملة"],
        ["match", "goal", "goals", "league", "football", "team", "coach", "striker", "final",
         "مباراة", "هدف", "دوري", "كرة", "فريق", "مدرب"]
    ];

    private static readonly Dictionary<string, int> Lexicon = Topics
        .SelectMany((words, topic) => words.Select(w => (w.ToLowerInvariant(), topic))).ToDictionary(t => t.Item1, t => t.topic);

    private readonly HttpListener _listener = new();
    private int _calls;

    public string Url { get; }

    /// <summary>Calls answered.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>While true the server answers 503, as a model that is loading or a GPU that is busy.</summary>
    public volatile bool Down;

    public FakeOllama()
    {
        using (var probe = new TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            Url = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}";
        }
        _listener.Prefixes.Add(Url + "/");
        _listener.Start();
        _ = ServeAsync();
    }

    /// <summary>The vector this fake gives a text, for a model named <c>concept-N</c>.</summary>
    public static float[] Embed(string model, string text)
    {
        var buckets = int.Parse(model["concept-".Length..]);
        var v = new float[Topics.Length + buckets];
        foreach (var word in text.Split([' ', '\n', '.', ',', '!', '?', '؟', '،', ':', ';', '"', '(', ')'], StringSplitOptions.RemoveEmptyEntries))
        {
            var token = word.ToLowerInvariant();
            if (Lexicon.TryGetValue(token, out var topic)) v[topic] += 1;
            else v[Topics.Length + (int)((uint)StringComparer.Ordinal.GetHashCode(token) % buckets)] += 0.15f;
        }
        v[Topics.Length] += 0.001f; // never the zero vector, which has no direction
        var length = MathF.Sqrt(v.Sum(x => x * x));
        return [.. v.Select(x => x / length)];
    }

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }

            if (Down)
            {
                context.Response.StatusCode = 503;
                context.Response.Close();
                continue;
            }
            using var reader = new StreamReader(context.Request.InputStream, Encoding.UTF8);
            using var request = JsonDocument.Parse(await reader.ReadToEndAsync());
            var model = request.RootElement.GetProperty("model").GetString()!;
            var input = request.RootElement.GetProperty("input");
            var texts = input.ValueKind == JsonValueKind.Array ? input.EnumerateArray().Select(i => i.GetString()!).ToList() : [input.GetString()!];
            Interlocked.Increment(ref _calls);
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new
            {
                model,
                embeddings = texts.Select(t => Embed(model, t)),
                total_duration = 1,
                load_duration = 1,
                prompt_eval_count = texts.Count
            }));
            context.Response.Close();
        }
    }

    public void Dispose() => _listener.Close();
}
