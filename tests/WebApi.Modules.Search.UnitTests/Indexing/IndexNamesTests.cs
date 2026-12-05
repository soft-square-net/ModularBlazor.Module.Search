namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

public sealed class IndexNamesTests
{
    [Fact]
    public void A_plain_tenant_id_is_kept() => IndexNames.Alias("mb", "acme-news_1").ShouldBe("mb-acme-news_1-docs");

    [Theory]
    [InlineData("Acme", "acme")]
    [InlineData("ac.me", "acme")]
    [InlineData("acme*", "acme")]
    [InlineData("a/cme", "acme")]
    public void A_cleaned_id_never_shares_an_alias(string changed, string plain)
    {
        var alias = IndexNames.Alias("mb", changed);
        alias.ShouldNotBe(IndexNames.Alias("mb", plain));
        alias.ShouldMatch(@"^mb-[a-z0-9_-]*\.[0-9a-f]{12}-docs$");
    }

    [Fact]
    public void An_empty_tenant_has_no_index() => Should.Throw<ArgumentException>(() => IndexNames.Alias("mb", " "));
}
