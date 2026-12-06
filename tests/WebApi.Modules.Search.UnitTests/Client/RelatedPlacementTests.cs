using System.Text.Json;
using soft.square.net.Module.Search.Placement;
using soft.square.net.ModularBlazor.Abstractions.Shell;
using soft.square.net.ModularBlazor.Abstractions.Shell.Testing;
using soft.square.net.WebApi.Modules.Search.Client;
using ClientRun = soft.square.net.WebApi.Modules.Search.Client.TextRun;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Client;

public sealed class RelatedPlacementTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SearchHit Hit(string publicId, int id, string title, string culture = "en") => new()
    {
        PublicId = publicId, PostId = id, Culture = culture, Kind = "article", Permalink = $"/news/{publicId}",
        Title = [new ClientRun { Text = title[..3], Match = true }, new ClientRun { Text = title[3..], Match = false }], Snippet = []
    };

    [Fact]
    public async Task Related_posts_are_placed_as_one_undo_step_into_the_selected_part()
    {
        var studio = new StudioHandleDouble("contentdesigner", "content.post", "42") { Parts = { "root", "aside" }, View = StudioViews.Desktop };

        var result = await RelatedPlacement.PlaceAsync(studio, "aside", [Hit("dam", 2, "The new dam"), Hit("flood", 3, "Flood report")], "Add related posts", Ct);

        result.Applied.ShouldBeTrue();
        var applied = studio.Applied.ShouldHaveSingleItem();
        applied.View.ShouldBe(StudioViews.Desktop);
        var op = applied.Ops.ShouldHaveSingleItem();
        op.Kind.ShouldBe(StudioLayoutOps.Insert);
        op.Parent.ShouldBe("aside");
        op.Value!.Value.GetProperty("template").GetString().ShouldBe(RelatedPlacement.Template);
        var items = op.Value!.Value.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        items.Select(i => i.GetProperty("publicId").GetString()).ShouldBe(["dam", "flood"]);
        items[0].GetProperty("title").GetString().ShouldBe("The new dam"); // the runs joined: no match marks
        items[0].GetProperty("permalink").GetString().ShouldBe("/news/dam");
        studio.UndoLabels.ShouldBe(["Add related posts"]);
        applied.Options!.Source.ShouldBe("Module.Search");
    }

    [Fact]
    public async Task A_user_who_may_not_arrange_the_post_is_refused_with_a_reason_and_nothing_changes()
    {
        var studio = new StudioHandleDouble("contentdesigner", "content.post", "42") { Parts = { "root", "aside" }, CanArrange = false };

        var result = await RelatedPlacement.PlaceAsync(studio, "aside", [Hit("dam", 2, "The new dam")], "Add related posts", Ct);

        result.Applied.ShouldBeFalse();
        result.Code.ShouldBe(StudioLayoutRefusals.Forbidden);
        result.Reason.ShouldNotBeNullOrEmpty();
        studio.Applied.ShouldBeEmpty();
        studio.UndoLabels.ShouldBeEmpty();
    }

    [Fact]
    public void A_block_links_to_at_most_eight_posts()
    {
        var part = RelatedPlacement.Part(Enumerable.Range(1, 20).Select(i => Hit($"p{i}", i, $"Post number {i}")));

        part.GetProperty("data").GetProperty("items").GetArrayLength().ShouldBe(RelatedPlacement.MaxLinks);
    }
}
