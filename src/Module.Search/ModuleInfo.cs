using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.Shell;

// Default settings of this client module: read by the WebApi's client-modules core module when the file is uploaded.
// Open to every signed-in user: what each one may do is decided by the API (search.* permissions in the user's
// tenant), and the page shows its answer. The API is tenant-bound, so sign in to a tenant to use it.
[assembly: ClientModule(Name = "Search", Layout = "default", RoutePrefixes = new[] { "search" },
    Dependencies = new[] { "WebApi.Modules.Search.Client" }, Styles = new[] { "search.css" })]
[assembly: MenuLink("search", "Search", "search", Icon = "search", Order = 50)]
