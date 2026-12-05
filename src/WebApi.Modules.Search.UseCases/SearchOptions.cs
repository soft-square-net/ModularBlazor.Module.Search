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
}
