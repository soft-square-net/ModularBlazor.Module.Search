using System.Text.Json;
using soft.square.net.WebApi.Contracts.Messaging;
using soft.square.net.WebApi.Modules.Search.UseCases.Indexing;

namespace soft.square.net.WebApi.Modules.Search.UseCases.Events;

/// <summary>
/// <c>content.post-published.v1</c>, <c>content.post-updated.v1</c> and <c>content.post-unpublished.v1</c>: what readers
/// get of a post changed. Of the event only the public id is read. A failure (Content or OpenSearch down) is thrown, so
/// the platform delivers the event again, and dead-letters it after that; a reindex repairs what was missed.
/// </summary>
public sealed class PublicationHandler(PostIndexer indexer) : IIntegrationEventHandler
{
    private sealed record Data(string? PublicId);

    public async Task HandleAsync(IntegrationEnvelope envelope, CancellationToken ct)
    {
        if (envelope.Data.Deserialize<Data>(ModuleJson.Web)?.PublicId is { Length: > 0 } publicId)
            await indexer.SyncAsync(publicId, ct);
    }
}
