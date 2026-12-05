namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>
/// The events the module handles (the manifest's Subscriptions). They are Content's contract, named by type and read by
/// their JSON: the module references no package of Content's.
/// </summary>
public static class SearchEvents
{
    public const string PostPublished = "content.post-published.v1";
    public const string PostUpdated = "content.post-updated.v1";
    public const string PostUnpublished = "content.post-unpublished.v1";

    public static IReadOnlyList<string> Subscriptions { get; } = [PostPublished, PostUpdated, PostUnpublished];
}
