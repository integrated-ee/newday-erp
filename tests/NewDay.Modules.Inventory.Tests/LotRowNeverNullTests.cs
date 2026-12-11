using NewDay.Kernel;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// docs/specs/kernel-ids-audit.md section 3a (#627), KN9c: <c>inventory.lot</c>, the one keep-versions synchronous
/// projection, can hold no pre-change null version, so the kernel's refold at upgrade cannot renumber it below its kept
/// versions. A <c>stock.movement-posted</c> keys only the lots its lines name, and their fold is never null; a correction
/// of a lot that does not exist is refused.
/// </summary>
public sealed class LotRowNeverNullTests
{
    private const string Coil = "COIL";

    private static CreateItem CoilItem() =>
        Item(Coil, "Steel coil", "M", ItemTracking.Lot) with { LotAttributes = [LotAttribute.Width] };

    private static StockReceiptLine CoilLine(decimal quantity, string lot, decimal width) =>
        RLine(Coil, quantity, 10.00m, A01, lot: lot) with { LotAttributes = new LotAttributes(Width: width) };

    [Fact]
    public void KN9c_every_version_of_every_lot_row_a_movement_folds_is_not_null()
    {
        // [SCENARIO] KN9c (movements): receipts, issues down to zero and a reversal of lots of two items, plus movements
        // without lots. Every lot a movement line names has a row, and every kept version of every lot row has a state.
        var kernel = NewKernel(CoilItem());
        Run(kernel, Inv24());
        Run(kernel, Receipt(Nov(3), Shop, RLine(P, 5m, 4.30m, lot: "L-2")));
        Run(kernel, Issue(Nov(4), Shop, ILine(P, 20m, lot: "L-1")));
        Run(kernel, Receipt(Nov(4), Main, CoilLine(60m, "K-1", 1000m), CoilLine(30m, "K-2", 1250m)));
        Run(kernel, Issue(Nov(5), Main, ILine(Coil, 30m, A01, lot: "K-2")));
        Run(kernel, Inv20());
        Run(kernel, Inv35());
        var issue = Run(kernel, Issue(Nov(6), Shop, ILine(P, 2m, lot: "L-2")));
        Run(kernel, Reverse(Assert.Single(issue.Events.Select(e => e.Event).OfType<StockMovementPosted>()).DocumentNo, Nov(6)));

        var named = kernel.Log.Select(e => e.Event).OfType<StockMovementPosted>()
            .SelectMany(m => m.Lines.Where(l => l.Lot is not null).Select(l => InventoryStreams.Lot(Company, m.ItemNo, l.Lot!)))
            .Distinct()
            .ToArray();
        Assert.Equal(4, named.Length);
        var lots = kernel.Streams().Where(s => s.Key.Category == InventoryStreams.LotCategory).ToDictionary(s => s.Key, s => s.Value);
        Assert.Equal(named.Select(s => s.ToString()).Order(StringComparer.Ordinal), lots.Keys.Select(s => s.ToString()).Order(StringComparer.Ordinal));
        foreach (var (lot, snapshot) in lots)
        {
            Assert.True(snapshot.Version >= 1);
            for (var version = 1L; version <= snapshot.Version; version++)
            {
                var kept = kernel.LoadVersion(lot, version);
                Assert.Equal(version, kept.Version);
                Assert.True(kept.State is StockLotState, $"{lot} version {version} must have a state, but it is {Json(kept.State)}.");
            }
        }

        // A lot issued down to zero still has a state (quantity 0), not null.
        Assert.Equal(0m, Assert.IsType<StockLotState>(kernel.Load(InventoryStreams.Lot(Company, P, "L-1")).State).Quantity);
    }

    [Fact]
    public void KN9c_correcting_the_attributes_of_a_lot_that_does_not_exist_is_refused_lot_not_found()
    {
        // [SCENARIO] KN9c (correction)
        var kernel = NewKernel(CoilItem());
        Run(kernel, Receipt(Nov(4), Main, CoilLine(60m, "K-1", 1000m)));
        var missing = InventoryStreams.Lot(Company, Coil, "K-404");

        var refused = Refuse(kernel, new CorrectLotAttributes(Id(), Coil, "K-404", new LotAttributes(Width: 1000m)));

        Error(refused, InventoryErrors.LotNotFound);
        Assert.Equal(StreamSnapshot.Empty, kernel.Load(missing));
        Assert.Equal(StreamSnapshot.Empty, kernel.LoadVersion(missing, 1));
        Assert.False(kernel.Streams().ContainsKey(missing));
    }
}
