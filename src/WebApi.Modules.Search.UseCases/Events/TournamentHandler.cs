using System.Text.Json;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Events;

/// <summary>
/// <c>tournament.tournament-published.v1</c>, <c>...-unpublished.v1</c> and <c>...-changed.v1</c>: what readers get of a
/// tournament changed. Of the event only the id is read; the tournament is read again. A failure is thrown, so the platform
/// delivers the event again; a reindex repairs what was missed.
/// </summary>
public sealed class TournamentHandler(TournamentIndexer indexer) : IIntegrationEventHandler
{
    private sealed record Data(int Id);

    public async Task HandleAsync(IntegrationEnvelope envelope, CancellationToken ct)
    {
        if (envelope.Data.Deserialize<Data>(ModuleJson.Web)?.Id is > 0 and var id)
            await indexer.SyncAsync(id, WriteTarget.Live, ct);
    }
}
