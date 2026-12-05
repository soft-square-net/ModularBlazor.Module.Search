namespace soft.square.net.WebApi.Modules.Search.UseCases;

/// <summary>The module's permissions. Admins grant them per tenant.</summary>
public static class SearchPermissions
{
    public const string Query = "search.query";
    public const string Admin = "search.admin";

    public static IReadOnlyList<PermissionDefinition> All { get; } =
    [
        new(Query, "Search the tenant's published posts."),
        new(Admin, "Rebuild the search index.")
    ];
}
