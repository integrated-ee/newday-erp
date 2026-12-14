using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD98 (decision 13, implementation review M2): a label or detail
/// word whose digit runs are not all held by the option's id stays unmarked, so a lookup still finds the option by a
/// search that runs across the id's digits and others (list-usability-2 LV93). PO-11's detail is <c>open 2026-11-05</c>
/// (run 11 is the id's, 2026 and 05 are not); SH-5's is <c>SO-5 2026-11-05</c> (run 5 is the id's).
/// </summary>
public sealed class PersonalDataLookupMixedRunTests
{
    private static InMemoryKernel Kernel()
    {
        var kernel = EmptyKernel();
        Command[] givens =
        [
            NewCompany(),
            new DefineNumberSeries(Id(), OrderNumberSeries.PurchaseOrder, "PO-", 0, 10),
            new DefineNumberSeries(Id(), OrderNumberSeries.SalesOrder, "SO-", 0, 4),
            new DefineNumberSeries(Id(), OrderNumberSeries.Shipment, "SH-", 0, 4),
            .. SalesGivens().Skip(1),
            St1(),
            CreateSo(C1, Nov(3), Main, SoLine(W, 8m, 20.00m)),
            Release("SO-5"),
            Ship("SO-5", Nov(5), ShLine(1, 5m, A01)),
            CreatePo(V1, Nov(5), Main, PoLine(W, 1m, 10.00m)),
        ];
        foreach (var command in givens)
        {
            Run(kernel, command);
        }

        return kernel;
    }

    private static async Task<IReadOnlyList<LookupOption>> FoundAsync(InMemoryKernel kernel, string entity, string text) =>
        await kernel.Catalog.Lookups.Single(l => l.Entity == entity).SearchAsync(
            new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()),
            new LookupRequest(text, 20, new Dictionary<string, string>()),
            Ct);

    [Fact]
    public async Task PD98_2026_11_finds_PO_11_whose_detail_is_its_status_and_order_date()
    {
        // [SCENARIO] PD98 (implementation review M2).
        var kernel = Kernel();

        var po = Assert.Single(await FoundAsync(kernel, OrderReadNames.PurchaseOrder, "PO-11"));
        Assert.EndsWith("2026-11-05", po.Detail, StringComparison.Ordinal);
        Assert.Contains("PO-11", (await FoundAsync(kernel, OrderReadNames.PurchaseOrder, "2026-11")).Select(o => o.Id));
    }

    [Fact]
    public async Task PD98_SO_5_2026_finds_SH_5_whose_detail_is_its_order_and_posting_date()
    {
        // [SCENARIO] PD98 (implementation review M2).
        var kernel = Kernel();

        var sh = Assert.Single(await FoundAsync(kernel, OrderReadNames.SalesShipment, "SH-5"));
        Assert.Equal("SO-5 2026-11-05", sh.Detail);
        Assert.Contains("SH-5", (await FoundAsync(kernel, OrderReadNames.SalesShipment, "SO-5 2026")).Select(o => o.Id));
    }
}
