using System.Text.Json.Nodes;

namespace soft.square.net.Search.Indexing;

/// <summary>
/// The index body. Every text field is indexed three ways: as written but folded (exact words: case, accents, Arabic
/// diacritics, alef forms and digits), <c>.ar</c> (Arabic light stemming) and <c>.en</c> (English stemming). A query
/// picks the stemmed field of its language (<see cref="SearchQuery"/>).
/// </summary>
public static class IndexDefinition
{
    /// <summary>
    /// Raised when the mapping or the analysis changes: a new index, then the alias moves to it. Version 2 adds passages
    /// and, for an index made with an embedder, the vector field; an index of version 1 keeps working as BM25 only until
    /// it is rebuilt.
    /// </summary>
    public const int MappingVersion = 2;

    /// <summary>
    /// Fields added since version 1. An index made without them gets them in place (a new field needs no new index);
    /// its documents have them after a rebuild.
    /// </summary>
    public static JsonObject AddedFields() => new() { ["properties"] = new JsonObject { ["credits"] = Text() } };

    private static JsonObject Text() => new()
    {
        ["type"] = "text",
        ["analyzer"] = "folded",
        ["fields"] = new JsonObject
        {
            ["ar"] = new JsonObject { ["type"] = "text", ["analyzer"] = "ar_light" },
            ["en"] = new JsonObject { ["type"] = "text", ["analyzer"] = "en_light" }
        }
    };

    /// <summary>
    /// The body of a new index.
    /// </summary>
    /// <param name="alias">The alias the index starts with: the live alias, or the rebuild's <see cref="IndexNames.Next"/>.</param>
    /// <param name="vectors">The embedding model and size when the index holds vectors; null makes a BM25-only index.</param>
    public static JsonObject Build(string alias, EmbeddingSpec? vectors = null)
    {
        // Applied before the tokenizer, so every analyzer folds the same way.
        var fold = new JsonArray("أ=>ا", "إ=>ا", "آ=>ا", "ٱ=>ا", "ى=>ي", "ؤ=>و", "ئ=>ي");
        for (var d = 0; d <= 9; d++)
        {
            fold.Add($"{(char)('٠' + d)}=>{d}");
            fold.Add($"{(char)('۰' + d)}=>{d}");
        }

        JsonObject Analyzer(params string[] filters) => new()
        {
            ["type"] = "custom",
            ["char_filter"] = new JsonArray("strip_marks", "fold_chars"),
            ["tokenizer"] = "standard",
            ["filter"] = new JsonArray(filters.Select(f => (JsonNode)f).ToArray())
        };

        JsonObject Keyword() => new() { ["type"] = "keyword" };

        var fields = new JsonObject
        {
            ["docId"] = Keyword(),
            ["publicId"] = Keyword(),
            ["postId"] = new JsonObject { ["type"] = "integer" },
            ["culture"] = Keyword(),
            ["kind"] = Keyword(),
            ["status"] = Keyword(),
            ["categoryId"] = Keyword(),
            ["conceptIds"] = Keyword(),
            ["permalink"] = new JsonObject { ["type"] = "keyword", ["index"] = false },
            ["publishedAt"] = new JsonObject { ["type"] = "date" },
            ["indexedAt"] = new JsonObject { ["type"] = "date" },
            ["title"] = Text(),
            ["summary"] = Text(),
            ["keywords"] = Text(),
            ["body"] = Text(),
            ["credits"] = Text(),
            // Version 2: a passage's type and place, and the model that embedded a document.
            ["docType"] = Keyword(),
            ["ordinal"] = new JsonObject { ["type"] = "integer" },
            ["embeddingModel"] = Keyword()
        };
        var meta = new JsonObject { ["mappingVersion"] = MappingVersion };
        var settings = new JsonObject { ["number_of_shards"] = 1, ["auto_expand_replicas"] = "0-1" };
        if (vectors is not null)
        {
            settings["index.knn"] = true;
            // Lucene's engine filters while it searches (language, model, passage or post), so a filtered query still returns k hits.
            fields["embedding"] = new JsonObject
            {
                ["type"] = "knn_vector",
                ["dimension"] = vectors.Dimensions,
                ["method"] = new JsonObject
                {
                    ["name"] = "hnsw", ["engine"] = "lucene", ["space_type"] = "cosinesimil",
                    ["parameters"] = new JsonObject { ["m"] = 16, ["ef_construction"] = 128 }
                }
            };
            meta["embedding"] = new JsonObject { ["model"] = vectors.Model, ["dimensions"] = vectors.Dimensions };
        }

        return new JsonObject
        {
            ["aliases"] = new JsonObject { [alias] = new JsonObject() },
            ["settings"] = Merge(settings, new JsonObject
            {
                ["analysis"] = new JsonObject
                {
                    ["char_filter"] = new JsonObject
                    {
                        // Harakat, shadda, sukun, hamza marks, superscript alef, tatweel.
                        ["strip_marks"] = new JsonObject
                        {
                            ["type"] = "pattern_replace", ["pattern"] = "[\\u064B-\\u065F\\u0670\\u0640]", ["replacement"] = ""
                        },
                        ["fold_chars"] = new JsonObject { ["type"] = "mapping", ["mappings"] = fold }
                    },
                    ["filter"] = new JsonObject
                    {
                        ["en_stop"] = new JsonObject { ["type"] = "stop", ["stopwords"] = "_english_" },
                        ["en_stem"] = new JsonObject { ["type"] = "stemmer", ["language"] = "light_english" },
                        // A single-letter proclitic (ب ل ك ف و) stays on the word, and arabic_stem only strips the article
                        // forms and و. The word is read both ways at one position; the rest keeps three letters.
                        ["ar_proclitic"] = new JsonObject
                        {
                            ["type"] = "pattern_replace", ["pattern"] = "^[بلكفو](?=\\p{L}{3,})", ["replacement"] = ""
                        },
                        ["ar_stem_both"] = new JsonObject
                        {
                            ["type"] = "multiplexer", ["filters"] = new JsonArray("arabic_stem", "ar_proclitic, arabic_stem"),
                            ["preserve_original"] = false
                        }
                    },
                    ["analyzer"] = new JsonObject
                    {
                        ["folded"] = Analyzer("lowercase", "asciifolding"),
                        ["ar_light"] = Analyzer("lowercase", "asciifolding", "ar_stem_both"),
                        ["en_light"] = Analyzer("lowercase", "asciifolding", "en_stop", "en_stem")
                    }
                }
            }),
            ["mappings"] = new JsonObject { ["dynamic"] = "strict", ["_meta"] = meta, ["properties"] = fields }
        };
    }

    private static JsonObject Merge(JsonObject into, JsonObject more)
    {
        foreach (var (key, value) in more.ToList())
        {
            more.Remove(key);
            into[key] = value;
        }
        return into;
    }
}
