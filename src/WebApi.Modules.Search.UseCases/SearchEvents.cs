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

    /// <summary>Module.Tournament's contract (read by its JSON as well): a tournament was published, taken down, or changed while published.</summary>
    public const string TournamentPublished = "tournament.tournament-published.v1";
    public const string TournamentUnpublished = "tournament.tournament-unpublished.v1";
    public const string TournamentChanged = "tournament.tournament-changed.v1";

    /// <summary>Module.RealEstate's contract: every listing event (changed, status-changed, ...) carries the listing's <c>id</c>.</summary>
    public const string AnyListingEvent = "realestate.listing-*.v1";

    public static IReadOnlyList<string> PostEvents { get; } = [PostPublished, PostUpdated, PostUnpublished];
    public static IReadOnlyList<string> TournamentEvents { get; } = [TournamentPublished, TournamentUnpublished, TournamentChanged];

    public static IReadOnlyList<string> Subscriptions { get; } = [.. PostEvents, .. TournamentEvents, AnyListingEvent];
}
