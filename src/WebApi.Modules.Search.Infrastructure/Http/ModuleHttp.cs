namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Http;

/// <summary>
/// The module's one HTTP client, owned and disposed by the module. Not <c>IHttpClientFactory</c>: its handler timers
/// keep an unloaded module in memory for minutes. Redirects are not followed and no cookies are kept; connections are
/// renewed so DNS changes are seen.
/// </summary>
public sealed class ModuleHttp : IDisposable
{
    public HttpClient Client { get; } = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        ConnectTimeout = TimeSpan.FromSeconds(5)
    })
    {
        Timeout = TimeSpan.FromSeconds(20)
    };

    public void Dispose() => Client.Dispose();
}
