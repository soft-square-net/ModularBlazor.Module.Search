using System.Text.Json;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>Content did not answer as it should: nothing is removed from the index, and the work is retried.</summary>
public sealed class ContentUnavailableException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>What Content serves of a published post (<c>GET /api/content/public/{publicId}?culture=</c>).</summary>
public sealed record PublishedPost
{
    public int Id { get; init; }
    public string PublicId { get; init; } = "";
    public string Title { get; init; } = "";
    public string PostKind { get; init; } = "";
    public string? CategoryId { get; init; }
    public DateTimeOffset PublishedAt { get; init; }
    public JsonElement Document { get; init; }
    /// <summary>The languages the post is translated into.</summary>
    public IReadOnlyList<string>? Languages { get; init; }
    /// <summary>The language of this answer.</summary>
    public string? Language { get; init; }
    public string? OriginalLanguage { get; init; }
    public string? CanonicalPath { get; init; }
    public string? Body { get; init; }
    /// <summary>The Keywords concepts the post names; null when Content could not read them.</summary>
    public IReadOnlyList<PublishedConcept>? Concepts { get; init; }
}

public sealed record PublishedConcept(string Id, IReadOnlyList<PublishedConceptNames>? Labels);

public sealed record PublishedConceptNames(string Language, string Name, IReadOnlyList<string>? Alternates);

public sealed record PublishedList(int Total, IReadOnlyList<PublishedListEntry> Items);

public sealed record PublishedListEntry(string PublicId);

/// <summary>Content's anonymous side, for the tenant of the current scope.</summary>
public interface IPublishedContent
{
    /// <summary>
    /// The post's published version in a language (null: its own). Null when Content says there is no such published post.
    /// Throws <see cref="ContentUnavailableException"/> for anything else.
    /// </summary>
    Task<PublishedPost?> GetAsync(string publicId, string? culture, CancellationToken ct);

    /// <summary>A page (from 1) of the published posts that have an address, oldest first.</summary>
    Task<PublishedList> ListAsync(int page, int pageSize, CancellationToken ct);
}
