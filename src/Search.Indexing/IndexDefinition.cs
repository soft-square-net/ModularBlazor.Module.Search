using System.Text.Json.Nodes;

namespace soft.square.net.Search.Indexing;

/// <summary>
/// The index body. Every text field is indexed three ways: as written but folded (exact words: case, accents, Arabic
/// diacritics, alef forms and digits), <c>.ar</c> (Arabic light stemming) and <c>.en</c> (English stemming). A query
/// picks the stemmed field of its language (<see cref="SearchQuery"/>).
/// </summary>
public static class IndexDefinition
{
    /// <summary>Raised when the mapping or the analysis changes: a new index, then the alias moves to it.</summary>
    public const int MappingVersion = 1;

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

    public static JsonObject Build(string alias)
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

        return new JsonObject
        {
            ["aliases"] = new JsonObject { [alias] = new JsonObject() },
            ["settings"] = new JsonObject
            {
                ["number_of_shards"] = 1,
                ["auto_expand_replicas"] = "0-1",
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
            },
            ["mappings"] = new JsonObject
            {
                ["dynamic"] = "strict",
                ["properties"] = new JsonObject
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
                    ["credits"] = Text()
                }
            }
        };
    }
}
