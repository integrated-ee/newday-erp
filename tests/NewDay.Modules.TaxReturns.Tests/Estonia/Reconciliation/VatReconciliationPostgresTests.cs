using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.TaxReturns.Tests.Reconciliation;
using static NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation.VatData;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Estonia.Reconciliation;

/// <summary>
/// SR68, SR62 and SR126 of docs/specs/standard-reports.md on the PostgreSQL kernel (needs Docker): two companies of a tenant
/// never mix, the figures are the spec's as in memory, and rebuilding the projections changes none of them.
/// </summary>
public sealed class VatReconciliationPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static TaxReturnReader ReaderOn(PostgresKernel pg, CompanyId? company = null) => new(
        pg.Catalog,
        new ReadScope(TestContexts.Default.Tenant, company ?? Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)) { Today = Today });

    [Fact]
    public async Task SR68_SR126_each_company_reads_its_own_books_and_a_rebuild_of_the_projections_changes_nothing()
    {
        // [SCENARIO] SR68 on PostgreSQL, with PI-12 (SR62) for a line that counts by its tax date.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), VatData.Modules(), new PostgresKernelOptions(), Ct);
        await GivenNaidisAsync(pg);
        var alone = await Sr60Async(ReaderOn(pg));
        await GivenNaidisKaksAsync(pg);

        var first = await Sr60Async(ReaderOn(pg));
        var second = await Sr60Async(ReaderOn(pg, SecondCompany));

        Assert.Equal(Sr60Lines(), Rendered.Of(alone));
        Assert.Equal(Json(alone), Json(first));
        Assert.Equal(NaidisKaksLines(), Rendered.Of(second));

        await GivenAsync(pg, Company, Pi12());
        var before = await Sr60Async(ReaderOn(pg));
        Assert.Equal(Rendered.Accounts(Input, InputAccounts, 1m, 0.00m, 120.00m, -120.00m, 0.00m, 144.00m, -24.00m), Rendered.Of(before.Accounts[1]));

        await pg.RebuildProjectionsAsync(Ct);

        Assert.Equal(Json(before), Json(await Sr60Async(ReaderOn(pg))));
        Assert.Equal(Json(second), Json(await Sr60Async(ReaderOn(pg, SecondCompany))));
    }
}
