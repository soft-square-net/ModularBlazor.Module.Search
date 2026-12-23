using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Http;

/// <summary>
/// Module.Tournament's anonymous side over HTTP (<c>/api/tournament/public</c>), for the tenant of the current scope. No token
/// is sent: the module sees what any reader sees.
/// </summary>
public sealed class TournamentsHttp(HttpClient http, ITenantContext tenant, IOptions<SearchOptions> options) : IPublishedTournaments
{
    private sealed record ListWire(IReadOnlyList<ItemWire>? Items, int Total);
    private sealed record ItemWire(int Id);

    public async Task<PublishedTournament?> GetAsync(int id, string language, CancellationToken ct)
    {
        using var response = await SendAsync($"/api/tournament/public/tournaments/{id}?lang={Uri.EscapeDataString(language)}", ct);
        // Only Tournament's own "no such published tournament" counts. A gateway that cannot reach the module also answers
        // 404, and must never empty the index.
        if (response.StatusCode == HttpStatusCode.NotFound && await IsTournamentsAnswerAsync(response, ct)) return null;
        var page = await ReadAsync<PublishedTournament>(response, ct);
        return page.Id == id && page.Name.Length > 0 ? page : throw new TournamentsUnavailableException("Tournament's public page was incomplete.");
    }

    public async Task<PublishedTeam?> GetTeamAsync(int tournamentId, int teamId, string language, CancellationToken ct)
    {
        using var response = await SendAsync(
            $"/api/tournament/public/tournaments/{tournamentId}/teams/{teamId}?lang={Uri.EscapeDataString(language)}", ct);
        // Tournament's own "no such published tournament / team" only: the gateway's 404 must never remove a team page.
        if (response.StatusCode == HttpStatusCode.NotFound && await IsTournamentsAnswerAsync(response, ct, "Tournament ", "Team ")) return null;
        var page = await ReadAsync<PublishedTeam>(response, ct);
        return page.TournamentId == tournamentId && page.TeamId == teamId && page.Name.Length > 0
            ? page : throw new TournamentsUnavailableException("Tournament's team page was incomplete.");
    }

    public async Task<PublishedTournamentList> ListAsync(int page, int pageSize, CancellationToken ct)
    {
        using var response = await SendAsync($"/api/tournament/public/tournaments?lang=ar&page={page}&pageSize={pageSize}", ct);
        // The module is not installed for this tenant: no tournaments, and nothing to index.
        if (response.StatusCode == HttpStatusCode.NotFound && !await IsTournamentsAnswerAsync(response, ct)) return new(0, []);
        var list = await ReadAsync<ListWire>(response, ct);
        return list.Items is null ? throw new TournamentsUnavailableException("Tournament's list was incomplete.")
            : new PublishedTournamentList(list.Total, [.. list.Items.Select(i => i.Id)]);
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
            throw new TournamentsUnavailableException("Tournament could not be reached.", e);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        if (!response.IsSuccessStatusCode)
            throw new TournamentsUnavailableException($"Tournament answered {(int)response.StatusCode}.");
        try
        {
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            return await JsonSerializer.DeserializeAsync<T>(stream, ModuleJson.Web, ct)
                   ?? throw new TournamentsUnavailableException("Tournament's answer was empty.");
        }
        catch (Exception e) when (e is JsonException or HttpRequestException or IOException)
        {
            throw new TournamentsUnavailableException("Tournament's answer could not be read.", e);
        }
    }

    /// <summary>Is a 404 the module's own ("Tournament 7 was not found"), not the gateway's?</summary>
    private static async Task<bool> IsTournamentsAnswerAsync(HttpResponseMessage response, CancellationToken ct, params string[] subjects)
    {
        if (subjects.Length == 0) subjects = ["Tournament "];
        try
        {
            using var problem = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            return problem.RootElement.ValueKind == JsonValueKind.Object
                && problem.RootElement.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                && detail.GetString() is { } text && subjects.Any(s => text.Contains(s, StringComparison.Ordinal)) && text.Contains("not found", StringComparison.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return false;
        }
    }
}
