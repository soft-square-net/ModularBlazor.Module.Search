using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

/// <inheritdoc cref="IEmbedder"/>
/// <param name="generator">The model behind it; null when no embedding endpoint is configured.</param>
public sealed class Embedder(IEmbeddingGenerator<string, Embedding<float>>? generator, IOptions<SearchOptions> options, TimeProvider clock,
    ILoggerFactory loggers) : IEmbedder
{
    private readonly ILogger _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Search.UseCases.Embedding");
    private readonly PriorityGate _gate = new();
    private readonly object _state = new();
    private EmbeddingSpec? _spec;
    private int _pauseMs;
    private long _lastInteractive;
    private string? _lastError;

    private EmbeddingOptions Settings => options.Value.Embeddings;

    public bool Enabled => generator is not null && Settings.Enabled;

    public string? Model => Enabled ? Settings.Model : null;

    public string? LastError
    {
        get
        {
            lock (_state) return _lastError;
        }
    }

    /// <summary>The pause before the next background call (for tests and the status page).</summary>
    public int BackgroundPauseMs
    {
        get
        {
            lock (_state) return Math.Max(_pauseMs, Settings.BackgroundPauseMs);
        }
    }

    public async Task<EmbeddingSpec?> SpecAsync(CancellationToken ct, bool fresh = false)
    {
        if (!Enabled) return null;
        lock (_state)
            if (_spec is not null && !fresh) return _spec;
        var probe = await EmbedDocumentsAsync(["dimension probe"], ct);
        if (probe is not { Count: 1 } || probe[0].Length == 0) return null;
        var spec = new EmbeddingSpec(Settings.Model, probe[0].Length);
        lock (_state) _spec = spec;
        return spec;
    }

    public async Task<float[]?> EmbedQueryAsync(string text, CancellationToken ct)
    {
        if (!Enabled || string.IsNullOrWhiteSpace(text)) return null;
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, Settings.QueryTimeoutSeconds)));
        try
        {
            using var turn = await _gate.EnterAsync(true, limit.Token);
            var vectors = await GenerateAsync([Settings.QueryPrefix + Cut(text)], limit.Token);
            lock (_state) _lastInteractive = clock.GetTimestamp();
            return vectors[0];
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Failed(e);
            return null;
        }
    }

    public async Task<IReadOnlyList<float[]>?> EmbedDocumentsAsync(IReadOnlyList<string> texts, CancellationToken ct)
    {
        if (!Enabled) return null;
        var vectors = new List<float[]>(texts.Count);
        try
        {
            for (var offset = 0; offset < texts.Count; offset += Math.Max(1, Settings.BatchSize))
            {
                var batch = texts.Skip(offset).Take(Math.Max(1, Settings.BatchSize)).Select(t => Settings.DocumentPrefix + Cut(t)).ToList();
                await PoliteAsync(ct);
                using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
                limit.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, Settings.CallTimeoutSeconds)));
                var started = clock.GetTimestamp();
                using (await _gate.EnterAsync(false, limit.Token))
                    vectors.AddRange(await GenerateAsync(batch, limit.Token));
                Measured(clock.GetElapsedTime(started));
            }
            return vectors;
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            Failed(e);
            return null;
        }
    }

    private async Task<IReadOnlyList<float[]>> GenerateAsync(IReadOnlyList<string> inputs, CancellationToken ct)
    {
        var result = await generator!.GenerateAsync(inputs, null, ct);
        if (result.Count != inputs.Count) throw new InvalidOperationException("The model answered with another number of vectors than texts.");
        lock (_state) _lastError = null;
        return [.. result.Select(e => e.Vector.ToArray())];
    }

    /// <summary>The background lane's manners: the standing pause, the backoff, and silence while someone just searched.</summary>
    private async Task PoliteAsync(CancellationToken ct)
    {
        TimeSpan wait;
        lock (_state)
        {
            var sinceQuery = _lastInteractive == 0 ? TimeSpan.MaxValue : clock.GetElapsedTime(_lastInteractive);
            var yield = TimeSpan.FromMilliseconds(Settings.YieldAfterQueryMs) - sinceQuery;
            wait = TimeSpan.FromMilliseconds(Math.Max(_pauseMs, Settings.BackgroundPauseMs));
            if (yield > wait) wait = yield;
        }
        if (_gate.Waiting > 0) wait += TimeSpan.FromMilliseconds(Settings.BackgroundPauseMs); // others are in line: let them go
        if (wait > TimeSpan.Zero) await Task.Delay(wait, clock, ct);
    }

    /// <summary>A slow call means the GPU is busy with someone else's model: back off. A quick one eases the pause again.</summary>
    private void Measured(TimeSpan took)
    {
        lock (_state)
        {
            _pauseMs = took.TotalMilliseconds > Settings.SlowCallMs
                ? Math.Min(Settings.MaxPauseMs, Math.Max(Settings.BackgroundPauseMs, _pauseMs) * 2)
                : _pauseMs / 2 < Settings.BackgroundPauseMs ? 0 : _pauseMs / 2;
        }
    }

    private void Failed(Exception e)
    {
        // The exception type and message only: a message may quote the model's address, never a post's text.
        var error = $"{e.GetType().Name}: {e.Message}";
        lock (_state) _lastError = error.Length <= 300 ? error : error[..300];
        _log.LogWarning("The embedding model did not answer ({Error}); searching and indexing go on without vectors", e.GetType().Name);
    }

    private string Cut(string text)
    {
        var max = Math.Max(100, Settings.MaxInputChars);
        return text.Length <= max ? text : text[..max];
    }
}
