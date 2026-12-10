using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// The M4 givens of docs/specs/manufacturing.md section 14 on top of the M2 kit (<see cref="M2Data"/>): G-SUB and the
/// subcontract documents as one-liners. Document numbers are read from the results (the spec's "MO-6", "PO-6", "GR-6",
/// "PI-6" are whatever numbers they drew), never assumed.
/// <para>
/// G-SUB: G-MO1 done (T-1 10 at PLANT, 674.70); MO-6 TP 5 at PLANT, created and released 6 Nov (snapshot STD-2026);
/// <c>stock.post-transfer</c> 6 Nov T 5 lot T-1 PLANT → SUB-V3; consumption 6 Nov from SUB-V3 T 5 lot T-1 (337.35); PO-6
/// from V3 on 6 Nov: line 1 <c>subcontract</c>, MO-6 op 10, quantity 5 × 12.50, issued. The spec gives no date for the
/// consumption; 6 Nov is the first day it can be (the order's release).
/// </para>
/// </summary>
public static class M4Data
{
    /// <summary>The read <c>production.subcontract-proposals</c> (MF148).</summary>
    public const string SubcontractProposals = "production.subcontract-proposals";

    public const string PoSeries = OrderNumberSeries.PurchaseOrder;
    public const string GrSeries = OrderNumberSeries.PurchaseReceipt;
    public const string PiSeries = PurchaseNumberSeries.Invoice;

    /// <summary>The EE pack's capitalisation account (4400), for the by-nature pair of subcontract services.</summary>
    public const string Capitalisation = "4400";

    /// <summary>T's value in G-SUB's consumption: round(5 × 67.47).</summary>
    public const decimal ConsumedT = 337.35m;

    /// <summary>G-SUB's documents.</summary>
    public sealed record GSubDocs(string Mo1, string Mo6, string? Po6);

    /// <summary>G-SUB, built through the harness on the M2 givens (<see cref="NewHarness"/>).</summary>
    /// <param name="h">The harness.</param>
    /// <param name="withPo">False for MF148's "nothing on order": no PO-6.</param>
    /// <param name="poQuantity">PO-6's quantity (5).</param>
    public static GSubDocs GSub(ManufacturingHarness h, bool withPo = true, decimal poQuantity = 5m)
    {
        var mo1 = GMo1(h);
        var mo6 = OrderNo(h.Run(CreateOrder(Tp, 5m, Nov(6))));
        h.Run(Release(mo6, Nov(6)));
        h.Run(new PostStockTransfer(Id(), Nov(6), Plant, SubV3, [new StockTransferLine(T, 5m, Lot: "T-1")]));
        h.Run(Consume(mo6, Nov(6), new ProductionConsumptionLine(5m, ComponentLineNo: 1, LocationCode: SubV3, Lot: "T-1")));
        string? po6 = null;
        if (withPo)
        {
            po6 = PoNo(h.Run(SubcontractPo(V3, Nov(6), SubcontractLine(mo6, 10, poQuantity, 12.50m))));
            h.Run(IssuePo(po6));
        }

        return new GSubDocs(mo1.Order, mo6, po6);
    }

    /// <summary>A new harness with G-SUB.</summary>
    public static (ManufacturingHarness H, GSubDocs Docs) GSubHarness(bool withPo = true, decimal poQuantity = 5m)
    {
        var h = NewHarness();
        var docs = GSub(h, withPo, poQuantity);
        return (h, docs);
    }

    /// <summary>A purchase order with the lines (header location PLANT: the header keeps its required location; subcontract lines have none).</summary>
    public static CreatePurchaseOrder SubcontractPo(Guid vendor, DateOnly date, params PurchaseOrderLineInput[] lines) => new(Id(), vendor, date, Plant, lines);

    public static string PoNo(ExecutionResult result) => No(result, PoSeries);

    public static string GrNo(ExecutionResult result) => No(result, GrSeries);

    public static string PiNo(ExecutionResult result) => No(result, PiSeries);

    /// <summary>GR-6: a receipt on PO-6 line 1.</summary>
    public static PostPurchaseReceipt Gr6(string po6, DateOnly date, decimal quantity, SubcontractUnit? forUnit = null)
    {
        var line = RcLine(1, quantity);
        return Receive(po6, date, forUnit is null ? line : line.WithForUnit(forUnit));
    }

    /// <summary>A unit of TP with a lot (MF149's <c>forUnit</c>).</summary>
    public static SubcontractUnit TpLot(string lot) => new(Tp, Lot: lot);

    /// <summary>PI-6: V3's invoice matching <paramref name="receiptNo"/> line 1 (unique vendor invoice numbers).</summary>
    public static PostPurchaseInvoice SubInvoice(string receiptNo, DateOnly date, decimal quantity, decimal unitPrice) =>
        new(Id(), V3, "V3-" + Guid.NewGuid().ToString("N")[..12], date, date, [new PurchaseLine("Painting", quantity, unitPrice, Account: null, ReceiptNo: receiptNo, ReceiptLineNo: 1)]);

    /// <summary>The credit memo of a whole invoice (<c>purchase.post-credit-memo</c>, reason from the default context).</summary>
    public static PostPurchaseCreditMemo CreditOf(string invoiceNo, DateOnly date) => new(Id(), invoiceNo, date);

    /// <summary>The reversal of a purchase receipt (reason from the default context).</summary>
    public static ReversePurchaseReceipt ReverseReceipt(string receiptNo, DateOnly date) => new(Id(), receiptNo, date);

    // --- reading -------------------------------------------------------------------------------------------------------------

    /// <summary>A result's primary journal lines on <paramref name="account"/>.</summary>
    public static JournalLine[] LinesOn(ExecutionResult result, string account) =>
        [.. result.JournalEntries.SelectMany(e => e.Lines).Where(l => l.Ledger is null && l.Account == account)];

    /// <summary>A result's WIP lines with this order's production reference, summed.</summary>
    public static decimal WipIn(ExecutionResult result, string orderNo) =>
        LinesOn(result, Wip).Where(l => l.CostObject == ProductionRef(orderNo)).Sum(l => l.Amount.Amount);

    /// <summary>The order's operation as the order stream keeps it.</summary>
    public static ProductionOperation Operation(InMemoryKernel kernel, string orderNo, int operationNo) =>
        Assert.Single(Order(kernel, orderNo)!.Operations, o => o.OperationNo == operationNo);

    /// <summary>GRNI with V3 as the party: minus what V3 delivered and has not invoiced.</summary>
    public static decimal GrniV3(InMemoryKernel kernel) => Balance(kernel, Grni, Vendor(V3));

    /// <summary>The CA lines on <paramref name="account"/> with this order's production reference, as (posting date, amount).</summary>
    public static (DateOnly Date, decimal Amount)[] CaOn(InMemoryKernel kernel, string account, string orderNo) =>
        [.. CaEntries(kernel)
            .SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null && l.Account == account && l.CostObject == ProductionRef(orderNo)).Select(l => (e.Entry.PostingDate, l.Amount.Amount)))
            .GroupBy(x => x.PostingDate)
            .Select(g => (g.Key, g.Sum(x => x.Amount)))
            .Where(x => x.Item2 != 0m)
            .OrderBy(x => x.Key)];

    /// <summary>The variance and loss accounts a standard order's WIP can end on (section 9 and 7c).</summary>
    public static readonly string[] VarianceAndLossAccounts =
        [MaterialUsage, MaterialCost, LabourRate, LabourEfficiency, MachineRate, MachineEfficiency, OverheadVariance, SubcontractingVariance, CostDifference, AbnormalLoss];

    /// <summary>The order's lines on every variance and loss account.</summary>
    public static decimal VariancesOf(InMemoryKernel kernel, string orderNo) =>
        VarianceAndLossAccounts.Sum(a => ByOrder(kernel, a, orderNo));
}
