using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>The disposable OpenSearch these tests write to (SEARCH_TEST_OPENSEARCH).</summary>
public static class TestCluster
{
    public static string Url
    {
        get
        {
            var url = Environment.GetEnvironmentVariable("SEARCH_TEST_OPENSEARCH");
            Assert.SkipWhen(string.IsNullOrWhiteSpace(url), "Set SEARCH_TEST_OPENSEARCH to a disposable OpenSearch.");
            return url!.TrimEnd('/');
        }
    }

    public static async Task DeleteAsync(string prefix)
    {
        using var http = new HttpClient();
        using var list = JsonDocument.Parse(await http.GetStringAsync($"{Url}/_cat/indices/{prefix}-*?format=json"));
        foreach (var index in list.RootElement.EnumerateArray())
            (await http.DeleteAsync($"{Url}/{index.GetProperty("index").GetString()}")).EnsureSuccessStatusCode();
    }
}

/// <summary>
/// Content's anonymous published side on a local port: posts per tenant (the X-Tenant header) and per language, the
/// list, and Content's own 404.
/// </summary>
public sealed class FakeContent : IDisposable
{
    private readonly HttpListener _listener = new();

    /// <summary>(tenant, publicId) to the post's languages; the first is its own.</summary>
    public ConcurrentDictionary<(string Tenant, string PublicId), PublishedPost[]> Posts { get; } = new();

    public string Url { get; }

    public FakeContent()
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

    private async Task ServeAsync()
    {
        while (_listener.IsListening)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch (Exception e) when (e is HttpListenerException or ObjectDisposedException) { return; }

            var (status, body) = Answer(context.Request);
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            await context.Response.OutputStream.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(body, JsonSerializerOptions.Web));
            context.Response.Close();
        }
    }

    private (int, object) Answer(HttpListenerRequest request)
    {
        var tenant = request.Headers["X-Tenant"] ?? "";
        // api/content/public[/{publicId}]
        var parts = request.Url!.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 3)
        {
            var ids = Posts.Keys.Where(k => k.Tenant == tenant).Select(k => k.PublicId).Order(StringComparer.Ordinal).ToList();
            var page = int.Parse(request.QueryString["page"]!);
            var size = int.Parse(request.QueryString["pageSize"]!);
            return (200, new { total = ids.Count, items = ids.Skip((page - 1) * size).Take(size).Select(id => new { publicId = id }) });
        }
        if (Posts.TryGetValue((tenant, parts[3]), out var languages))
        {
            var culture = request.QueryString["culture"];
            return (200, languages.FirstOrDefault(p => p.Language == culture) ?? languages[0]);
        }
        return (404, new { title = "Not found", detail = "Published Post not found." });
    }

    public void Dispose() => _listener.Close();
}
