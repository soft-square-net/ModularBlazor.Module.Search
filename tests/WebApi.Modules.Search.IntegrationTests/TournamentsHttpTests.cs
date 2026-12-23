using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>Module.Tournament's public side against a stubbed gateway (no OpenSearch needed): the URLs, the tenant, and which 404 means "removed".</summary>
public sealed class TournamentsHttpTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Gateway(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Url, string? Tenant)> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Requests.Add((request.RequestUri!.PathAndQuery, request.Headers.TryGetValues("X-Tenant", out var v) ? v.Single() : null));
            return Task.FromResult(answer(request));
        }
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static TournamentsHttp Source(Gateway gateway) =>
        new(new HttpClient(gateway), new FixedTenant("acme"), Options.Create(new SearchOptions { ApiBaseUrl = "http://gateway.test/" }));

    [Fact]
    public async Task A_tournament_is_asked_by_id_and_language_with_the_tenant_and_read_as_it_is_served()
    {
        var gateway = new Gateway(_ => Json("""{"id":7,"name":"الدوري","sport":"football","startsOn":"2027-01-01","endsOn":null,"stamp":4,"sections":{"teams":"<ul></ul>"}}"""));

        var page = (await Source(gateway).GetAsync(7, "ar", Ct))!;

        gateway.Requests.ShouldBe([("/api/tournament/public/tournaments/7?lang=ar", "acme")]);
        page.Name.ShouldBe("الدوري");
        page.StartsOn.ShouldBe(new DateOnly(2027, 1, 1));
        page.Sections!["teams"].ShouldBe("<ul></ul>");
    }

    [Fact]
    public async Task A_team_page_is_asked_by_tournament_team_and_language_and_its_squad_is_read()
    {
        var gateway = new Gateway(_ => Json("""{"tournamentId":7,"teamId":3,"name":"الأهلي","stamp":2,"html":"<p></p>","squad":[{"name":"أحمد","shirtNumber":1,"position":"goalkeeper"},{"name":"خالد","shirtNumber":null,"position":""}]}"""));

        var page = (await Source(gateway).GetTeamAsync(7, 3, "ar", Ct))!;

        gateway.Requests.ShouldBe([("/api/tournament/public/tournaments/7/teams/3?lang=ar", "acme")]);
        page.Name.ShouldBe("الأهلي");
        page.Squad!.Select(m => m.Name).ShouldBe(["أحمد", "خالد"]);
    }

    [Fact]
    public async Task Only_the_modules_own_not_found_removes_a_team_page()
    {
        (await Source(new Gateway(_ => Json("""{"detail":"Team 3 was not found."}""", HttpStatusCode.NotFound))).GetTeamAsync(7, 3, "ar", Ct)).ShouldBeNull();
        (await Source(new Gateway(_ => Json("""{"detail":"Tournament 7 was not found."}""", HttpStatusCode.NotFound))).GetTeamAsync(7, 3, "ar", Ct)).ShouldBeNull();

        await Should.ThrowAsync<TournamentsUnavailableException>(() =>
            Source(new Gateway(_ => Json("""{"detail":"No route for /api/tournament/public/tournaments/7/teams/3"}""", HttpStatusCode.NotFound))).GetTeamAsync(7, 3, "ar", Ct));
        await Should.ThrowAsync<TournamentsUnavailableException>(() =>
            Source(new Gateway(_ => Json("""{"tournamentId":7,"teamId":9,"name":"x"}"""))).GetTeamAsync(7, 3, "ar", Ct));
    }

    [Fact]
    public async Task Only_the_modules_own_not_found_removes_a_tournament()
    {
        (await Source(new Gateway(_ => Json("""{"title":"Not Found","detail":"Tournament 7 was not found."}""", HttpStatusCode.NotFound))).GetAsync(7, "ar", Ct)).ShouldBeNull();

        await Should.ThrowAsync<TournamentsUnavailableException>(() =>
            Source(new Gateway(_ => Json("""{"detail":"No route for /api/tournament/public/tournaments/7"}""", HttpStatusCode.NotFound))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<TournamentsUnavailableException>(() => Source(new Gateway(_ => new HttpResponseMessage(HttpStatusCode.NotFound))).GetAsync(7, "ar", Ct));
    }

    [Fact]
    public async Task Failures_and_nonsense_are_unavailable_not_gone()
    {
        await Should.ThrowAsync<TournamentsUnavailableException>(() => Source(new Gateway(_ => Json("{}", HttpStatusCode.ServiceUnavailable))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<TournamentsUnavailableException>(() => Source(new Gateway(_ => Json("not json"))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<TournamentsUnavailableException>(() => Source(new Gateway(_ => Json("""{"id":9,"name":"x"}"""))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<TournamentsUnavailableException>(() => Source(new Gateway(_ => throw new HttpRequestException("down"))).GetAsync(7, "ar", Ct));
    }

    [Fact]
    public async Task The_list_gives_the_ids_and_the_total_page_by_page()
    {
        var gateway = new Gateway(_ => Json("""{"items":[{"id":7,"name":"a"},{"id":9,"name":"b"}],"page":1,"pageSize":2,"total":5}"""));

        var list = await Source(gateway).ListAsync(1, 2, Ct);

        gateway.Requests.ShouldBe([("/api/tournament/public/tournaments?lang=ar&page=1&pageSize=2", "acme")]);
        list.Total.ShouldBe(5);
        list.Ids.ToArray().ShouldBe([7, 9]);
    }

    [Fact]
    public async Task A_tenant_without_the_module_has_no_tournaments_but_a_failing_gateway_is_not_that()
    {
        (await Source(new Gateway(_ => Json("""{"detail":"No route"}""", HttpStatusCode.NotFound))).ListAsync(1, 50, Ct)).Total.ShouldBe(0);

        await Should.ThrowAsync<TournamentsUnavailableException>(() => Source(new Gateway(_ => Json("{}", HttpStatusCode.BadGateway))).ListAsync(1, 50, Ct));
    }
}
