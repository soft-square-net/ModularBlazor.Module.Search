using Carter;
using soft.square.net.WebApi.Modules.Search.Web.Endpoints;

namespace soft.square.net.WebApi.Modules.Search.Web;

/// <summary>
/// The module's route table, and its only Carter module (the runtime maps the Carter modules of the entry assembly,
/// under <c>/api/search</c>). Every endpoint is listed here once, in the order of the OpenAPI document.
/// </summary>
public sealed class SearchRoutes : ICarterModule
{
    public void AddRoutes(IEndpointRouteBuilder app)
    {
        var search = app.MapGroup("").WithTags("Search");

        Query.Map(search);
        Related.Map(search);
        SimilarText.Map(search);
        Reindex.Map(search);
        Status.Map(search);
    }
}
