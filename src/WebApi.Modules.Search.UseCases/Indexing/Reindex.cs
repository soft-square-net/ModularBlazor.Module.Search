using Microsoft.Extensions.Options;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

/// <summary>
/// One step of rebuilding the tenant's index (an admin calls it again with the answer's cursor until there is none):
/// first every post Content lists as published is indexed, then every document the run did not touch is checked, which
/// removes posts no longer published. The index stays searchable throughout, and events keep applying.
/// </summary>
/// <param name="Cursor">Null to start; else the last answer's.</param>
public sealed record ReindexCommand(string? Cursor = null) : ICommand<Result<ReindexStep>>;

/// <param name="Cursor">The next call's; null when the run is done.</param>
/// <param name="Indexed">Posts written by this step.</param>
/// <param name="Removed">Posts removed by this step.</param>
public sealed record ReindexStep(string? Cursor, int Indexed, int Removed);

public sealed class ReindexHandler(IPublishedContent content, ISearchIndex index, TenantIndex tenant, PostIndexer indexer,
    TimeProvider clock, IOptions<SearchOptions> options) : ICommandHandler<ReindexCommand, Result<ReindexStep>>
{
    private const string Listing = "list";
    private const string Pruning = "prune";

    public async ValueTask<Result<ReindexStep>> Handle(ReindexCommand command, CancellationToken ct)
    {
        // The cursor is "{phase}:{page}:{when the run started, in ticks}".
        var (phase, page, started) = (Listing, 1, clock.GetUtcNow().UtcTicks);
        if (!string.IsNullOrEmpty(command.Cursor))
        {
            var parts = command.Cursor.Split(':');
            if (parts.Length != 3 || parts[0] is not (Listing or Pruning) || !int.TryParse(parts[1], out page) || page < 1
                || !long.TryParse(parts[2], out started) || started < 0 || started > DateTimeOffset.MaxValue.UtcTicks)
                return Result<ReindexStep>.Invalid(new ValidationError(nameof(command.Cursor), "Not a reindex cursor."));
            phase = parts[0];
        }

        var size = Math.Clamp(options.Value.ReindexBatchSize, 1, 500);
        try
        {
            await index.EnsureAsync(tenant.Alias, ct);
            IReadOnlyList<string> ids;
            var more = false;
            if (phase == Listing)
            {
                var list = await content.ListAsync(page, size, ct);
                ids = list.Items.Select(i => i.PublicId).ToList();
                more = (long)page * size < list.Total && list.Items.Count > 0;
            }
            else ids = await index.StalePostsAsync(tenant.Alias, new DateTimeOffset(started, TimeSpan.Zero), size, ct);

            int indexed = 0, removed = 0;
            foreach (var id in ids)
                if (await indexer.SyncAsync(id, ct)) indexed++;
                else removed++;

            var next = phase == Listing
                ? more ? $"{Listing}:{page + 1}:{started}" : $"{Pruning}:1:{started}"
                : ids.Count > 0 ? $"{Pruning}:1:{started}" : null;
            return new ReindexStep(next, indexed, removed);
        }
        catch (SearchUnavailableException)
        {
            return Result<ReindexStep>.Unavailable("OpenSearch is not available right now. Try again shortly.");
        }
        catch (ContentUnavailableException e)
        {
            return Result<ReindexStep>.Unavailable(e.Message);
        }
    }
}
