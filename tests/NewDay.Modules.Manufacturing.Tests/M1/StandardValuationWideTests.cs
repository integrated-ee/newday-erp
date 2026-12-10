using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Inventory.Tests.B;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Review ruling R9: MF47 widened. Random histories of B and NUT interleave stock receipts (with and without a unit cost),
/// issues, transfers, counts, <c>stock.reverse</c>, purchase receipts and returns, sales shipments, sales returns and
/// their reversals, and activations of new standards. After every commit: every entry balances, every standard stream's
/// value is round(Q × s) for the standard active then, and the inventory account per stock reference equals that value.
/// A step that the system refuses (a reversal that would go negative, say) must be a typed refusal that writes nothing.
/// The costing worker runs after each step and posts nothing on a standard stream; replay rebuilds the state.
/// </summary>
public sealed class StandardValuationWideTests
{
    private static readonly decimal[] Prices = [4.00m, 4.10m, 3.95m, 0.333333m, 0.35m, 4.123456m];

    private static readonly decimal[] NewStandards = [4.20m, 3.80m, 0.333334m, 0.40m, 4.000001m, 5.55m];

    private const int Kinds = 13;

    private sealed class History
    {
        public Dictionary<string, decimal> Standards { get; } = new(StringComparer.Ordinal) { [B] = 4.00m, [Nut] = 0.333333m };

        public List<string> StockDocuments { get; } = [];

        public List<string> Receipts { get; } = [];

        public List<string> Shipments { get; } = [];

        public List<string> SalesReturns { get; } = [];

        public int Versions { get; set; }
    }

    private static Command[]? Plan(InMemoryKernel kernel, History history, (int Kind, int Which, int Quantity, int Pick) step, DateOnly date, out string? series)
    {
        var (kind, which, quantity, pick) = step;
        var item = which == 0 ? B : Nut;
        var plant = Position(kernel, item, Plant).Quantity;
        var shop = Position(kernel, item, Shop).Quantity;
        series = null;
        switch (kind)
        {
            case 0:
                series = "ST";
                return [StockIn(date, Plant, RLine(item, quantity, Prices[pick % Prices.Length], offset: Adjustment))];
            case 1:
                series = "ST";
                return [StockIn(date, Shop, RLine(item, quantity, null))];
            case 2 when plant >= quantity:
                series = "ST";
                return [StockOut(date, Plant, ILine(item, quantity))];
            case 3 when plant >= quantity:
                series = "ST";
                return [new PostStockTransfer(Id(), date, Plant, Shop, [new StockTransferLine(item, quantity)])];
            case 4 when shop >= quantity:
                series = "ST";
                return [new PostStockTransfer(Id(), date, Shop, Plant, [new StockTransferLine(item, quantity)])];
            case 5:
                var code = $"W-{++history.Versions}";
                return [CostVersion(code, date), Set(code, item, NewStandards[pick % NewStandards.Length]), Activate(item, code, date)];
            case 6 when history.StockDocuments.Count > 0:
                return [new ReverseStockDocument(Id(), history.StockDocuments[pick % history.StockDocuments.Count], date)];
            case 7:
                series = "ST";
                var counted = Math.Max(0m, plant + (pick % 4) - 1);
                return [new PostStockCount(Id(), date, Plant, date, [Members.Jaan], "Spot count", [new StockCountLine(item, counted)])];
            case 8:
                return [Po(V1, date, Plant, PoLine(item, quantity, Prices[pick % Prices.Length]))];
            case 9 when history.Receipts.Count > 0:
                return [new PostPurchaseReturnShipment(Id(), V1, date, [new PurchaseReturnShipmentLineInput(history.Receipts[pick % history.Receipts.Count], 1, 1m)])];
            case 10 when plant >= quantity:
                return [new CreateSalesOrder(Id(), C1, date, Plant, [new SalesOrderLineInput(item, quantity, 9.00m)])];
            case 11 when history.Shipments.Count > 0:
                return [new PostSalesReturnReceipt(Id(), C1, date, [new SalesReturnReceiptLineInput(history.Shipments[pick % history.Shipments.Count], 1, 1m)])];
            case 12 when history.SalesReturns.Count > 0:
                return [new ReverseSalesReturnReceipt(Id(), history.SalesReturns[pick % history.SalesReturns.Count], date)];
            default:
                return null;
        }
    }

    private static void AssertTypedRefusal(ExecutionResult result)
    {
        Assert.False(result.Committed);
        Assert.NotEmpty(result.Errors);
        Assert.All(result.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A refusal must be typed, not {e.Code}."));
    }

    private static void AssertRule(InMemoryKernel kernel, History history, ExecutionResult result)
    {
        foreach (var entry in result.JournalEntries)
        {
            Assert.Equal(0m, entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount));
        }

        foreach (var (no, standard) in history.Standards)
        {
            foreach (var location in new[] { Plant, Shop })
            {
                var (q, v) = Position(kernel, no, location);
                Assert.Equal(Round2(q * standard), v);
                Assert.Equal(v, StockBalance(kernel, InventoryAccount, no, location));
            }
        }
    }

    [Fact]
    public void R9_property_standard_streams_stay_at_round_Q_times_s_through_every_kind_of_posting_and_activation()
    {
        var step = Gen.Select(Gen.Int[0, Kinds - 1], Gen.Int[0, 1], Gen.Int[1, 5], Gen.Int[0, 99]);
        var committed = new int[Kinds];

        // Kind 12 (reverse a sales return) commits only after a 10 (sales order and shipment) and an 11 (return) in the
        // same sample, so with CsCheck's random seed some runs of 40 samples never reached it ("Kind 12 never
        // committed", #502). A scripted history that commits every kind runs first, so the coverage check below no longer
        // depends on the seed; the random samples still explore the interleavings.
        (int, int, int, int)[] scripted =
        [
            (0, 0, 5, 0), (2, 0, 1, 0), (3, 0, 1, 0), (5, 0, 1, 0), (6, 0, 1, 0), (7, 0, 1, 2),
            (8, 0, 2, 0), (9, 0, 1, 0), (10, 0, 2, 0), (11, 0, 1, 0), (12, 0, 1, 0),
        ];
        RunHistory(scripted);
        foreach (var kind in scripted.Select(s => s.Item1))
        {
            Assert.True(committed[kind] > 0, $"The scripted history must commit kind {kind}: {string.Join(",", committed)}");
        }

        step.Array[4, 20].Sample(
            steps => RunHistory(steps),
            iter: 40,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => s.ToString())));

        // The samples must reach every kind that the ruling names, or the property proves little about it.
        foreach (var kind in new[] { 0, 2, 3, 5, 6, 7, 8, 9, 10, 11, 12 })
        {
            Assert.True(committed[kind] > 0, $"Kind {kind} never committed: {string.Join(",", committed)}");
        }

        void RunHistory((int, int, int, int)[] steps)
        {
            var kernel = NewKernel(GStock());
            var harness = new CostingHarness(kernel, Company);
            var history = new History();
            var date = Nov(2);
            foreach (var s in steps)
            {
                date = date.AddDays(1);
                var plan = Plan(kernel, history, s, date, out var series);
                if (plan is null)
                {
                    continue;
                }

                var ok = true;
                foreach (var command in plan)
                {
                    var result = harness.Execute(command);
                    if (!result.Committed)
                    {
                        AssertTypedRefusal(result);
                        ok = false;
                        break;
                    }

                    if (command is ActivateStandardCost activate)
                    {
                        history.Standards[activate.ItemNo] = Entry(kernel, activate.ItemNo, activate.VersionCode).Elements.Total;
                    }

                    AssertRule(kernel, history, result);

                    if (series is not null && result.Numbers.Any(n => n.Series == series))
                    {
                        history.StockDocuments.Add(No(result, series));
                    }

                    // Follow-ups that make an order into a document: issue and receive, release and ship.
                    if (command is CreatePurchaseOrder po)
                    {
                        var orderNo = No(result, "PO");
                        harness.Run(IssuePo(orderNo));
                        var receipt = harness.Run(Receive(orderNo, date, RcLine(1, po.Lines[0].Quantity)));
                        AssertRule(kernel, history, receipt);
                        history.Receipts.Add(No(receipt, "GR"));
                    }
                    else if (command is CreateSalesOrder so)
                    {
                        var orderNo = No(result, "SO");
                        harness.Run(new ReleaseSalesOrder(Id(), orderNo));
                        var shipment = harness.Run(new PostSalesShipment(Id(), orderNo, date, [new SalesShipmentLineInput(1, so.Lines[0].Quantity)]));
                        AssertRule(kernel, history, shipment);
                        history.Shipments.Add(No(shipment, "SH"));
                    }
                    else if (command is PostSalesReturnReceipt)
                    {
                        history.SalesReturns.Add(No(result, "SRT"));
                    }
                }

                if (ok)
                {
                    committed[s.Item1]++;
                }
            }

            Assert.DoesNotContain(
                kernel.Journal.Where(e => e.Entry.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true).SelectMany(e => e.Entry.Lines),
                l => l.Stock is { } stock && history.Standards.ContainsKey(stock.Item) && l.Amount.Amount != 0m);
            ReplayAssert.RebuildsIdenticalState(kernel);
        }
    }
}
