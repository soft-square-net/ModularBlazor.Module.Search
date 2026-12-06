namespace soft.square.net.WebApi.Modules.Search.UnitTests.Indexing;

public sealed class IndexDocumentsTests
{
    private static SearchDocument Doc(string model, int dims, bool passage = false) => new()
    {
        PublicId = "p", PostId = 1, Culture = "en", Title = "t",
        DocType = passage ? SearchDocument.Passage : null, Ordinal = passage ? 0 : null,
        Embedding = new float[dims], EmbeddingModel = model
    };

    [Fact]
    public void An_index_of_the_same_model_keeps_vectors_and_passages()
    {
        var fitted = IndexDocuments.Fit([Doc("m", 3), Doc("m", 3, passage: true)], new EmbeddingSpec("m", 3));

        fitted.Count.ShouldBe(2);
        fitted.ShouldAllBe(d => d.Embedding != null);
    }

    [Theory]
    [InlineData("other", 3)]
    [InlineData("m", 4)]
    public void An_index_of_another_model_or_size_keeps_the_post_without_its_vector_and_drops_passages(string model, int dims)
    {
        var fitted = IndexDocuments.Fit([Doc("m", 3), Doc("m", 3, passage: true)], new EmbeddingSpec(model, dims));

        fitted.Count.ShouldBe(1);
        fitted[0].Embedding.ShouldBeNull();
        fitted[0].EmbeddingModel.ShouldBeNull();
    }

    [Fact]
    public void An_index_without_vectors_gets_plain_posts()
    {
        var fitted = IndexDocuments.Fit([Doc("m", 3), Doc("m", 3, passage: true)], null);

        fitted.Single().Embedding.ShouldBeNull();
    }

    [Fact]
    public void Passages_and_vectors_are_part_of_the_stored_document_only_when_there()
    {
        var plain = System.Text.Json.JsonSerializer.Serialize(new SearchDocument { PublicId = "p", PostId = 1, Culture = "en", Title = "t" });
        plain.ShouldNotContain("embedding");
        plain.ShouldNotContain("docType");
        new SearchDocument { PublicId = "p", PostId = 1, Culture = "en", Title = "t", DocType = "passage", Ordinal = 3 }.DocId.ShouldBe("p:en:p3");
    }
}
