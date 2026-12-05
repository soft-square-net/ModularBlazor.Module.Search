using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Http;

/// <summary>
/// Content's anonymous side over HTTP (<c>/api/content/public</c>), for the tenant of the current scope. No token is
/// ever sent: the module sees what any reader sees.
/// </summary>
public sealed class ContentHttp(HttpClient http, ITenantContext tenant, IOptions<SearchOptions> options) : IPublishedContent
{
    public async Task<PublishedPost?> GetAsync(string publicId, string? culture, CancellationToken ct)
    {
        var path = $"/api/content/public/{Uri.EscapeDataString(publicId)}";
        if (culture is not null) path += $"?culture={Uri.EscapeDataString(culture)}";
        using var response = await SendAsync(path, ct);
        // Only Content's own "there is no such published post" counts. A gateway that cannot reach Content also answers
        // 404, and must never empty the index.
        if (response.StatusCode == HttpStatusCode.NotFound && await IsContentsAnswerAsync(response, ct)) return null;
        var post = await ReadAsync<PublishedPost>(response, ct);
        return post.PublicId.Length > 0 && post.Document.ValueKind == JsonValueKind.Object
            ? post
            : throw new ContentUnavailableException("Content's published post was incomplete.");
    }

    public async Task<PublishedList> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        using var response = await SendAsync($"/api/content/public?page={page}&pageSize={pageSize}", ct);
        var list = await ReadAsync<PublishedList>(response, ct);
        return list.Items is not null ? list : throw new ContentUnavailableException("Content's list of published posts was incomplete.");
    }

    private async Task<HttpResponseMessage> SendAsync(string path, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, options.Value.ApiBaseUrl.TrimEnd('/') + path);
        request.Headers.TryAddWithoutValidation(TenancyNames.Header,
            tenant.TenantId ?? throw new InvalidOperationException("Search works inside a tenant only."));
        try
        {
            return await http.SendAsync(request, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            throw new ContentUnavailableException("Content could not be reached.", e);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        if (!response.IsSuccessStatusCode)
            throw new ContentUnavailableException($"Content answered {(int)response.StatusCode}.");
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, ModuleJson.Web, ct)
                   ?? throw new ContentUnavailableException("Content's answer was empty.");
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException)
        {
            throw new ContentUnavailableException("Content's answer could not be read.", e);
        }
    }

    private static async Task<bool> IsContentsAnswerAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return problem.RootElement.ValueKind == JsonValueKind.Object
                && problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                && detail.GetString()!.Contains("Published Post", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
