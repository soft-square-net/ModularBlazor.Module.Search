# Clean Architecture in this module

This module follows [Ardalis Clean Architecture](https://github.com/ardalis/CleanArchitecture), adapted to what a
ModularBlazor runtime module is: an assembly set that the host loads into a collectible load context, maps under
`/api/search`, and can unload again. The layout comes from the platform's Content module.

## The layers

Search keeps no aggregates: its data is an index derived from what Content publishes. So there is no Core project;
`Search.Indexing`, which knows only the BCL, holds what the index is.

```
src/
  Search.Indexing/                       plain library: IndexNames, IndexDefinition (mappings, analyzers), SearchQuery,
                                         SearchDocument, ISearchIndex and OpenSearchClient
  WebApi.Modules.Search.UseCases/        UseCases   (ModuleLayer Application)
    TenantIndex.cs                           the only place a tenant becomes an index name
    Events/PublicationHandler.cs             the content.post-* events
    Indexing/                                PostIndexer, PostText, Reindex, IPublishedContent
    Query/                                   SearchPosts, RelatedPosts
  WebApi.Modules.Search.Infrastructure/  Infrastructure
    Data/SearchDbContext.cs                  the integration inbox and outbox only
    Http/                                    ContentHttp, ModuleHttp
    InfrastructureServiceExtensions.cs       AddInfrastructureServices()
  WebApi.Modules.Search.Web/             Web: the entry assembly and composition root (ModuleLayer Module)
    SearchModule.cs                          IRuntimeModule: manifest, permissions, settings, ConfigureServices
    SearchRoutes.cs Endpoints/               the route table; one endpoint class per route
tests/
  WebApi.Modules.Search.UnitTests/        names, text extraction, handlers with NSubstitute
  WebApi.Modules.Search.IntegrationTests/ a real OpenSearch: both languages, tenants, related, rebuild, unload
```

`Search.Indexing` is kept free of the platform so that another consumer of the index (the public Readers search) can
share its analysis later.

## Dependency rules

- Search.Indexing references nothing. UseCases references it only.
- Infrastructure references UseCases (it implements `IPublishedContent`) and registers `ISearchIndex`.
- Web references UseCases and Infrastructure and is the only place that wires them together (`ServiceConfigs`).
- Endpoints contain no logic: bind the request, `ISender.Send` a command or query, map the `Result` to HTTP.
- Only `TenantIndex` builds an index name; a request can never name one.
- Callers never send query syntax to OpenSearch: `SearchQuery` builds every query from checked values.

### Rules that come from the platform

- **No module type in a host-wide cache.** Do not inject `ILogger<T>` with a module type `T` (the host's logger
  factory caches by type): take `ILoggerFactory` and create the logger by name, as `LoggingBehavior` does. Register
  module services in `ConfigureServices` (the module's own container), never in the host's.
- **Host-shared packages are compile-only.** The Module SDK references WebApi.Contracts, SharedKernel, Data, EF Core,
  Ardalis.Specification and Carter with `ExcludeAssets=runtime`; the host provides them. Never ship a copy.
- **Private packages are fine when they keep no host-side state.** Mediator (source-generated: its handler table is
  code in the Web assembly) and Ardalis.Result are copied into the module output and unload with it. Avoid packages
  the host already ships (FluentValidation, for example): the module would share the host's copy and its caches.
- **Only the entry assembly is scanned.** The runtime maps the `ICarterModule` types of the assembly that holds the
  `IRuntimeModule`, which is Web, so endpoints live there.
- **Check that it unloads.** After the module has served requests, `POST /api/admin/modules/search/unload` and
  then `GET /api/admin/modules/unloading` should come back empty within a few seconds.
- **No runtime-wide serializer caches.** Deserialize module types with `ModuleJson.Web` (or a static of the module),
  never `JsonSerializerOptions.Web`.
- **No `IHttpClientFactory`** in the module's own container: its timers keep the module alive; use `ModuleHttp`.

## Changing the index

A change of mappings or analyzers raises `IndexDefinition.MappingVersion`. Existing tenants keep their old index until
it is deleted and rebuilt (an alias swap is later work).
