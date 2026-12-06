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

    public async Task<IndexState> EnsureAsync(string alias, EmbeddingSpec? vectors, CancellationToken ct)
    {
        if (await StateAsync(alias, ct) is { } existing)
        {
            // Changes nothing when the index already has them.
            using var added = await SendAsync(HttpMethod.Put, $"{alias}/_mapping", Body(IndexDefinition.AddedFields()), ct);
            if (!added.IsSuccessStatusCode) throw await FailureAsync($"Updating the mapping of {alias}", added, ct);
            return existing;
        }
        var generation = IndexDefinition.MappingVersion;
        await CreateAsync(alias, generation, alias, vectors, ct);
        // Another replica may have made it first, with the vectors it knew of: what is there is what counts.
        return await StateAsync(alias, ct) ?? throw new SearchUnavailableException($"Index {alias} was not created.");
    }

    public async Task<IndexState?> StateAsync(string alias, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"{alias}/_mapping", null, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        if (!response.IsSuccessStatusCode) throw new SearchUnavailableException($"Reading {alias}: {(int)response.StatusCode} {Trim(text)}");
        using var document = JsonDocument.Parse(text);
        var index = document.RootElement.EnumerateObject().FirstOrDefault();
        if (index.Value.ValueKind != JsonValueKind.Object) return null;
        var baseAlias = alias.EndsWith("-next", StringComparison.Ordinal) ? alias[..^5] : alias;
        EmbeddingSpec? vectors = null;
        if (index.Value.TryGetProperty("mappings", out var mappings) && mappings.TryGetProperty("_meta", out var meta)
            && meta.TryGetProperty("embedding", out var embedding)
            && embedding.TryGetProperty("model", out var model) && embedding.TryGetProperty("dimensions", out var dimensions))
            vectors = new EmbeddingSpec(model.GetString()!, dimensions.GetInt32());
        return new IndexState(index.Name, IndexNames.Generation(baseAlias, index.Name) ?? 1, vectors);
    }

    public async Task<IReadOnlyList<EmbeddingSpec>> VectorModelsAsync(string alias, WriteTarget target, CancellationToken ct) =>
        [.. (await TargetsAsync(alias, target, ct)).Select(t => t.State.Vectors).OfType<EmbeddingSpec>()];

    public async Task ReplacePostAsync(string alias, string publicId, IReadOnlyList<SearchDocument> documents, WriteTarget target, CancellationToken ct)
    {
        if (documents.Any(d => d.PublicId != publicId)) throw new ArgumentException("Every document must be the post's.", nameof(documents));
        var targets = await TargetsAsync(alias, target, ct);
        if (targets.Count == 0)
        {
            if (documents.Count == 0) return; // nothing there to remove it from
            throw new SearchUnavailableException($"Index {alias} does not exist.");
        }
        foreach (var (name, state) in targets)
        {
            var fitted = IndexDocuments.Fit(documents, state.Vectors);
            if (fitted.Count > 0)
            {
                var lines = new StringBuilder();
                foreach (var document in fitted)
                    lines.Append(new JsonObject { ["index"] = new JsonObject { ["_id"] = document.DocId } }.ToJsonString()).Append('\n')
                        .Append(JsonSerializer.Serialize(document, Json)).Append('\n');
                // require_alias: never let a write make an index of its own, without the mapping, under the alias's name.
                using var bulk = await SendAsync(HttpMethod.Post, $"{name}/_bulk?refresh=wait_for&require_alias=true",
                    new StringContent(lines.ToString(), Encoding.UTF8, "application/x-ndjson"), ct);
                if (!bulk.IsSuccessStatusCode) throw await FailureAsync("Writing", bulk, ct);
                using var result = JsonDocument.Parse(await bulk.Content.ReadAsStringAsync(ct));
                if (result.RootElement.GetProperty("errors").GetBoolean())
                    throw new SearchUnavailableException($"Writing {publicId}: {Trim(result.RootElement.GetRawText())}");
            }

            // Whatever else the post has: another language it no longer has, passages the text no longer makes.
            var others = new JsonObject
            {
                ["query"] = new JsonObject
                {
                    ["bool"] = new JsonObject
                    {
                        ["filter"] = new JsonArray(new JsonObject { ["term"] = new JsonObject { ["publicId"] = publicId } }),
                        ["must_not"] = new JsonArray(new JsonObject
                        {
                            ["ids"] = new JsonObject { ["values"] = new JsonArray(fitted.Select(d => (JsonNode)d.DocId).ToArray()) }
                        })
                    }
                }
            };
            using var delete = await SendAsync(HttpMethod.Post, $"{name}/_delete_by_query?conflicts=proceed&refresh=true", Body(others), ct);
            if (!delete.IsSuccessStatusCode && delete.StatusCode != HttpStatusCode.NotFound)
                throw await FailureAsync($"Removing {publicId}", delete, ct);
        }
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

    public async Task<IReadOnlyList<SearchDocument>> FindPostAsync(string alias, string? publicId, int? postId, bool withVectors, CancellationToken ct)
    {
        JsonObject term = publicId is not null ? new() { ["publicId"] = publicId } : new() { ["postId"] = postId ?? 0 };
        var query = new JsonObject
        {
            ["size"] = 50,
            ["_source"] = withVectors ? new JsonObject() : new JsonObject { ["excludes"] = new JsonArray("embedding") },
            ["query"] = new JsonObject
            {
                ["bool"] = new JsonObject
                {
                    ["filter"] = new JsonArray(new JsonObject { ["term"] = term }),
                    ["must_not"] = new JsonArray(new JsonObject { ["term"] = new JsonObject { ["docType"] = SearchDocument.Passage } })
                }
            }
        };
        using var answer = await SearchAsync(alias, query, ct);
        return answer is null
            ? []
            : [.. answer.RootElement.GetProperty("hits").GetProperty("hits").EnumerateArray()
                .Select(h => h.GetProperty("_source").Deserialize<SearchDocument>(Json)!)];
    }

    public async Task<long> CountAsync(string alias, JsonObject query, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Post, $"{alias}/_count", Body(query), ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return 0;
        if (!response.IsSuccessStatusCode) throw new SearchUnavailableException($"Count: {(int)response.StatusCode} {Trim(text)}");
        using var document = JsonDocument.Parse(text);
        return document.RootElement.GetProperty("count").GetInt64();
    }

    public async Task<IndexState> BeginRebuildAsync(string alias, EmbeddingSpec? vectors, CancellationToken ct)
    {
        var next = IndexNames.Next(alias);
        // An abandoned rebuild's index goes first.
        foreach (var index in await HoldersAsync(next, ct)) await DeleteIndexAsync(index, ct);
        var latest = (await GenerationsAsync(alias, ct)).DefaultIfEmpty(0).Max();
        var generation = Math.Max(IndexDefinition.MappingVersion, latest + 1);
        await CreateAsync(alias, generation, next, vectors, ct);
        return await StateAsync(next, ct) ?? throw new SearchUnavailableException($"Index {next} was not created.");
    }

    public async Task<IndexState> FinishRebuildAsync(string alias, CancellationToken ct)
    {
        var next = IndexNames.Next(alias);
        var fresh = await StateAsync(next, ct) ?? throw new InvalidOperationException("No rebuild is running.");
        using (var refresh = await SendAsync(HttpMethod.Post, $"{fresh.Index}/_refresh", null, ct))
            if (!refresh.IsSuccessStatusCode) throw await FailureAsync($"Refreshing {fresh.Index}", refresh, ct);

        var replaced = await HoldersAsync(alias, ct);
        var actions = new JsonArray();
        foreach (var index in replaced)
            actions.Add(new JsonObject { ["remove"] = new JsonObject { ["index"] = index, ["alias"] = alias } });
        actions.Add(new JsonObject { ["add"] = new JsonObject { ["index"] = fresh.Index, ["alias"] = alias } });
        actions.Add(new JsonObject { ["remove"] = new JsonObject { ["index"] = fresh.Index, ["alias"] = next } });
        // One call: a search sees the old index or the new one, never neither and never both.
        using var swap = await SendAsync(HttpMethod.Post, "_aliases", Body(new JsonObject { ["actions"] = actions }), ct);
        if (!swap.IsSuccessStatusCode) throw await FailureAsync($"Moving alias {alias}", swap, ct);

        // The generation just replaced stays to roll back to; the ones before it go.
        var keep = replaced.Select(i => IndexNames.Generation(alias, i)).OfType<int>().DefaultIfEmpty(fresh.Generation).Min();
        foreach (var index in await IndicesAsync(alias, ct))
            if (IndexNames.Generation(alias, index) is { } generation && generation < keep)
                await DeleteIndexAsync(index, ct);
        return new IndexState(fresh.Index, fresh.Generation, fresh.Vectors);
    }

    private async Task CreateAsync(string alias, int generation, string aliasToAttach, EmbeddingSpec? vectors, CancellationToken ct)
    {
        using var put = await SendAsync(HttpMethod.Put, IndexNames.Index(alias, generation),
            Body(IndexDefinition.Build(aliasToAttach, vectors)), ct);
        if (put.IsSuccessStatusCode) return;
        var text = await put.Content.ReadAsStringAsync(ct);
        // Another replica made it first.
        if (put.StatusCode == HttpStatusCode.BadRequest && text.Contains("resource_already_exists_exception", StringComparison.Ordinal)) return;
        throw new SearchUnavailableException($"Creating index {alias}: {(int)put.StatusCode} {Trim(text)}");
    }

    /// <summary>The indices an alias points at; none when it does not exist.</summary>
    private async Task<IReadOnlyList<string>> HoldersAsync(string alias, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"_alias/{alias}", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        if (!response.IsSuccessStatusCode) throw await FailureAsync($"Reading alias {alias}", response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return [.. document.RootElement.EnumerateObject().Select(p => p.Name)];
    }

    /// <summary>Every index of the alias's generations, live or not.</summary>
    private async Task<IReadOnlyList<string>> IndicesAsync(string alias, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Get, $"_cat/indices/{alias}-v*?format=json&h=index", null, ct);
        if (response.StatusCode == HttpStatusCode.NotFound) return [];
        if (!response.IsSuccessStatusCode) throw await FailureAsync($"Listing indices of {alias}", response, ct);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        return [.. document.RootElement.EnumerateArray().Select(i => i.GetProperty("index").GetString()!)];
    }

    private async Task<IEnumerable<int>> GenerationsAsync(string alias, CancellationToken ct) =>
        (await IndicesAsync(alias, ct)).Select(i => IndexNames.Generation(alias, i)).OfType<int>();

    private async Task DeleteIndexAsync(string index, CancellationToken ct)
    {
        using var response = await SendAsync(HttpMethod.Delete, index, null, ct);
        if (!response.IsSuccessStatusCode && response.StatusCode != HttpStatusCode.NotFound)
            throw await FailureAsync($"Deleting {index}", response, ct);
    }

    private async Task<IReadOnlyList<(string Name, IndexState State)>> TargetsAsync(string alias, WriteTarget target, CancellationToken ct)
    {
        var targets = new List<(string, IndexState)>();
        if (target == WriteTarget.Live && await StateAsync(alias, ct) is { } live) targets.Add((alias, live));
        var next = IndexNames.Next(alias);
        if (await StateAsync(next, ct) is { } building) targets.Add((next, building));
        return targets;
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
