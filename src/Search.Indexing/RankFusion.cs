namespace soft.square.net.Search.Indexing;

/// <summary>
/// Reciprocal rank fusion: how a text ranking (BM25) and a meaning ranking (nearest vectors) become one. Each list gives
/// an item <c>weight / (k + rank)</c>; the sums decide. Only ranks are used, never scores, so the two lists need no common
/// scale, and an item both lists like beats one only a list likes.
/// </summary>
public static class RankFusion
{
    /// <summary>The usual constant: the top of a list counts much more than its tail, without one list deciding alone.</summary>
    public const double DefaultK = 60;

    /// <summary>The fused order: best first; equal scores keep the order of the first list that has the item.</summary>
    /// <param name="rankings">Each list best first; a key twice in one list counts at its first place.</param>
    /// <param name="weights">One per list (default 1): the vector list may count more or less than the text list.</param>
    public static IReadOnlyList<(string Key, double Score)> Fuse(IReadOnlyList<IReadOnlyList<string>> rankings,
        IReadOnlyList<double>? weights = null, double k = DefaultK)
    {
        var scores = new Dictionary<string, (double Score, int First)>(StringComparer.Ordinal);
        var seen = 0;
        for (var list = 0; list < rankings.Count; list++)
        {
            var weight = weights is not null && list < weights.Count ? weights[list] : 1;
            var counted = new HashSet<string>(StringComparer.Ordinal);
            for (var rank = 0; rank < rankings[list].Count; rank++)
            {
                var key = rankings[list][rank];
                if (!counted.Add(key)) continue;
                var gain = weight / (k + rank + 1);
                scores[key] = scores.TryGetValue(key, out var have) ? (have.Score + gain, have.First) : (gain, seen++);
            }
        }
        return [.. scores.OrderByDescending(s => s.Value.Score).ThenBy(s => s.Value.First).Select(s => (s.Key, s.Value.Score))];
    }
}
