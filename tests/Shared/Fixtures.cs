using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;
using soft.square.net.WebApi.Modules.Search.UseCases;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.Tests;

/// <summary>A tenant scope with a fixed tenant.</summary>
public sealed class FixedTenant(string id) : ITenantContext
{
    public TenantInfo? Tenant => null;
    public string? ResolvedBy => "scope";
    public string? TenantId => id;
}

public static class Fixtures
{
    /// <summary>No embedding endpoint: the module as it was in S1, BM25 only.</summary>
    public static IEmbedder NoEmbedder { get; } = new Embedder(null, Options.Create(new SearchOptions()), TimeProvider.System, NullLoggerFactory.Instance);

    public static TenantIndex Index(string tenant, string prefix = "mb") =>
        new(new FixedTenant(tenant), Options.Create(new SearchOptions { IndexPrefix = prefix }));

    /// <summary>A published post as Content serves it in one language.</summary>
    public static PublishedPost Post(string publicId, string language, string title, string text, int id = 1,
        string? summary = null, string[]? languages = null, string original = "en", PublishedConcept[]? concepts = null,
        string[]? authors = null) => new()
    {
        Id = id,
        PublicId = publicId,
        Title = title,
        PostKind = "article",
        PublishedAt = new DateTimeOffset(2026, 11, 1, 9, 0, 0, TimeSpan.Zero),
        Language = language,
        OriginalLanguage = original,
        Languages = languages ?? [],
        CanonicalPath = $"/news/{publicId}",
        Concepts = concepts,
        Document = JsonSerializer.SerializeToElement(new
        {
            schemaId = "0f9a1c7e-0000-4000-8000-000000000001",
            content = new { author = authors ?? [], title, description = summary },
            children = new object[] { new { content = new { text = $"<p>{text}</p>" } } }
        })
    };
}
