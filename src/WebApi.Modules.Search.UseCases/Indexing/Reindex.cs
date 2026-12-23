using System.Text.Json.Nodes;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Search.UseCases.Embedding;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// One step of rebuilding the tenant's index (an admin calls it again with the answer's cursor until there is none). The
/// rebuild fills a new index behind the live one, with the current mapping and the current embedding model: every post
/// Content lists as published is indexed into it, then the alias moves to it in one step. Searches keep using the live index
/// until then; what events write meanwhile goes to both, so nothing is lost. Changing the embedding model, or enabling
/// embeddings, needs exactly this, and no search stops while it runs.
/// </summary>
/// <param name="Cursor">Null to start a new rebuild (dropping one that was abandoned); else the last answer's.</param>
public sealed record ReindexCommand(string? Cursor = null) : ICommand<Result<ReindexStep>>;

/// <param name="Cursor">The next call's; null when the rebuild is done and the alias has moved.</param>
/// <param name="Indexed">Posts written by this step.</param>
/// <param name="Removed">Posts that turned out not to be published any more.</param>
public sealed record ReindexStep(string? Cursor, int Indexed, int Removed);

public sealed class ReindexHandler(IPublishedContent content, IPublishedTournaments tournaments, TournamentIndexer tournamentIndexer, IPublishedProperties properties, PropertyIndexer propertyIndexer, ISearchIndex index, TenantIndex tenant, PostIndexer indexer, IEmbedder embedder,
    VectorSupport support, TimeProvider clock, IOptions<SearchOptions> options) : ICommandHandler<ReindexCommand, Result<ReindexStep>>
{
    private const string Listing = "list";
    private const string Tournaments = "tour";
    private const string Properties = "prop";
    private const string Swapping = "swap";

    /// <summary>Content's list is paged by number, so an unpublished post shifts the rest and a step can skip one: the rebuild lists again, up to this many times, until the new index holds every post Content lists.</summary>
    private const int MaxPasses = 3;

    public async ValueTask<Result<ReindexStep>> Handle(ReindexCommand command, CancellationToken ct)
    {
        // The cursor is "{phase}:{page}:{when the run started, in ticks}:{pass}".
        var (phase, page, started, pass) = (Listing, 1, clock.GetUtcNow().UtcTicks, 1);
        var starting = string.IsNullOrEmpty(command.Cursor);
        if (!starting)
        {
            var parts = command.Cursor!.Split(':');
            if (parts.Length != 4 || parts[0] is not (Listing or Tournaments or Properties or Swapping) || !int.TryParse(parts[1], out page) || page < 1
                || !long.TryParse(parts[2], out started) || started < 0 || started > DateTimeOffset.MaxValue.UtcTicks
                || !int.TryParse(parts[3], out pass) || pass is < 1 or > MaxPasses)
                return Result<ReindexStep>.Invalid(new ValidationError(nameof(command.Cursor), "Not a reindex cursor."));
            phase = parts[0];
        }

        var alias = tenant.Alias;
        var size = Math.Clamp(options.Value.ReindexBatchSize, 1, 500);
        try
        {
            if (starting)
            {
                EmbeddingSpec? vectors = null;
                if (embedder.Enabled)
                {
                    vectors = await embedder.SpecAsync(ct, fresh: true);
                    if (vectors is null)
                        return Result<ReindexStep>.Unavailable(
                            "The embedding model does not answer, so the new index would have no vectors. Start the model, or clear Search:Embeddings:Endpoint to rebuild without them.");
                }
                await index.BeginRebuildAsync(alias, vectors, ct);
            }
            else if (await index.StateAsync(IndexNames.Next(alias), ct) is null)
                return Result<ReindexStep>.Invalid(new ValidationError(nameof(command.Cursor), "The rebuild is no longer running; start it again."));

            if (phase == Swapping)
            {
                // Is every post Content lists in the new index? If not (a shifted page), list once more.
                if (pass < MaxPasses && await PostsAsync(IndexNames.Next(alias), ct) < (await content.ListAsync(1, 1, ct)).Total)
                    return new ReindexStep($"{Listing}:1:{started}:{pass + 1}", 0, 0);
                await index.FinishRebuildAsync(alias, ct);
                support.Forget(alias);
                return new ReindexStep(null, 0, 0);
            }

            if (phase == Tournaments)
            {
                // Published tournaments (Module.Tournament), after the posts: a tenant without the module has none.
                var tournamentList = options.Value.Tournaments.Enabled ? await tournaments.ListAsync(page, size, ct) : new PublishedTournamentList(0, []);
                int tournamentsIndexed = 0, tournamentsRemoved = 0;
                foreach (var id in tournamentList.Ids)
                    if (await tournamentIndexer.SyncAsync(id, WriteTarget.Next, ct)) tournamentsIndexed++;
                    else tournamentsRemoved++;
                var moreTournaments = (long)page * size < tournamentList.Total && tournamentList.Ids.Count > 0;
                return new ReindexStep(moreTournaments ? $"{Tournaments}:{page + 1}:{started}:{pass}" : $"{Properties}:1:{started}:{pass}", tournamentsIndexed, tournamentsRemoved);
            }

            if (phase == Properties)
            {
                // Listings on the market (Module.RealEstate), after the tournaments: a tenant without the module has none.
                var propertyList = options.Value.RealEstate.Enabled ? await properties.ListAsync(page, size, ct) : new PublishedPropertyList(0, []);
                int propertiesIndexed = 0, propertiesRemoved = 0;
                foreach (var id in propertyList.Ids)
                    if (await propertyIndexer.SyncAsync(id, WriteTarget.Next, ct)) propertiesIndexed++;
                    else propertiesRemoved++;
                var moreProperties = (long)page * size < propertyList.Total && propertyList.Ids.Count > 0;
                return new ReindexStep(moreProperties ? $"{Properties}:{page + 1}:{started}:{pass}" : $"{Swapping}:1:{started}:{pass}", propertiesIndexed, propertiesRemoved);
            }

            var list = await content.ListAsync(page, size, ct);
            int indexed = 0, removed = 0;
            foreach (var entry in list.Items)
                if (await indexer.SyncAsync(entry.PublicId, WriteTarget.Next, ct)) indexed++;
                else removed++;

            var more = (long)page * size < list.Total && list.Items.Count > 0;
            return new ReindexStep(more ? $"{Listing}:{page + 1}:{started}:{pass}" : $"{Tournaments}:1:{started}:{pass}", indexed, removed);
        }
        catch (SearchUnavailableException)
        {
            return Result<ReindexStep>.Unavailable("OpenSearch is not available right now. Try again shortly.");
        }
        catch (ContentUnavailableException e)
        {
            return Result<ReindexStep>.Unavailable(e.Message);
        }
        catch (TournamentsUnavailableException e)
        {
            return Result<ReindexStep>.Unavailable(e.Message);
        }
        catch (PropertiesUnavailableException e)
        {
            return Result<ReindexStep>.Unavailable(e.Message);
        }
        catch (EmbeddingUnavailableException e)
        {
            return Result<ReindexStep>.Unavailable(e.Message + " Call the step again when it is back.");
        }
    }

    /// <summary>How many different posts an index holds (counted by public id, one per language document).</summary>
    private async Task<long> PostsAsync(string alias, CancellationToken ct)
    {
        using var answer = await index.SearchAsync(alias, new JsonObject
        {
            ["size"] = 0,
            // Posts only: a tournament or a listing is not one of the posts Content lists.
            ["query"] = new JsonObject { ["bool"] = new JsonObject { ["must_not"] = new JsonArray {
                new JsonObject { ["term"] = new JsonObject { ["kind"] = TournamentIndexer.Kind } },
                new JsonObject { ["term"] = new JsonObject { ["kind"] = TournamentIndexer.TeamKind } },
                new JsonObject { ["term"] = new JsonObject { ["kind"] = PropertyIndexer.Kind } } } } },
            ["aggs"] = new JsonObject { ["posts"] = new JsonObject { ["cardinality"] = new JsonObject { ["field"] = "publicId", ["precision_threshold"] = 40000 } } }
        }, ct);
        return answer is null ? 0 : answer.RootElement.GetProperty("aggregations").GetProperty("posts").GetProperty("value").GetInt64();
    }
}
