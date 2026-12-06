using System.Text;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// Cuts a post's text into passages: runs of whole paragraphs, or sentences, a little under a size, each of which says
/// enough to be quoted or to ground a draft. A paragraph longer than the size is cut at a sentence end, else at a space.
/// </summary>
public static class Passages
{
    private static readonly char[] SentenceEnds = ['.', '!', '?', '؟', '。', '…'];

    /// <param name="text">Paragraphs separated by new lines (<see cref="PostText"/>'s body).</param>
    /// <param name="size">About how long a passage is, in characters.</param>
    /// <param name="max">The most passages kept (the start of the text).</param>
    public static IReadOnlyList<string> Split(string text, int size, int max)
    {
        size = Math.Max(100, size);
        var passages = new List<string>();
        var current = new StringBuilder();

        void Flush()
        {
            if (current.Length > 0) passages.Add(current.ToString());
            current.Clear();
        }

        foreach (var paragraph in text.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var piece in Pieces(paragraph, size))
            {
                if (current.Length > 0 && current.Length + piece.Length + 1 > size) Flush();
                if (passages.Count >= max) return passages;
                if (current.Length > 0) current.Append(' ');
                current.Append(piece);
            }
        }
        Flush();
        return passages.Count > max ? passages[..max] : passages;
    }

    /// <summary>A paragraph as is, or cut into sentences (and, for a sentence longer than the size, into words) that fit.</summary>
    private static IEnumerable<string> Pieces(string paragraph, int size)
    {
        if (paragraph.Length <= size)
        {
            yield return paragraph;
            yield break;
        }
        var rest = paragraph.AsMemory();
        while (rest.Length > size)
        {
            var window = rest.Span[..size];
            var cut = window.LastIndexOfAny(SentenceEnds);
            if (cut < size / 3) cut = window.LastIndexOf(' ');
            if (cut < size / 3) cut = size - 1;
            yield return rest[..(cut + 1)].ToString().Trim();
            rest = rest[(cut + 1)..].TrimStart();
        }
        if (rest.Length > 0) yield return rest.ToString();
    }
}
