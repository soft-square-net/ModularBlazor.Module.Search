using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace soft.square.net.Search.Indexing;

/// <summary>The few OpenSearch calls the module makes, over plain HTTP and JSON.</summary>
public sealed class OpenSearchClient : ISearchIndex
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly HttpClient _http;
    private readonly Uri _cluster;
    private readonly AuthenticationHeaderValue? _credentials;

    /// <param name="http">The caller owns and disposes it.</param>
    /// <param name="cluster">The cluster's address; a user and password in it become basic authentication.</param>
    public OpenSearchClient(HttpClient http, Uri cluster)
    {
        _http = http;
        if (cluster.UserInfo.Length > 0)
            _credentials = new AuthenticationHeaderValue("Basic",
                Convert.ToBase64String(Encoding.UTF8.GetBytes(Uri.UnescapeDataString(cluster.UserInfo))));
        _cluster = new UriBuilder(cluster) { UserName = "", Password = "", Path = cluster.AbsolutePath.TrimEnd('/') + "/" }.Uri;
    }

    public async Task EnsureAsync(string alias, CancellationToken ct)
    {
        using (var head = await SendAsync(HttpMethod.Head, $"_alias/{alias}", null, ct))
        {
            if (head.IsSuccessStatusCode)
            {
                // Changes nothing when the index already has them.
                using var added = await SendAsync(HttpMethod.Put, $"{alias}/_mapping", Body(IndexDefinition.AddedFields()), ct);
                if (!added.IsSuccessStatusCode) throw await FailureAsync($"Updating the mapping of {alias}", added, ct);
                return;
            }
            if (head.StatusCode != HttpStatusCode.NotFound) throw await FailureAsync($"Reading alias {alias}", head, ct);
        }
        using var put = await SendAsync(HttpMethod.Put, IndexNames.Index(alias, IndexDefinition.MappingVersion),
            Body(IndexDefinition.Build(alias)), ct);
        if (put.IsSuccessStatusCode) return;
        var text = await put.Content.ReadAsStringAsync(ct);
        // Another replica made it first.
        if (put.StatusCode == HttpStatusCode.BadRequest && text.Contains("resource_already_exists_exception", StringComparison.Ordinal)) return;
        throw new SearchUnavailableException($"Creating index {alias}: {(int)put.StatusCode} {Trim(text)}");
    }

    public async Task ReplacePostAsync(string alias, string publicId, IReadOnlyList<SearchDocument> documents, CancellationToken ct)
    {
        if (documents.Any(d => d.PublicId != publicId)) throw new ArgumentException("Every document must be the post's.", nameof(documents));
        if (documents.Count > 0)
        {
            var lines = new StringBuilder();
            foreach (var document in documents)
                lines.Append(new JsonObject { ["index"] = new JsonObject { ["_id"] = document.DocId } }.ToJsonString()).Append('\n')
                    .Append(JsonSerializer.Serialize(document, Json)).Append('\n');
            // require_alias: never let a write make an index of its own, without the mapping, under the alias's name.
            using var bulk = await SendAsync(HttpMethod.Post, $"{alias}/_bulk?refresh=wait_for&require_alias=true",
                new StringContent(lines.ToString(), Encoding.UTF8, "application/x-ndjson"), ct);
            if (!bulk.IsSuccessStatusCode) throw await FailureAsync("Writing", bulk, ct);
            using var result = JsonDocument.Parse(await bulk.Content.ReadAsStringAsync(ct));
            if (result.RootElement.GetProperty("errors").GetBoolean())
                throw new SearchUnavailableException($"Writing {publicId}: {Trim(result.RootElement.GetRawText())}");
        }

        var others = new JsonObject
        {
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["filter"] = new JsonArray(new JsonObject { ["term"] = new JsonObject { ["publicId"] = publicId } }),
                    ["must_not"] = new JsonArray(new JsonObject
                    {
                        ["terms"] = new JsonObject { ["culture"] = new JsonArray(documents.Select(d => (JsonNode)d.Culture).ToArray()) }
                    })
                }
            }
        };
        using var delete = await SendAsync(HttpMethod.Post, $"{alias}/_delete_by_query?conflicts=proceed&refresh=true", Body(others), ct);
        if (!delete.IsSuccessStatusCode && delete.StatusCode != HttpStatusCode.NotFound)
            throw await FailureAsync($"Removing {publicId}", delete, ct);
    }

    public async Task<JsonDocument?> SearchAsync(string alias, JsonObject body, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{alias}/_search", Body(body), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.NotFound && text.Contains("index_not_found_exception", StringComparison.Ordinal))
            return null;
        if (!response.IsSuccessStatusCode) throw new SearchUnavailableException($"Search: {(int)response.StatusCode} {Trim(text)}");
        return JsonDocument.Parse(text);
    }

    public async Task<IReadOnlyList<SearchDocument>> FindPostAsync(string alias, string? publicId, int? postId, CancellationToken ct)
    {
        JsonObject term = publicId is not null ? new() { ["publicId"] = publicId } : new() { ["postId"] = postId ?? 0 };
        var query = new JsonObject
        {
            ["size"] = 50,
            ["query"] = new JsonObject { ["bool"] = new JsonObject { ["filter"] = new JsonArray(new JsonObject { ["term"] = term }) } }
        };
        using var answer = await SearchAsync(alias, query, ct);
        return answer is null
            ? []
            : [.. answer.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray()
                .Select(h => h.GetProperty("_source").Deserialize<SearchDocument>(Json)!)];
    }

    public async Task<IReadOnlyList<string>> StalePostsAsync(string alias, DateTimeOffset before, int take, CancellationToken ct)
    {
        var query = new JsonObject
        {
            ["size"] = take,
            ["_source"] = new JsonArray("publicId"),
            ["collapse"] = new JsonObject { ["field"] = "publicId" },
            ["query"] = new JsonObject
            {
                ["range"] = new JsonObject { ["indexedAt"] = new JsonObject { ["lt"] = before.UtcDateTime.ToString("O") } }
            }
        };
        using var answer = await SearchAsync(alias, query, ct);
        return answer is null
            ? []
            : [.. answer.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray()
                .Select(h => h.GetProperty("_source").GetProperty("publicId").GetString()!)];
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, HttpContent? content, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, new Uri(_cluster, path)) { Content = content };
        request.Headers.Authorization = _credentials;
        try
        {
            return await _http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new SearchUnavailableException("OpenSearch is unreachable.", e);
        }
    }

    private static async Task<SearchUnavailableException> FailureAsync(string what, HttpResponseMessage response, CancellationToken ct) =>
        new($"{what}: {(int)response.StatusCode} {Trim(await response.Content.ReadAsStringAsync(ct))}");

    private static StringContent Body(JsonNode node) => new(node.ToJsonString(), Encoding.UTF8, "application/json");

    private static string Trim(string text) => text.Length <= 500 ? text : text[..500];
}
