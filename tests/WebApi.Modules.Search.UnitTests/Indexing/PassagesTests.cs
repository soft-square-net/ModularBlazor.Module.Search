using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

public sealed class PassagesTests
{
    [Fact]
    public void Short_paragraphs_are_packed_into_passages_under_the_size()
    {
        var text = string.Join('\n', Enumerable.Range(1, 10).Select(i => $"Paragraph number {i} says something short."));

        var passages = Passages.Split(text, 150, 24);

        passages.Count.ShouldBeGreaterThan(1);
        passages.ShouldAllBe(p => p.Length <= 150);
        string.Join(' ', passages).ShouldContain("Paragraph number 10");
    }

    [Fact]
    public void A_long_paragraph_is_cut_at_sentence_ends()
    {
        var text = string.Concat(Enumerable.Range(1, 30).Select(i => $"Sentence {i} is here. "));

        var passages = Passages.Split(text, 200, 24);

        passages.ShouldAllBe(p => p.Length <= 200);
        passages.ShouldAllBe(p => p.EndsWith('.'));
    }

    [Fact]
    public void Arabic_sentences_are_cut_at_their_ends_too()
    {
        var text = string.Concat(Enumerable.Range(1, 40).Select(i => $"هذه الجملة رقم {i} تتحدث عن المدينة؟ "));

        var passages = Passages.Split(text, 200, 24);

        passages.ShouldAllBe(p => p.Length <= 200);
        passages.ShouldAllBe(p => p.EndsWith('؟'));
    }

    [Fact]
    public void At_most_max_passages_are_kept_and_empty_text_has_none()
    {
        var text = string.Concat(Enumerable.Range(1, 200).Select(i => $"Sentence {i} is here. "));

        Passages.Split(text, 120, 5).Count.ShouldBe(5);
        Passages.Split("", 120, 5).ShouldBeEmpty();
    }

    [Fact]
    public void A_word_longer_than_the_size_still_makes_progress()
    {
        var passages = Passages.Split(new string('x', 1000), 100, 24);

        passages.ShouldNotBeEmpty();
        string.Concat(passages).Length.ShouldBe(1000);
    }
}
