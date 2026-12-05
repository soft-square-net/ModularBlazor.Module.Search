using System.Text.Json;
using soft.square.net.WebApi.Modules.Search.Tests;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

public sealed class PostTextTests
{
    [Fact]
    public void Who_is_credited_is_kept_apart_from_the_text()
    {
        var words = PostText.Read(Fixtures.Post("p1", "en", "Title", "The text.", authors: ["Newsroom", "Sam Doe"]));

        words.Credits.ShouldBe("Newsroom\nSam Doe");
        words.Body.ShouldBe("The text.");
    }

    [Fact]
    public void Title_summary_and_text_are_read_without_markup_ids_or_addresses()
    {
        var post = Fixtures.Post("p1", "en", "Headline", "unused") with
        {
            Document = JsonDocument.Parse("""
                { "content": { "title": "Headline", "description": "Short <b>summary</b>", "url": "https://example.org/a",
                               "authorId": "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "color": "#ff0000" },
                  "style": { "note": "never read" },
                  "children": [ { "content": { "text": "<p>Rain &amp; wind<script>alert(1)</script></p>", "tags": ["storm"] } } ] }
                """).RootElement
        };

        var words = PostText.Read(post);

        words.Title.ShouldBe("Headline");
        words.Summary.ShouldBe("Short summary");
        words.Body.Split('\n').ShouldBe(["Rain & wind", "storm"]);
    }

    [Fact]
    public void A_long_text_is_cut() =>
        PostText.Read(Fixtures.Post("p1", "en", "T", string.Join(' ', Enumerable.Repeat("word", 20_000))))
            .Body.Length.ShouldBeLessThanOrEqualTo(PostText.MaxBody);
}
