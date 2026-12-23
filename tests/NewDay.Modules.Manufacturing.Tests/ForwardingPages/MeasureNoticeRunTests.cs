using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>Throwaway: ends with the names of the batch as an error.</summary>
[Collection("One at a time: a mutant is a static value")]
public sealed class MeasureNoticeRunTests
{
    [Theory]
    [InlineData("cycle member", CostingMethod.Average)]
    [InlineData("average", CostingMethod.Average)]
    [InlineData("FIFO", CostingMethod.Fifo)]
    public void A_run_of_500_notices_for_transfers_that_were_sent_back(string item, CostingMethod method)
    {
        var member = item == "cycle member";
        var (no, lot) = member ? (Solvent, "S-1") : ("LONG", null);
        var h = EmptyHarness(
        [
            .. member ? Givens13c(new CycGivens(WithSolventBom: false)) : [CreateV4(), Item(no, "Long", "PCS", Goods, method)],
            LateCostRule(2, Nov(1)),
        ]);
        h.StopCosting();
        var po = No(h.Run(Po(V1, Nov(2), Plant, PoLine(no, 1000m, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Nov(2), RcLine(1, 1000m, lot)));
        var sent = Enumerable.Range(0, 500).Select(_ => No(h.Run(new PostStockTransfer(Id(), Nov(3), Plant, Shop, [lot is null ? new StockTransferLine(no, 1m) : new StockTransferLine(no, 1m, Lot: lot)])), "ST")).ToArray();
        foreach (var document in sent)
        {
            h.Run(new ReverseStockDocument(Id(), document, Nov(5)));
        }

        h.StartCosting();
        h.StopCosting();
        if (member)
        {
            foreach (var command in SolventBom(new CycGivens()))
            {
                h.Run(command);
            }
        }

        var target = InventoryM2Streams.StockTarget(no, Shop);
        var stream = InventoryM2Streams.CostInbox(ManufacturingTestData.Company, target);
        var inbox = h.Kernel.State<CostInboxState>(stream) ?? new CostInboxState(target, 0, 0, null);
        Assert.Equal(inbox.Counter, inbox.Applied);
        var position = h.Kernel.State<CostState>(InventoryStreams.Cost(ManufacturingTestData.Company, no, Shop))!.Position;
        for (var n = 1; n <= 1500; n++)
        {
            var line = new CostNoticeLine(((n - 1) % 500) + 1, 1, new CostElements(Material: 0.01m)) { Note = "F-1 landed cost on GR-1" };
            h.Kernel.SeedRecord(InventoryM2Streams.CostNotice(ManufacturingTestData.Company, target, inbox.Counter + n), new CostNoticeState(target, inbox.Counter + n, InventoryM2Streams.StockTarget(no, Plant), Nov(10), [line]));
        }

        h.Kernel.SeedRecord(stream, inbox with { Counter = inbox.Counter + 1500, PendingMinDate = Nov(10) });
        var adjust = new AdjustCost(Id(), no, Shop);
        var result = h.Execute(adjust);
        var names = PageKit.AuditNames(h.Kernel, adjust.CommandId);
        var applied = h.Kernel.State<CostInboxState>(stream)!.Applied - inbox.Applied;
        Assert.Fail($"MEASURED {item}: costed up to {position}, committed {result.Committed}, {applied} notices applied, {names.Count} names: {string.Join(", ", PageKit.PerCategory(names).Select(c => $"{c.Key} {c.Value}"))}. {string.Join(", ", result.Errors.Select(e => e.Code + ": " + e.Message))}");
    }

    [Theory]
    [InlineData(CostingMethod.Fifo, 100, false)]
    [InlineData(CostingMethod.Average, 100, false)]
    [InlineData(CostingMethod.Fifo, 500, true)]
    [InlineData(CostingMethod.Average, 500, true)]
    public void Returns_that_are_reversed(CostingMethod method, int pieces, bool oneDocument)
    {
        // The names of a batch of 100, so that no limit is near; and of one document of 500 lines, which no batch can split.
        var h = EmptyHarness([CreateV4(), Item("LONG", "Long", "PCS", Goods, method), LateCostRule(2, Nov(1))]);
        h.StopCosting();
        var po = No(h.Run(Po(V1, Nov(2), Plant, PoLine("LONG", pieces, 2.00m))), "PO");
        h.Run(IssuePo(po));
        h.Run(Receive(po, Nov(2), RcLine(1, pieces)));
        for (var n = 1; n <= pieces; n++)
        {
            h.Run(new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput("LONG", 1m, 5.00m)]));
            h.Run(new ReleaseSalesOrder(Id(), $"SO-{n}"));
            h.Run(new PostSalesShipment(Id(), $"SO-{n}", Nov(5), [new SalesShipmentLineInput(1, 1m)]));
        }

        var returned = Enumerable.Range(1, pieces).Select(n => new SalesReturnReceiptLineInput($"SH-{n}", 1, 1m)).ToArray();
        foreach (var lines in oneDocument ? [returned] : returned.Select(l => (SalesReturnReceiptLineInput[])[l]))
        {
            h.Run(new PostSalesReturnReceipt(Id(), C1, Nov(6), lines));
        }

        for (var n = 1; n <= (oneDocument ? 1 : pieces); n++)
        {
            h.Run(new ReverseSalesReturnReceipt(Id(), $"SRT-{n}", Nov(7)));
        }

        h.StartCosting();
        h.Quiesce();
        Assert.Fail($"MEASURED returns of {pieces}, one document {oneDocument}, {method}: " + string.Join("; ", h.Kernel.Log.Where(e => e.Event is CostApplied).Select(e => $"{((CostApplied)e.Event).Lines.Count} lines, {PageKit.AuditNames(h.Kernel, e.CommandId).Count} names ({string.Join(", ", PageKit.PerCategory(PageKit.AuditNames(h.Kernel, e.CommandId)).Select(c => $"{c.Key} {c.Value}"))})")));
    }
}
