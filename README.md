# ModularBlazor.Module.Search

Search: a runtime module of the [ModularBlazor](https://github.com/soft-square-net/ModularBlazor.Platform) platform
that makes an organisation's published posts searchable in Arabic and English. It keeps a content index in
OpenSearch (its own cluster, not the platform's logs stack), one index per tenant, and keeps it current from the
Content module's events. Phase S2 adds embeddings: with an embedding model configured, search and related posts fuse BM25 with a nearest-by-meaning
search (hybrid), and `similar-text` finds passages and posts like a draft for the AI's compose grounding. Without a model
the module works exactly as in S1 (BM25 only).

## What it does

| Method and route (under `/api/search`) | Permission | What it does |
| --- | --- | --- |
| `POST /query` `{ text, culture?, kind?, categoryId?, page?, pageSize? }` | `search.query` | Full-text search. With a `culture` (`ar`, `en`, ...) only that language; without one, all languages, one hit per post |
| `POST /related` `{ publicId \| postId, culture?, take?, mode? }` | `search.query` | Posts like this one: words in common (BM25 "more like this"), shared Keywords concepts and, in hybrid mode, the nearest by meaning |
| `POST /similar-text` `{ text, culture?, maxPassages?, maxPosts?, maxPassageChars?, maxTotalChars? }` | `search.query` | Passages and posts like a draft's text, capped in count and size, for grounding; see [Similar text](#similar-text) |
| `GET /status` | `search.admin` | The mode (bm25 or hybrid), the configured model, the model the live index holds and whether a rebuild is needed |
| `POST /reindex` `{ cursor? }` | `search.admin` | One step of a rebuild into a new index; call again with the answer's `cursor` until it is null, and the alias then moves to the new index |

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

### Tournaments

Published tournaments of Module.Tournament are indexed too, so a search finds a tournament by its name, its teams or its sport.
The module reads each one from Tournament's anonymous public page (`GET /api/tournament/public/tournaments/{id}?lang=`, through
the same gateway), in Arabic and in English (one document when the two names are the same), and keeps the text of the page
(teams, tables, fixtures; no HTML). A hit has kind `tournament`, public id `tournament-{id}`, post id 0 (so related-posts
lookups by post id never meet it) and the address `/{language}/{Search:Tournaments:PathPrefix}/{id}`; set the prefix to
Module.Site's `Site:Tournaments:Prefix`.

Each team of a tournament is indexed with it (`Search:Tournaments:IncludeTeams`, on by default), so a search finds a team, or a
player of its squad, by name. The module reads the team ids from the tournament's public page (`teams`) and each team's page
from `GET /api/tournament/public/tournaments/{id}/teams/{teamId}?lang=`. A hit has kind `team`, public id
`tournament-{id}-team-{teamId}`, post id 0, the team's name as title, the tournament's name as summary, the squad's names as the
text, and the address `/{language}/{PathPrefix}/{id}/teams/{teamId}`. A team that left the tournament, and all of them when the
tournament is taken down, are removed when the tournament is read again. At most `Search:Tournaments:MaxTeams` (200) teams a
tournament. Needs a Tournament that gives `teams` on its public page (Module.Tournament after PR #30); with an older one no
team is indexed and nothing else changes.

- `tournament.tournament-published.v1`, `...-unpublished.v1` and `...-changed.v1` make the module read the tournament again
  and replace its documents, or remove them when it is a draft or gone. Only the id is read from an event.
- A rebuild indexes the tournaments after the posts. A tenant without the module has none (the gateway's own 404 is not taken
  for "no such tournament": it never empties the index). `Search:Tournaments:Enabled` = `false` turns all of this off and the
  next rebuild leaves them out.
- Not done: a tournament matches only when it is published and has a name; results change its page, but only the three events
  above refresh the index, so a score or a table shows in search after the next change event or rebuild, not at once. The same
  goes for a squad: Tournament raises no event when a squad changes, so a new player shows in search after the next change of
  the tournament or a rebuild.
- Not tried against a real OpenSearch or a running Tournament module: the tests use stubs.

### Listings (real estate)

Listings on the market of Module.RealEstate are indexed too, so a search finds a flat by its title, its district or its text.
The module reads each one from RealEstate's anonymous feed (`GET /api/realestate/public/listings/{id}?lang=`, through the same
gateway), in Arabic and in English (one document when the two titles are the same). A hit has kind `property`, public id
`listing-{id}`, post id 0 (so related-posts lookups by post id never meet it) and the address
`/{language}/{Search:RealEstate:PathPrefix}/{id}`; set the prefix to `Site:ModulePages:realestate:Prefix` of Module.Site (and
`Seo:RealEstate:PathPrefix`). The feed carries no owner, agent or buyer data, so none is indexed.

- `realestate.listing-*.v1` (changed, status-changed) make the module read the listing again and replace its documents, or
  remove them when it is not on the market any more (a draft, closed, withdrawn, deleted). Only the id is read from an event.
- A rebuild indexes the listings after the tournaments. A tenant without the module has none (the gateway's own 404 is not taken
  for "no such listing": it never empties the index). `Search:RealEstate:Enabled` = `false` turns all of this off and the next
  rebuild leaves them out.
- Not done: a listing is found by its title, summary and text only; price, rooms and area are not searchable here (use the
  RealEstate search page for those). Not tried against a real OpenSearch or a running RealEstate module: the tests use stubs.

### Languages

Each text field is indexed as written but folded (case, accents, Arabic diacritics, alef forms, digits), with Arabic
light stemming (`.ar`) and with English stemming (`.en`). When exact words find fewer than three posts, the search
runs again allowing typos. Newer posts rank a little higher.

### Embeddings and hybrid search

Set `Search:Embeddings:Endpoint` to an Ollama (the default model is `bge-m3`, which reads Arabic and English alike;
`ollama pull bge-m3`). The module reads vectors through a `Microsoft.Extensions.AI` `IEmbeddingGenerator`; leave the
endpoint empty and nothing below happens.

- Each post's document holds one vector of its title, summary, keywords and the start of its text; its text is also cut
  into passages (about `PassageChars` characters, at most `MaxPassages`), each with a vector of its own. Passages are
  documents of the same index (`docType: passage`) that post queries never return.
- A search runs BM25 and a nearest-vectors search (cosine, HNSW) and fuses the two rankings with reciprocal rank fusion
  (`VectorWeight` weighs the vector side; `HybridDepth` is how deep each list goes). A hit has no score to show, only
  its place.
- Hybrid is used only when the live index holds vectors of the configured model. After a change of model, or on an
  index made without vectors, queries stay BM25 until the index is rebuilt; the Library page and `GET /status` say so.
- When the model does not answer, a query falls back to BM25 and indexing writes documents without vectors; a rebuild
  adds them. **Existing indexes need "Rebuild the index" after this version** (version 1 indexes keep working as BM25).
- A rebuild never writes a document without its vector into the new index: if the model stops answering, the step fails
  and can be repeated.
- The module runs inside the host and shares the one GPU with others (Module.Ai, a studio's own use). Searches go first
  and indexing never queues behind itself: one embedding call at a time, queries before indexing, a pause
  (`BackgroundPauseMs`) between background calls, no background call within `YieldAfterQueryMs` of a query, and a pause
  that doubles (up to `MaxPauseMs`) when a call takes longer than `SlowCallMs`. Search cannot see another module's use of
  the GPU; the slow-call backoff is how it gives way.
- Tenants never share vectors: vectors are in the tenant's own index, and queries name only the tenant of the request.

#### Changing the model with no downtime

The alias `{prefix}-{tenant}-docs` points at a physical index `...-v{generation}`. A rebuild creates the next generation
behind the alias `...-docs-next`, with the vector size of the configured model, and fills it step by step while
searches go on in the old one. Posts published meanwhile are written to both. When the last step finds every post of
Content in the new index it moves both aliases in one atomic call, and deletes generations older than the one it
replaced (the old one is kept until the next rebuild, as a way back). To swap a model: set `Search:Embeddings:Model`,
then run the rebuild (the Library page's button, or call `POST /reindex` until its cursor is null).

#### Similar text

`POST /similar-text` takes the draft's `text` (20 to 4000 characters) and returns `{ mode, culture, passages, posts }`:
passages `{ publicId, postId, culture, title, permalink, ordinal, text, score }` (best first, at most two per post, `maxPassages` 1 to 10, each at most
`maxPassageChars` 100 to 1000 characters, all at most `maxTotalChars` 200 to 8000) and the posts they come from
(`maxPosts` 1 to 10). It only returns published posts of the caller's tenant, in the draft's language. Without vectors
it returns BM25 passages (`mode: "bm25"`). The generated client is `SearchClient.SimilarTextAsync`.

### Tenants

Each tenant has its own index behind the alias `{IndexPrefix}-{tenant}-docs` (physical index `...-v{generation}`). The alias comes only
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
| `Search:Tournaments:Enabled` | `true` | Index published tournaments |
| `Search:Tournaments:PathPrefix` | `tournaments` | The address of a tournament hit, `/{language}/{prefix}/{id}`; as `Site:Tournaments:Prefix` |
| `Search:Tournaments:IncludeTeams` | `true` | Index each team's page of a tournament (`.../{id}/teams/{teamId}`) |
| `Search:Tournaments:MaxTeams` | `200` | The most teams indexed for one tournament |
| `Search:RealEstate:Enabled` | `true` | Index listings on the market |
| `Search:RealEstate:PathPrefix` | `properties` | The address of a listing hit, `/{language}/{prefix}/{id}`; as `Site:ModulePages:realestate:Prefix` |
| `Search:HybridDepth` | `100` | How deep each ranking goes before fusion |
| `Search:VectorWeight` | `1` | Weight of the vector ranking in the fusion (BM25 is 1) |
| `Search:MinVectorScore` | `0` | Nearest-by-meaning hits scoring below this (0 to 1, `(1+cosine)/2`) are left out; see `eval/` for choosing it |
| `Search:Embeddings:Endpoint` | empty | The Ollama URL. Empty: BM25 only |
| `Search:Embeddings:Model` | `bge-m3` | The embedding model; a change needs a rebuild |
| `Search:Embeddings:QueryPrefix`, `DocumentPrefix` | empty | For models that expect one (e5 and the like) |
| `Search:Embeddings:MaxInputChars`, `PassageChars`, `MaxPassages` | `1500`, `700`, `24` | What is embedded of a post |
| `Search:Embeddings:BatchSize` | `8` | Texts per call |
| `Search:Embeddings:CallTimeoutSeconds`, `QueryTimeoutSeconds` | `30`, `5` | A query that waits longer falls back to BM25 |
| `Search:Embeddings:BackgroundPauseMs`, `SlowCallMs`, `MaxPauseMs`, `YieldAfterQueryMs` | `250`, `2000`, `30000`, `2000` | The throttle of background embedding |

## Running OpenSearch

- Use a cluster of its own, apart from the logs stack. Tested with OpenSearch 3.9.0; no plugins are needed.
- In production keep the security plugin on, use TLS, and give the module a user limited to indices `{prefix}-*`.
- Size the heap for the corpus (half the machine's memory at most).
- The index is derived data: after losing it, or restoring an old snapshot, run a rebuild. Snapshots only save the
  time a rebuild takes.
- When the cluster is down, searches answer 503 and events are retried, then dead-lettered. Rebuild afterwards.
- A change of mappings, analyzers or embedding model needs a new index: run a rebuild, which fills a new index and moves
  the alias with no downtime (see above).

## Layout

```
src/Search.Indexing/                           BCL only: index names, mappings and analyzers, queries, the OpenSearch client
src/WebApi.Modules.Search.UseCases/            indexing on events, rebuild, query and related
src/WebApi.Modules.Search.Infrastructure/      SearchDbContext (integration inbox only), the HTTP client of Content
src/WebApi.Modules.Search.Web/                 entry assembly: manifest, routes, endpoints
src/openapi/search.json                        the module's OpenAPI document
src/WebApi.Modules.Search.Client/              typed API client generated from it (a hidden client module)
src/Module.Search/                             Blazor client module: the Search page
eval/                                          labeled Arabic and English sample and the script that scores BM25 against hybrid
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

The integration tests run the embeddings against a fake Ollama (topic-axis vectors), so they need no model. To
score related posts with a real model on the labeled sample (`eval/corpus.json`, six topics in Arabic and English):

```powershell
./eval/Run-Eval.ps1 -OpenSearch http://localhost:9200 -Ollama http://localhost:11434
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
