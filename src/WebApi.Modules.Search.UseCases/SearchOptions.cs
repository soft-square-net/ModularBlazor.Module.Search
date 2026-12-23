namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>Module settings (section <c>Search</c>; defaults in the manifest, changed on the Host Modules page).</summary>
public sealed class SearchOptions
{
    /// <summary>The content OpenSearch cluster (not the logs one). A user and password may be in the address.</summary>
    public string OpenSearchUrl { get; set; } = "http://localhost:9200";

    /// <summary>The start of every index name; one cluster may serve more than one environment.</summary>
    public string IndexPrefix { get; set; } = "mb";

    /// <summary>Where Content answers (the gateway). Only its anonymous, published side is read.</summary>
    public string ApiBaseUrl { get; set; } = "http://localhost:5080";

    /// <summary>The largest page a search returns.</summary>
    public int MaxPageSize { get; set; } = 50;

    /// <summary>How many posts one reindex call reads (1 to 500).</summary>
    public int ReindexBatchSize { get; set; } = 50;

    /// <summary>
    /// How many candidates the text search and the vector search each give the fusion (hybrid search pages through the
    /// fused list, so it reaches this deep; deeper pages are answered by the text search alone).
    /// </summary>
    public int HybridDepth { get; set; } = 100;

    /// <summary>How much the vector ranking counts against the text ranking in the fusion (1: as much).</summary>
    public double VectorWeight { get; set; } = 1;

    /// <summary>
    /// The least similarity (OpenSearch's cosine score, (1 + cosine) / 2: 0.5 is unrelated, 1 identical) a post or passage needs to
    /// count as a neighbour. 0 keeps the nearest few however far they are, which for a search puts unrelated posts at the end of
    /// the list. Depends on the model: set it from the labeled sample (<c>eval/</c>).
    /// </summary>
    public double MinVectorScore { get; set; }

    /// <summary>Tournaments (Module.Tournament) in the index and the search.</summary>
    public TournamentOptions Tournaments { get; set; } = new();

    /// <summary>Listings on the market (Module.RealEstate) in the index and the search.</summary>
    public RealEstateOptions RealEstate { get; set; } = new();

    /// <summary>The embedding model. Without an endpoint there is no embedder and search is BM25 only, as in S1.</summary>
    public EmbeddingOptions Embeddings { get; set; } = new();
}

/// <summary>Where meaning comes from (section <c>Search:Embeddings</c>).</summary>
public sealed class EmbeddingOptions
{
    /// <summary>Ollama's address, e.g. <c>http://localhost:11434</c>. Empty: no embedder.</summary>
    public string Endpoint { get; set; } = "";

    /// <summary>
    /// The model, as Ollama names it. A multilingual one (bge-m3 class) is needed for Arabic. Changing it means a rebuild
    /// of the index (the old vectors are of another model and are no longer compared).
    /// </summary>
    public string Model { get; set; } = "bge-m3";

    /// <summary>Put before a search text, for models trained with one (e5: <c>query: </c>). bge-m3 needs none.</summary>
    public string QueryPrefix { get; set; } = "";

    /// <summary>Put before an indexed text (e5: <c>passage: </c>).</summary>
    public string DocumentPrefix { get; set; } = "";

    /// <summary>The most characters of a post that are embedded as the post (its title, summary and the start of its text).</summary>
    public int MaxInputChars { get; set; } = 1500;

    /// <summary>The length of a passage (a piece of the text kept to ground a draft).</summary>
    public int PassageChars { get; set; } = 700;

    /// <summary>The most passages kept of a post.</summary>
    public int MaxPassages { get; set; } = 24;

    /// <summary>Texts sent to the model in one call while indexing.</summary>
    public int BatchSize { get; set; } = 8;

    /// <summary>A call of the background lane (indexing) gives up after this; the document is then indexed without a vector.</summary>
    public int CallTimeoutSeconds { get; set; } = 30;

    /// <summary>A search text's embedding gives up after this, and the search is answered by BM25 alone.</summary>
    public int QueryTimeoutSeconds { get; set; } = 5;

    /// <summary>The least pause between two background calls: the GPU is shared with the studio's models.</summary>
    public int BackgroundPauseMs { get; set; } = 250;

    /// <summary>A background call that takes longer than this means the GPU is busy: the pause doubles, up to <see cref="MaxPauseMs"/>.</summary>
    public int SlowCallMs { get; set; } = 2000;

    public int MaxPauseMs { get; set; } = 30_000;

    /// <summary>After a search embedded its text, background calls wait this long: someone is using the studio now.</summary>
    public int YieldAfterQueryMs { get; set; } = 2000;

    public bool Enabled => !string.IsNullOrWhiteSpace(Endpoint) && !string.IsNullOrWhiteSpace(Model);
}

/// <summary>Published tournaments in the index (section <c>Search:Tournaments</c>).</summary>
public sealed class TournamentOptions
{
    /// <summary>Index published tournaments, found through the same gateway (<see cref="SearchOptions.ApiBaseUrl"/>). A tenant without the module has none, and nothing changes for it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Where the site shows them: a hit's address is <c>/{language}/{PathPrefix}/{id}</c>, as <c>Site:Tournaments:Prefix</c> of
    /// Module.Site (default <c>tournaments</c>). Set both together.
    /// </summary>
    public string PathPrefix { get; set; } = "tournaments";

    /// <summary>
    /// Index each team's page within a tournament too (kind <c>team</c>, address <c>/{language}/{PathPrefix}/{id}/teams/{teamId}</c>),
    /// so a search finds a team, or a player of its squad, by name. Off: only the tournaments.
    /// </summary>
    public bool IncludeTeams { get; set; } = true;

    /// <summary>The most teams indexed for one tournament (the first by id); a cup is far below it.</summary>
    public int MaxTeams { get; set; } = 200;
}

/// <summary>Listings on the market in the index (section <c>Search:RealEstate</c>).</summary>
public sealed class RealEstateOptions
{
    /// <summary>Index listings on the market, found through the same gateway (<see cref="SearchOptions.ApiBaseUrl"/>). A tenant without the module has none, and nothing changes for it.</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>
    /// Where the site shows them: a hit's address is <c>/{language}/{PathPrefix}/{id}</c>, as <c>Site:ModulePages:realestate:Prefix</c>
    /// of Module.Site (and <c>Seo:RealEstate:PathPrefix</c>). Set them together.
    /// </summary>
    public string PathPrefix { get; set; } = "properties";
}
