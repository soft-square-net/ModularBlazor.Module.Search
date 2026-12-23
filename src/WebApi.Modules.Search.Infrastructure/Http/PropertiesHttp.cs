using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Http;

/// <summary>
/// Module.RealEstate's anonymous side over HTTP (<c>/api/realestate/public</c>), for the tenant of the current scope. No token
/// is sent: the module sees what any reader sees.
/// </summary>
public sealed class PropertiesHttp(HttpClient http, ITenantContext tenant, IOptions<SearchOptions> options) : IPublishedProperties
{
    private sealed record ListWire(IReadOnlyList<ItemWire>? Items, int Total);
    private sealed record ItemWire(int Id);

    public async Task<PublishedProperty?> GetAsync(int id, string language, CancellationToken ct)
    {
        using var response = await SendAsync($"/api/realestate/public/listings/{id}?lang={Uri.EscapeDataString(language)}", ct);
        // Only RealEstate's own "no such listing on the market" counts. A gateway that cannot reach the module also answers
        // 404, and must never empty the index.
        if (response.StatusCode == HttpStatusCode.NotFound && await IsListingsAnswerAsync(response, ct)) return null;
        var page = await ReadAsync<PublishedProperty>(response, ct);
        return page.Id == id && page.Title.Length > 0 ? page : throw new PropertiesUnavailableException("RealEstate's listing was incomplete.");
    }

    public async Task<PublishedPropertyList> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        using var response = await SendAsync($"/api/realestate/public/listings?lang=ar&page={page}&pageSize={pageSize}", ct);
        // The module is not installed for this tenant: no listings, and nothing to index.
        if (response.StatusCode == HttpStatusCode.NotFound && !await IsListingsAnswerAsync(response, ct)) return new(0, []);
        var list = await ReadAsync<ListWire>(response, ct);
        return list.Items is null ? throw new PropertiesUnavailableException("RealEstate's feed was incomplete.")
            : new PublishedPropertyList(list.Total, [.. list.Items.Select(i => i.Id)]);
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
            throw new PropertiesUnavailableException("RealEstate could not be reached.", e);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        if (!response.IsSuccessStatusCode)
            throw new PropertiesUnavailableException($"RealEstate answered {(int)response.StatusCode}.");
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, ModuleJson.Web, ct)
                   ?? throw new PropertiesUnavailableException("RealEstate's answer was empty.");
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException)
        {
            throw new PropertiesUnavailableException("RealEstate's answer could not be read.", e);
        }
    }

    /// <summary>Is a 404 the module's own ("Listing 7 was not found."), not the gateway's?</summary>
    private static async Task<bool> IsListingsAnswerAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return problem.RootElement.ValueKind == JsonValueKind.Object
                && problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                && detail.GetString() is { } text && text.Contains("Listing ", StringComparison.Ordinal) && text.Contains("not found", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
