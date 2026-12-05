namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>Module settings (section <c>Search</c>; defaults in the manifest, changed on the Host Modules page).</summary>
public sealed class SearchOptions
{
    /// <summary>The largest page a list or search returns.</summary>
    public int MaxPageSize { get; set; } = 100;
}
