# ModularBlazor.Module.Search

Search: a runtime module of the [ModularBlazor](https://github.com/soft-square-net/ModularBlazor.Platform) platform
that makes an organisation's published posts searchable in Arabic and English. It keeps a content index in
OpenSearch (its own cluster, not the platform's logs stack), one index per tenant, and keeps it current from the
Content module's events. This is phase S1: indexing and BM25 ranking. Embeddings and hybrid search come later.

## What it does

| Method and route (under `/api/search`) | Permission | What it does |
| --- | --- | --- |
| `POST /query` `{ text, culture?, kind?, categoryId?, page?, pageSize? }` | `search.query` | Full-text search. With a `culture` (`ar`, `en`, ...) only that language; without one, all languages, one hit per post |
| `POST /related` `{ publicId \| postId, culture?, take? }` | `search.query` | Posts like this one: words in common (BM25 "more like this") and shared Keywords concepts |
| `POST /reindex` `{ cursor? }` | `search.admin` | One step of a rebuild; call again with the answer's `cursor` until it is null |

A hit's `title` and `snippet` are runs of text (`{ text, match }`), never markup. The Blazor client adds a
**Search** page (`/search`) with a language filter, highlighted results, related posts and the rebuild button, in
English and Arabic.

### What is indexed

Published posts only, one document per language: the title, summary, the text of the post's fields and blocks, and the
names of its Keywords concepts. The people a
post credits (author, editor, byline and the like) are indexed in a field of their own: a search finds them, but they are
not part of a snippet. An index made before this field existed gets it at the next write; run a rebuild to move the
names of already indexed posts out of their text. The module reads them from Content's anonymous endpoints
(`GET /api/content/public/{publicId}?culture=` and `GET /api/content/public`), so it can never hold more than any
reader may see. Drafts and library contents are not indexed.

- `content.post-published.v1`, `content.post-updated.v1` and `content.post-unpublished.v1` make the module read the
  post again and replace its documents (or remove them). Only the public id is read from an event.
- A rebuild indexes every post Content lists (posts that have an address), then removes whatever is no longer
  published. Searching keeps working during it.
- Concept names are there only when Content can read Keywords (its render service client is configured).

### Languages

Each text field is indexed as written but folded (case, accents, Arabic diacritics, alef forms, digits), with Arabic
light stemming (`.ar`) and with English stemming (`.en`). When exact words find fewer than three posts, the search
runs again allowing typos. Newer posts rank a little higher.

### Tenants

Each tenant has its own index behind the alias `{IndexPrefix}-{tenant}-docs` (index `...-v1`). The alias comes only
from the tenant of the current request or event, never from a request's values. A tenant id that an index name cannot
hold as it is gets a hash suffix, so two tenants never share an alias.

## Settings

Set on the Host Modules page, or as `Modules:Settings:search:{key}`:

| Key | Default | |
| --- | --- | --- |
| `Search:OpenSearchUrl` | `http://localhost:9200` | The content cluster. A user and password in the URL become basic authentication; treat the value as a secret |
| `Search:IndexPrefix` | `mb` | Keeps environments apart on a shared cluster |
| `Search:ApiBaseUrl` | `http://localhost:5080` | The gateway Content is reached through |
| `Search:MaxPageSize` | `50` | |
| `Search:ReindexBatchSize` | `50` | Posts per rebuild step |

## Running OpenSearch

- Use a cluster of its own, apart from the logs stack. Tested with OpenSearch 3.9.0; no plugins are needed.
- In production keep the security plugin on, use TLS, and give the module a user limited to indices `{prefix}-*`.
- Size the heap for the corpus (half the machine's memory at most).
- The index is derived data: after losing it, or restoring an old snapshot, run a rebuild. Snapshots only save the
  time a rebuild takes.
- When the cluster is down, searches answer 503 and events are retried, then dead-lettered. Rebuild afterwards.
- A change of mappings or analyzers (`IndexDefinition.MappingVersion`) needs a new index. S1 has no alias swap yet:
  delete the tenant's index and rebuild.

## Layout

```
src/Search.Indexing/                           BCL only: index names, mappings and analyzers, queries, the OpenSearch client
src/WebApi.Modules.Search.UseCases/            indexing on events, rebuild, query and related
src/WebApi.Modules.Search.Infrastructure/      SearchDbContext (integration inbox only), the HTTP client of Content
src/WebApi.Modules.Search.Web/                 entry assembly: manifest, routes, endpoints
src/openapi/search.json                        the module's OpenAPI document
src/WebApi.Modules.Search.Client/              typed API client generated from it (a hidden client module)
src/Module.Search/                             Blazor client module: the Search page
tests/                                         unit tests, and integration tests against a real OpenSearch
playground/                                    Aspire AppHost: platform, OpenSearch, this module and Content
docs/clean-architecture.md                     layers and dependency rules
```

## Building and testing

```powershell
dotnet build
```

```powershell
dotnet test
```

The integration tests (both languages, tenant isolation, related, rebuild, module unload) need a disposable
OpenSearch and are skipped without one:

```powershell
docker run --rm -d --name search-test-os -p 127.0.0.1:9200:9200 -e discovery.type=single-node -e DISABLE_SECURITY_PLUGIN=true -e DISABLE_INSTALL_DEMO_CONFIG=true opensearchproject/opensearch:3.9.0
```

```powershell
$env:SEARCH_TEST_OPENSEARCH = "http://localhost:9200"; dotnet test
```

The platform packages come from the soft-square-net GitHub Packages feed, which needs a token to restore even though
the packages are public: create a personal access token (classic) with `read:packages` and put it in the environment
as `GITHUB_PACKAGES_TOKEN` (`NuGet.Config` reads it). The platform version is pinned in `global.json` (and in
`tests/Directory.Build.props`).

Migrations and the OpenAPI document are made with the scripts of a
[ModularBlazor.Platform](https://github.com/soft-square-net/ModularBlazor.Platform) checkout:

```powershell
./src/WebApi/scripts/Add-Migration.ps1 -Project <this repo>/src/WebApi.Modules.Search.Infrastructure -Name <Name> -MigrationsDir Data/Migrations -Namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Data.Migrations
```

```powershell
./src/WebApi/scripts/Export-ModuleOpenApi.ps1 -Project <this repo>/src/WebApi.Modules.Search.Web -ModuleId search -Output <this repo>/src/openapi/search.json
```

## Installing

Install the Content module (and DynamicFields, which Content needs) first. The server part is the build output of
`WebApi.Modules.Search.Web`: zip it, upload it on the Host Modules page and activate it. Upload the client parts on
the Client Modules page, the API client first (`soft.square.net.WebApi.Modules.Search.Client.dll`, then
`soft.square.net.Module.Search.dll`). Then set `Search:OpenSearchUrl` and, if posts were published before, run a
rebuild.

## Developing

`playground/` is a small Aspire AppHost: PostgreSQL, OpenSearch, the identity service, one WebApi and the Blazor
client, with this module, Content and DynamicFields in it. It builds the platform from a
[ModularBlazor.Platform](https://github.com/soft-square-net/ModularBlazor.Platform) checkout next to this repo
(`Platform`; another location: `--property:PlatformRoot=<path>/`) and loads the other two modules from their own
checkouts next to it (`Module.Content`, `Module.DynamicFields`, each built with `dotnet build`; other locations:
`Playground__Content`, `Playground__DynamicFields`). It uses the platform lab's ports (5090, 5080, 5070), so stop
the lab and any other playground first.

```powershell
dotnet run --project playground --launch-profile dev
```

Sign in on http://localhost:5070 as `acme-admin@modular.local` (tenant `acme`; dev passwords are in the platform's
`appsettings.Development.json`). A first post needs a few things: install the `post.article` starter field in
DynamicFields (Content sees it within a minute), add a press and a category in Content, then write the post, take it
through review and publish it. Open **Search**.

Data stays in the Docker volumes `search-playground-data` and `search-playground-opensearch`, and in
`playground/.data`.

## Branches

Trunk-based: `main` always builds an installable module; short-lived `feat/...` and `fix/...` branches; a release is
a tag such as `v1.2.0`.
