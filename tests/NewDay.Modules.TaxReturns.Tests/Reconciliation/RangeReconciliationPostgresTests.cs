using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.NeutralBooks;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationReturnsModule;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// SR126 of docs/specs/standard-reports.md and the parity of the two kernels (needs Docker): the same commands give the same
/// VAT reconciliation on PostgreSQL as in memory, and the same again after <c>RebuildProjectionsAsync</c>. The books hold what
/// the read finds hardest: lines dated outside a period's own year, a settlement in a later month than its period, a reversed
/// one, a late document, an amendment, and more lines on the tax accounts than one page of the scan.
/// </summary>
public sealed class RangeReconciliationPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static Command[] Books() =>
    [
        .. Setup(),
        OutputEntry(Day(3, 31, 2025), 4m, Day(4, 10)),
        OutputEntry(Day(4, 1, 2025), 8m, Day(4, 10)),
        OutputEntry(Day(7, 10), 16m, Day(5, 20)),
        new PostLedgerEntry(Id(), Day(4, 5), "X-2", "Cents", [.. Enumerable.Range(0, 1203).Select(_ => new LedgerLine(OutputTax, -0.01m)), new LedgerLine(Bank, 12.03m)]),
        Sold(Day(3, 10), 1000m),
        BoughtFrom(Day(3, 12), 500m, "P-1"),
        BoughtFrom(Day(4, 13), 100m, "P-2", category: SelfAssessed),
        new ClosePeriod(Id(), Day(3, 1)),
        File(Monthly, Day(3, 1)),
        Sold(Day(4, 20), 300m, Day(3, 28)),
        Amend(Monthly, Day(3, 1)),
        Sold(Day(5, 6), 700m),
        File(Monthly, Day(5, 1), Wire),
        new RecordTaxFilingResult(Id(), Monthly, Day(5, 1), 1, TaxFilingOutcome.Rejected, null, ["refused"]),
        Sold(Day(6, 6), 900m),
    ];

    [Fact]
    public async Task SR126_the_reconciliation_is_the_same_on_both_kernels_and_after_a_rebuild_of_the_projections()
    {
        // [INVARIANT] SR126.
        var books = Books();
        var memory = new InMemoryKernel(ModuleCatalog.Build(NeutralBooks.Modules()));
        await GivenAsync(memory, Company, books);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), NeutralBooks.Modules(), new PostgresKernelOptions(), Ct);
        await GivenAsync(pg, Company, books);
        var onPostgres = new TaxReturnReader(
            pg.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)) { Today = Today });

        async Task<string[]> ReadBothAsync(TaxReturnReader reader) =>
        [
            Json(await reader.ReconciliationAsync(Monthly, Day(3, 1), Day(6, 30), Ct)),
            Json(await reader.ReconciliationAsync(Quarterly, Day(1, 1), Day(9, 30), Ct)),
        ];

        var expected = await ReadBothAsync(Reader(memory));
        var before = await ReadBothAsync(onPostgres);
        await pg.RebuildProjectionsAsync(Ct);
        var after = await ReadBothAsync(onPostgres);

        Assert.Equal(expected, before);
        Assert.Equal(before, after);

        // The figures the two agree on are the right ones: the output accounts from March to June.
        var report = await ReadAsync(memory, Monthly, Day(3, 1), Day(6, 30));
        Assert.Equal(
            Rendered.Accounts(Out, OutAccounts, -1m, 12.00m, 732.03m, -312.00m, 432.03m, 756.03m, -24.00m),
            Rendered.Of(AccountsOf(report, Out)));
    }
}
