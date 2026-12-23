using System.Net;
using System.Text;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.Infrastructure.Http;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.IntegrationTests;

/// <summary>Module.RealEstate's public feed against a stubbed gateway (no OpenSearch needed): the URLs, the tenant, and which 404 means "removed".</summary>
public sealed class PropertiesHttpTests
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

    private static PropertiesHttp Source(Gateway gateway) =>
        new(new HttpClient(gateway), new FixedTenant("acme"), Options.Create(new SearchOptions { ApiBaseUrl = "http://gateway.test/" }));

    [Fact]
    public async Task A_listing_is_asked_by_id_and_language_with_the_tenant_and_read_as_it_is_served()
    {
        var gateway = new Gateway(_ => Json("""{"id":7,"key":"3f2b0c1e-1111-2222-3333-444455556666","title":"شقة","summary":"s","text":"<p>t</p>","cover":null,"modifiedAt":"2027-01-05T10:00:00+00:00"}"""));

        var page = (await Source(gateway).GetAsync(7, "ar", Ct))!;

        gateway.Requests.ShouldBe([("/api/realestate/public/listings/7?lang=ar", "acme")]);
        page.Title.ShouldBe("شقة");
        page.Text.ShouldBe("<p>t</p>");
        page.ModifiedAt.ShouldBe(new DateTimeOffset(2027, 1, 5, 10, 0, 0, TimeSpan.Zero));
    }

    [Fact]
    public async Task Only_the_modules_own_not_found_removes_a_listing()
    {
        (await Source(new Gateway(_ => Json("""{"title":"Not Found","detail":"Listing 7 was not found."}""", HttpStatusCode.NotFound))).GetAsync(7, "ar", Ct)).ShouldBeNull();

        await Should.ThrowAsync<PropertiesUnavailableException>(() =>
            Source(new Gateway(_ => Json("""{"detail":"No route for /api/realestate/public/listings/7"}""", HttpStatusCode.NotFound))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<PropertiesUnavailableException>(() => Source(new Gateway(_ => new HttpResponseMessage(HttpStatusCode.NotFound))).GetAsync(7, "ar", Ct));
    }

    [Fact]
    public async Task Failures_and_nonsense_are_unavailable_not_gone()
    {
        await Should.ThrowAsync<PropertiesUnavailableException>(() => Source(new Gateway(_ => Json("{}", HttpStatusCode.ServiceUnavailable))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<PropertiesUnavailableException>(() => Source(new Gateway(_ => Json("not json"))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<PropertiesUnavailableException>(() => Source(new Gateway(_ => Json("""{"id":9,"title":"x","summary":"","text":"","modifiedAt":"2027-01-05T10:00:00+00:00"}"""))).GetAsync(7, "ar", Ct));
        await Should.ThrowAsync<PropertiesUnavailableException>(() => Source(new Gateway(_ => throw new HttpRequestException("down"))).GetAsync(7, "ar", Ct));
    }

    [Fact]
    public async Task The_list_gives_the_ids_and_the_total_page_by_page()
    {
        var gateway = new Gateway(_ => Json("""{"items":[{"id":7,"title":"a"},{"id":9,"title":"b"}],"page":1,"pageSize":2,"total":5}"""));

        var list = await Source(gateway).ListAsync(1, 2, Ct);

        gateway.Requests.ShouldBe([("/api/realestate/public/listings?lang=ar&page=1&pageSize=2", "acme")]);
        list.Total.ShouldBe(5);
        list.Ids.ToArray().ShouldBe([7, 9]);
    }

    [Fact]
    public async Task A_tenant_without_the_module_has_no_listings_but_a_failing_gateway_is_not_that()
    {
        (await Source(new Gateway(_ => Json("""{"detail":"No route"}""", HttpStatusCode.NotFound))).ListAsync(1, 50, Ct)).Total.ShouldBe(0);

        await Should.ThrowAsync<PropertiesUnavailableException>(() => Source(new Gateway(_ => Json("{}", HttpStatusCode.BadGateway))).ListAsync(1, 50, Ct));
    }
}
