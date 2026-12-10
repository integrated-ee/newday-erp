using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// INV83 extended (review of PR #457): lot reads must not couple locations. A receipt of an existing lot L-1 at MAIN may
/// not depend on the lot row's version, so an issue of L-1 at SHOP committing at the same time does not make it rerun.
/// The in-memory half checks the audit read set; the PostgreSQL race is in
/// <see cref="InventoryPostgresReadTests"/>.
/// </summary>
public sealed class LotReadIsolationTests
{
    private static readonly StreamId LotL1 = InventoryStreams.Lot(Company, P, "L-1");

    private static AuditRead[] ReadsOf(InMemoryKernel kernel, Guid commandId) =>
        [.. Assert.Single(kernel.Audit, a => a.CommandId == commandId).Reads];

    [Fact]
    public void INV83_a_receipt_of_an_existing_lot_at_another_location_does_not_read_the_lot_rows_version()
    {
        var kernel = NewKernel(Inv24()); // L-1 exists: 20 L at SHOP.
        Assert.NotNull(kernel.State<StockLotState>(LotL1));

        var receipt = Receipt(Nov(3), Main, RLine(P, 5m, 4.20m, A01, lot: "L-1"));
        Run(kernel, receipt);

        Assert.DoesNotContain(ReadsOf(kernel, receipt.CommandId), r => r.Kind == AuditReadKind.Version && r.Stream == LotL1);
        Assert.Contains(ReadsOf(kernel, receipt.CommandId), r => r.Stream == InventoryStreams.Stock(Company, P, Main));
    }
}
