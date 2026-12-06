using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Query;

/// <summary>How the tenant's index and the embedder stand: for the admin deciding whether to rebuild.</summary>
public sealed record SearchStatusQuery : IQuery<Result<SearchStatus>>;

/// <param name="Indexed">Whether the tenant has an index.</param>
/// <param name="Generation">The live index's generation (grows with every rebuild).</param>
/// <param name="Mode"><c>hybrid</c> when searches use vectors, else <c>bm25</c>.</param>
/// <param name="IndexModel">The model the live index holds vectors of; null when it holds none.</param>
/// <param name="EmbedderModel">The configured model; null when no embedder is configured.</param>
/// <param name="RebuildNeeded">True when the index lacks vectors of the configured model (or holds some that are not wanted): rebuild it.</param>
/// <param name="Rebuilding">A rebuild has an index of its own filling behind the live one.</param>
/// <param name="Documents">Posts' documents (one per language), without passages.</param>
/// <param name="Vectors">Of those, how many have a vector.</param>
public sealed record SearchStatus(bool Indexed, int Generation, string Mode, string? IndexModel, int? IndexDimensions, string? EmbedderModel,
    string? EmbedderError, bool RebuildNeeded, bool Rebuilding, long Documents, long Vectors, long Passages);

public sealed class SearchStatusHandler(ISearchIndex index, TenantIndex tenant, IEmbedder embedder) : IQueryHandler<SearchStatusQuery, Result<SearchStatus>>
{
    public async ValueTask<Result<SearchStatus>> Handle(SearchStatusQuery query, CancellationToken ct)
    {
        try
        {
            var alias = tenant.Alias;
            var state = await index.StateAsync(alias, ct);
            var rebuilding = await index.StateAsync(IndexNames.Next(alias), ct) is not null;
            if (state is null)
                return new SearchStatus(false, 0, SearchModes.Bm25, null, null, embedder.Model, embedder.LastError, embedder.Enabled, rebuilding, 0, 0, 0);
            var posts = Json(new JsonObject { ["bool"] = new JsonObject { ["must_not"] = new JsonArray(Term("docType", SearchDocument.Passage)) } });
            var documents = await index.CountAsync(alias, posts, ct);
            var vectors = await index.CountAsync(alias, Json(new JsonObject
            {
                ["bool"] = new JsonObject { ["must_not"] = new JsonArray(Term("docType", SearchDocument.Passage)), ["filter"] = new JsonArray(Exists("embedding")) }
            }), ct);
            var passages = await index.CountAsync(alias, Json(Term("docType", SearchDocument.Passage)), ct);
            var uses = embedder.Enabled && state.Vectors?.Model == embedder.Model;
            var needed = embedder.Enabled ? state.Vectors?.Model != embedder.Model : state.Vectors is not null;
            return new SearchStatus(true, state.Generation, uses ? SearchModes.Hybrid : SearchModes.Bm25, state.Vectors?.Model, state.Vectors?.Dimensions,
                embedder.Model, embedder.LastError, needed, rebuilding, documents, vectors, passages);
        }
        catch (SearchUnavailableException)
        {
            return Result<SearchStatus>.Unavailable("Search is not available right now. Try again shortly.");
        }
    }

    private static JsonObject Json(JsonObject query) => new() { ["query"] = query };

    private static JsonObject Term(string field, string value) => new() { ["term"] = new JsonObject { [field] = value } };

    private static JsonObject Exists(string field) => new() { ["exists"] = new JsonObject { ["field"] = field } };
}
