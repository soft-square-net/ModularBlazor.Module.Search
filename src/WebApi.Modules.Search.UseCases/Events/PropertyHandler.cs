using System.Text.Json;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Events;

/// <summary>
/// <c>realestate.listing-*.v1</c> (changed, status-changed, and any later listing event with an <c>id</c>): what readers get of a
/// listing may have changed. Of the event only the id is read; the listing is read again, so a status that leaves the market
/// removes it. A failure is thrown, so the platform delivers the event again; a reindex repairs what was missed.
/// </summary>
public sealed class PropertyHandler(PropertyIndexer indexer) : IIntegrationEventHandler
{
    private sealed record Data(int Id);

    public async Task HandleAsync(IntegrationEnvelope envelope, CancellationToken ct)
    {
        if (envelope.Data.Deserialize<Data>(ModuleJson.Web)?.Id is > 0 and var id)
            await indexer.SyncAsync(id, WriteTarget.Live, ct);
    }
}
