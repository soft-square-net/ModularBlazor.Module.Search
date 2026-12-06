using soft.square.net.WebApi.Modules.Search.UseCases;

namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Http;

/// <summary>
/// The HTTP client of the embedding model, owned and disposed by the module (as <see cref="ModuleHttp"/>: no factory
/// timers or static clients that would keep the unloaded module in memory). The call timeouts are the embedder's own
/// (background and search), this one only has to be longer than both.
/// </summary>
public sealed class EmbeddingHttp : IDisposable
{
    private HttpClient? _client;

    public HttpClient Create(Uri endpoint, EmbeddingOptions options) => _client ??= new HttpClient(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(5)
    })
    {
        BaseAddress = endpoint,
        Timeout = TimeSpan.FromSeconds(Math.Max(options.CallTimeoutSeconds, options.QueryTimeoutSeconds) + 10)
    };

    public void Dispose() => _client?.Dispose();
}
