namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

public sealed class RankFusionTests
{
    [Fact]
    public void An_item_both_lists_like_beats_one_only_a_list_likes()
    {
        var fused = RankFusion.Fuse([["a", "b", "c"], ["c", "d", "a"]]);

        fused.Select(f => f.Key).ShouldBe(["a", "c", "b", "d"]);
    }

    [Fact]
    public void A_weight_makes_a_list_count_more()
    {
        RankFusion.Fuse([["text"], ["vector"]], [1, 2])[0].Key.ShouldBe("vector");
        RankFusion.Fuse([["text"], ["vector"]], [2, 1])[0].Key.ShouldBe("text");
    }

    [Fact]
    public void Equal_scores_keep_the_first_lists_order_and_a_key_counts_once_per_list()
    {
        var fused = RankFusion.Fuse([["x", "y", "x"], []]);

        fused.Select(f => f.Key).ShouldBe(["x", "y"]);
        fused[0].Score.ShouldBe(1 / (RankFusion.DefaultK + 1));
    }
}
