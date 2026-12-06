using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Query;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Query;

public sealed class SearchPostsTests
{
    private readonly ISearchIndex _index = Substitute.For<ISearchIndex>();
    private readonly List<(string Alias, JsonObject Body)> _calls = [];

    private SearchPostsHandler Handler() => new(_index, Fixtures.Index("acme"), Fixtures.NoEmbedder, new(_index, TimeProvider.System), Options.Create(new SearchOptions()),
        NullLoggerFactory.Instance);

    private async Task<Result<SearchPage>> SearchAsync(SearchPostsQuery query, params int[] totals)
    {
        _index.SearchAsync(Arg.Any<string>(), Arg.Any<JsonObject>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            _calls.Add((call.ArgAt<string>(0), call.ArgAt<JsonObject>(1)));
            var total = totals[Math.Min(_calls.Count, totals.Length) - 1];
            return Task.FromResult<JsonDocument?>(JsonDocument.Parse($$"""{"hits":{"total":{"value":{{total}}},"hits":[]} }"""));
        });
        return await Handler().Handle(query, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("a", null, 1, 20)]
    [InlineData("water", "ar'; drop", 1, 20)]
    [InlineData("water", null, 0, 20)]
    [InlineData("water", null, 1, 51)]
    [InlineData("water", null, 501, 20)]
    public async Task Bad_requests_never_reach_the_index(string text, string? culture, int page, int size)
    {
        var result = await SearchAsync(new(text, culture, Page: page, PageSize: size), 0);

        result.Status.ShouldBe(ResultStatus.Invalid);
        _calls.ShouldBeEmpty();
    }

    [Fact]
    public async Task Enough_exact_hits_are_not_searched_again()
    {
        (await SearchAsync(new("water"), 5)).Value.Total.ShouldBe(5);

        _calls.ShouldHaveSingleItem().Alias.ShouldBe("mb-acme-docs");
        _calls[0].Body.ToJsonString().ShouldNotContain("fuzziness");
    }

    [Fact]
    public async Task Few_hits_are_searched_again_allowing_typos()
    {
        (await SearchAsync(new("watr"), 0, 2)).Value.Total.ShouldBe(2);

        _calls.Count.ShouldBe(2);
        _calls[1].Body.ToJsonString().ShouldContain("fuzziness");
    }

    [Fact]
    public async Task A_cluster_that_is_down_is_unavailable()
    {
        _index.SearchAsync(Arg.Any<string>(), Arg.Any<JsonObject>(), Arg.Any<CancellationToken>())
            .Returns(Task.FromException<JsonDocument?>(new SearchUnavailableException("down")));

        var result = await Handler().Handle(new("water"), TestContext.Current.CancellationToken);

        result.Status.ShouldBe(ResultStatus.Unavailable);
    }

    [Fact]
    public void Highlight_marks_become_runs_and_markup_stays_text()
    {
        var hit = JsonDocument.Parse("""{ "highlight": { "title.en": ["<b>Water</b> rises"] } }""").RootElement;

        var (title, snippet) = SearchQuery.Highlights(hit, "Water rises", "Summary");

        title.ShouldBe([new TextRun("<b>", false), new TextRun("Water", true), new TextRun("</b> rises", false)]);
        snippet.ShouldBe([new TextRun("Summary", false)]);
    }
}
