using Microsoft.EntityFrameworkCore;
using soft.square.net.WebApi.Contracts.Tenancy;
using soft.square.net.WebApi.Data;

namespace soft.square.net.WebApi.Modules.Search.Infrastructure.Data;

/// <summary>
/// The module's tenant data: schema "search" in each tenant's database (table prefix on engines without schemas). The
/// searchable documents live in OpenSearch; the only tables here are the platform's integration outbox and inbox
/// (<c>integration_outbox</c>, <c>integration_inbox</c>), so that each content event applies once. The migrations, one
/// set per engine, are in <c>Data/Migrations/&lt;Provider&gt;</c>.
/// </summary>
public sealed class SearchDbContext(DbContextOptions<SearchDbContext> options, ITenantContext tenant) : TenantDbContext(options, tenant)
{
    protected override string Schema => "search";

    protected override bool UsesIntegrationEvents => true;

    // The module keeps no tables of its own: its data is the index. The inbox makes each event apply once.
    protected override void ConfigureModel(ModelBuilder modelBuilder) { }
}
