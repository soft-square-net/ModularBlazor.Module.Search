namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>Module.RealEstate did not answer as it should: nothing is removed from the index, and the work is retried.</summary>
public sealed class PropertiesUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>A listing on the market as RealEstate's anonymous feed tells it, in one language.</summary>
public sealed record PublishedProperty(int Id, string Title, string Summary, string Text, DateTimeOffset ModifiedAt);

public sealed record PublishedPropertyList(int Total, IReadOnlyList<int> Ids);

/// <summary>Module.RealEstate's anonymous public side (<c>/api/realestate/public</c>), for the tenant of the current scope.</summary>
public interface IPublishedProperties
{
    /// <summary>
    /// A listing in a language. Null when RealEstate says it is not on the market (a draft, closed, or gone).
    /// Throws <see cref="PropertiesUnavailableException"/> for anything else.
    /// </summary>
    Task<PublishedProperty?> GetAsync(int id, string language, CancellationToken ct);

    /// <summary>A page (from 1) of the listings on the market. A tenant without the module has none (empty list).</summary>
    Task<PublishedPropertyList> ListAsync(int page, int pageSize, CancellationToken ct);
}
