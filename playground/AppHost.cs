// Search playground: a small platform with this repo's module in it, for local development. Two loops:
//
//   dev (default, launch profile "dev"): the WebApi loads the module, and its client parts, straight from their build
//     output (Modules:Local and ClientModules:Local, Development only). Change code, rebuild, restart the "webapi" resource in the dashboard (or F5 again): the new
//     build is installed and active, with no packing or uploading.
//   install (launch profile "install"): the platform starts without the module, as in production. Every build zips
//     the module to playground/out/search.zip and copies its client parts to playground/out/client; upload the zip on
//     the client's Host Modules page (http://localhost:5070, sign in as the dev platform admin) and activate it, then
//     the two dlls on the Client Modules page (the API client first). This runs the real install path before a release.
//
//   postgres ─► identity (5090)    tenant store + tenant databases + identity database, one server
//            └► webapi (5080)  ◄── blzwebclient (5070)
//   opensearch ─┘                  the content cluster (the module's indices only, not the platform's logs)
//
// Search indexes what the Content module publishes, so Content runs beside it, from a built Module.Content checkout
// (Playground:Content, default ../Module.Content next to this repo; build it first with dotnet build). DynamicFields is
// loaded the same way when built (Playground:DynamicFields).
//
// The platform's projects build from the ModularBlazor.Platform checkout next to this repo (Search.Playground.csproj).
// It uses the same ports as the platform's Hybird lab (the client and identity are registered for them), so stop the
// lab, and any other module's playground, first. Data stays in the Docker volumes "search-playground-data" and
// "search-playground-opensearch", and in playground/.data (the module catalogs).

using System.Reflection;

var builder = DistributedApplication.CreateBuilder(args);

var mode = (builder.Configuration["Playground:Mode"] ?? "dev").Trim().ToLowerInvariant();
if (mode is not ("dev" or "install"))
    throw new InvalidOperationException($"Playground:Mode '{mode}' is not supported: use dev or install.");

// Fixed by the platform: the identity service registers the client's callbacks on 5070 and the client calls the API on
// 5080 (the Hybird gateway's port; here the one WebApi answers on it directly).
const int IdentityPort = 5090;
const int WebApiPort = 5080;
const int ClientPort = 5070;
const string Issuer = "http://localhost:5090/";
const string ClientOrigin = "http://localhost:5070";

// One PostgreSQL server, named like the lab's ("tenant-data"): the tenant store, the identity database and the tenants'
// databases. In Development the platform seeds the tenants acme and globex on it.
var tenantData = builder.AddPostgres("tenant-data")
    .WithDataVolume("search-playground-data")
    .WithPgAdmin();
var tenantStore = tenantData.AddDatabase("TenantStore", databaseName: "PlaygroundTenants");
var identityDb = tenantData.AddDatabase("identity-db", databaseName: "identity");

// Development settings of the identity service: dev accounts (admin@modular.local, ...) and the dev client secrets.
var identity = builder.AddProject<Projects.WebApi_Identity_Server>("identity", launchProfileName: null)
    .WithHttpEndpoint(port: IdentityPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Identity__Issuer", Issuer)
    .WithReference(identityDb, connectionName: "identity").WaitFor(identityDb)
    .WithHttpHealthCheck("/health");

// The content cluster: one node, no security plugin (local development only; the port is bound to this machine).
var openSearch = builder.AddContainer("opensearch", "opensearchproject/opensearch", "3.9.0")
    .WithEnvironment("discovery.type", "single-node")
    .WithEnvironment("DISABLE_SECURITY_PLUGIN", "true")
    .WithEnvironment("DISABLE_INSTALL_DEMO_CONFIG", "true")
    .WithEnvironment("OPENSEARCH_JAVA_OPTS", "-Xms512m -Xmx512m")
    .WithVolume("search-playground-opensearch", "/usr/share/opensearch/data")
    .WithHttpEndpoint(targetPort: 9200)
    .WithHttpHealthCheck("/_cluster/health");

var data = Metadata("PlaygroundData");
var catalog = Path.Combine(data, mode == "dev" ? "modules" : "modules-install");
// The client-modules core module keeps its catalog in a folder relative to the WebApi, i.e. inside the platform
// checkout; keep the playground's in playground/.data instead (a host override, Modules:Settings:{id}:{key}).
var clientCatalog = Path.Combine(data, mode == "dev" ? "client-modules" : "client-modules-install");
var webApi = builder.AddProject<Projects.WebApi>("webapi", launchProfileName: null)
    .WithHttpEndpoint(port: WebApiPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Modules__Pool", "playground")
    .WithEnvironment("Modules__Role", "Api")
    .WithEnvironment("Modules__Settings__search__Search__OpenSearchUrl", openSearch.GetEndpoint("http"))
    // Every module the platform ships plus this one; the catalog lives in this repo, not in the platform checkout.
    .WithEnvironment("Modules__Path", catalog)
    .WithEnvironment("Modules__Settings__client-modules__ClientModules__Path", clientCatalog)
    .WithReference(tenantStore).WaitFor(tenantStore)
    .WithEnvironment("DatabaseServers__TenantStore__Provider", "PostgreSql")
    .WithReference(tenantData)
    .WithEnvironment("DatabaseServers__tenant-data__Provider", "PostgreSql")
    .WithEnvironment("Auth__Authority", Issuer)
    .WithEnvironment("Auth__Audience", "modular-webapi")
    .WithEnvironment("Cors__AllowedOrigins__0", ClientOrigin)
    // Development only (Access:DevGrants): permissions for the dev accounts of tenant acme, written as ordinary grants
    // (source "dev") the first time each one calls the API there. acme-admin writes and publishes posts, searches and
    // rebuilds the index; editor@modular.local only searches.
    .WithEnvironment("Access__DevGrants__0__Tenant", "acme")
    .WithEnvironment("Access__DevGrants__0__Email", "acme-admin@modular.local")
    .WithEnvironment("Access__DevGrants__0__Permissions__0", "search.*")
    .WithEnvironment("Access__DevGrants__0__Permissions__1", "content.*")
    .WithEnvironment("Access__DevGrants__1__Tenant", "acme")
    .WithEnvironment("Access__DevGrants__1__Email", "editor@modular.local")
    .WithEnvironment("Access__DevGrants__1__Permissions__0", "search.query")
    .WaitFor(openSearch)
    .WaitFor(identity)
    .WithHttpHealthCheck("/health");
const string ClientLocal = "Modules__Settings__client-modules__ClientModules__Local__";
// Content (needed to have something to search) and DynamicFields (optional), from their own checkouts.
LoadSibling("Content", "content", "content.*");
LoadSibling("DynamicFields", "dynamicfields", "dynamicfields.*");
if (mode == "dev")
{
    // The server part from its build output (Modules:Local), and the client parts too (the client-modules module's
    // ClientModules:Local, set through a host override): every start installs what changed, the API client first.
    // Sign in on http://localhost:5070 as acme-admin@modular.local and open Search (/search).
    webApi.WithEnvironment("Modules__Local__search", Metadata("ModuleOutput"))
        .WithEnvironment(ClientLocal + "WebApi.Modules.Search.Client", Metadata("ApiClientOutput"))
        .WithEnvironment(ClientLocal + "Module.Search", Metadata("UiOutput"));
}

builder.AddProject<Projects.ModularBlazor_BlzWebClient>("blzwebclient", launchProfileName: null)
    .WithHttpEndpoint(port: ClientPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WaitFor(identity)
    .WaitFor(webApi);

if (mode == "install")
    Console.WriteLine($"Install loop: upload {Metadata("ModulePackage")} on {ClientOrigin}/host-modules and activate it, then the client parts (out/client, API client first) on {ClientOrigin}/client-modules.");

builder.Build().Run();

// Another module's Debug build, from a checkout next to this repo or the folder Playground:{name} names.
void LoadSibling(string name, string id, string permissions)
{
    var root = Path.GetFullPath(builder.Configuration[$"Playground:{name}"] ?? Path.Combine(Metadata("RepoRoot"), "..", $"Module.{name}"));
    string Built(string project, string file) => Path.Combine(root, "src", project, "bin", "Debug", "net10.0", file);
    var web = Built($"WebApi.Modules.{name}.Web", $"soft.square.net.WebApi.Modules.{name}.Web.dll");
    var client = Built($"WebApi.Modules.{name}.Client", $"soft.square.net.WebApi.Modules.{name}.Client.dll");
    var ui = Built($"Module.{name}", $"soft.square.net.Module.{name}.dll");
    if (!File.Exists(web) || !File.Exists(client) || !File.Exists(ui))
    {
        Console.WriteLine($"{name}: no Debug build in {root}; build it (dotnet build) to load it beside Search.");
        return;
    }
    Console.WriteLine($"{name}: loading the module built in {root}.");
    webApi.WithEnvironment($"Modules__Local__{id}", Path.GetDirectoryName(web)! + Path.DirectorySeparatorChar)
        .WithEnvironment($"{ClientLocal}WebApi.Modules.{name}.Client", client)
        .WithEnvironment($"{ClientLocal}Module.{name}", ui);
    if (name != "Content") webApi.WithEnvironment("Access__DevGrants__0__Permissions__2", permissions);
}

// Paths the project file computes (AssemblyMetadata in Search.Playground.csproj).
static string Metadata(string key) =>
    Assembly.GetEntryAssembly()!.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;
