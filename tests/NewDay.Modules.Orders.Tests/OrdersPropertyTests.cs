using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md "Invariants (property-tested)", the O1 part: random sequences of purchase orders (create, change,
/// issue, close, reopen, cancel), receipts, receipt reversals, matched and unmatched purchase invoices at random prices in
/// EUR and USD, credit memos and their reversals, and inventory issues in between, with dates moving forward and refused
/// commands included, and (O3) return shipments to vendors, their reversals, and vendor credit memos matched to return
/// lines and their reversals. After every command:
/// <list type="bullet">
/// <item>GRNI = receipts not yet invoiced − returns not credited, per vendor and in total, against the test's own model
/// (<see cref="OrdersModel"/>, which re-derives every take) and against <c>purchase.received-not-invoiced</c>, and as of
/// every posting date;</item>
/// <item>inventory = value on hand per item and location, no negative stock;</item>
/// <item>quantity bounds per order line and receipt line; cost conserved per receipt line; every price difference split
/// exactly into its stock share and the price-difference account;</item>
/// <item>the kernel harness: simulate equals execute and writes nothing, a refusal changes nothing, a retry is a duplicate,
/// replay rebuilds identical state and read models.</item>
/// </list>
/// </summary>
public sealed class OrdersPropertyTests
{
    private static readonly string[] Items = [W, P];
    private static readonly string[] Locations = [Main, Shop];
    private static readonly decimal[] Prices = [0m, 0.125m, 1.01m, 3.333333m, 12.50m, 100.00m];
    private static readonly decimal[] PriceFactors = [1m, 1.1m, 0.9m, 1.333333m, 0.5m, 2m];

    /// <summary>One step: eight small numbers that pick the command and its parameters from the current state.</summary>
    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[8];

    private static readonly Gen<int[][]> Steps = Step.Array[1, 35];

    private static InMemoryKernel Fresh() => NewKernel();

    private static DateOnly DateOf(int i) => Nov(Math.Min(10 + (i / 4), 28));

    private static T Pick<T>(IReadOnlyList<T> list, int n) => list[n % list.Count];

    /// <summary>
    /// Turns step <paramref name="i"/> into a command, reading the committed events through the model so that most
    /// commands are valid; some are refused on purpose (over-receipts, over-invoicing, wrong state).
    /// </summary>
    internal static Command ToCommand(OrdersModel model, int[] s, int i)
    {
        var date = DateOf(i);
        var orders = model.Orders.Values.OrderBy(o => o.No, StringComparer.Ordinal).ToArray();
        var issued = orders.Where(o => o.Status == PurchaseOrderStatus.Issued).ToArray();
        var receipts = model.Receipts.Values.OrderBy(r => r.No, StringComparer.Ordinal).ToArray();
        var kind = orders.Length == 0 ? 0 : s[0] % 20;

        switch (kind)
        {
            case 0:
            case 1:
            {
                var usd = s[1] % 3 == 0;
                var lines = Enumerable.Range(0, 1 + (s[2] % 2)).Select(k =>
                {
                    var item = (s[3] >> k) % 4 == 0 ? P : W;
                    var location = item == P ? Shop : Pick(Locations, s[4] >> k);
                    return PoLine(item, 1 + ((s[5] >> k) % 8), Pick(Prices, s[6] >> k), location, (s[7] >> k) % 3 == 0 ? DeptOf("OPS") : null);
                }).ToArray();
                return usd ? CreatePoIn(Usd, V2, date, Main, lines) : CreatePo(V1, date, Main, lines);
            }

            case 2:
                return Issue(Pick(orders, s[1]).No);

            case 3:
            {
                var order = Pick(orders, s[1]);
                var lines = order.Lines.Select((x, k) => k == s[2] % order.Lines.Count
                        ? PoLine(x.Value.Item, 1 + (s[3] % 10), Pick(Prices, s[4]), x.Value.Location, lineNo: x.Key)
                        : PoLine(x.Value.Item, x.Value.Ordered, x.Value.UnitPrice, x.Value.Location, lineNo: x.Key))
                    .ToList();
                if (s[5] % 5 == 0)
                {
                    lines.Add(PoLine(W, 2m, 1.00m, Shop));
                }

                return Change(order.No, [.. lines]);
            }

            case 4:
                return new ClosePurchaseOrder(Id(), Pick(orders, s[1]).No);
            case 5:
                return new ReopenPurchaseOrder(Id(), Pick(orders, s[1]).No);
            case 6:
                return new CancelPurchaseOrder(Id(), Pick(orders, s[1]).No);

            case 7:
            case 8:
            case 9:
            {
                var order = issued.Length > 0 ? Pick(issued, s[1]) : Pick(orders, s[1]);
                var (lineNo, line) = order.Lines.ElementAt(s[2] % order.Lines.Count);
                var outstanding = Math.Max(0m, line.Ordered - line.Received);
                var quantity = s[4] % 7 == 0 ? outstanding + 1 : Math.Max(1m, Math.Min(outstanding, 1 + (s[3] % 4)));
                var bin = line.Location == Main ? (s[5] % 2 == 0 ? A01 : A02) : null;
                var lot = line.Item == P ? (s[6] % 2 == 0 ? "L-1" : "L-2") : null;
                return Receive(order.No, date, RcLine(lineNo, quantity, bin, lot));
            }

            case 10:
                return receipts.Length == 0 ? Issue(Pick(orders, s[1]).No) : ReverseReceipt(Pick(receipts, s[1]).No, date);

            case 11:
            case 12:
            case 13:
            {
                var open = model.OpenLines().Where(l => l.NotInvoicedQuantity > 0).ToArray();
                if (open.Length == 0)
                {
                    return Invoice(V1, $"U-{i}", date, Unmatched("Services", 1m, 10.00m, OtherExpense));
                }

                var first = Pick(open, s[1]);
                var receipt = model.Receipts[first.ReceiptNo];
                var lines = new List<PurchaseLine>();
                foreach (var line in new[] { first }.Concat(open.Where(l => l != first && model.Receipts[l.ReceiptNo].Vendor == receipt.Vendor && model.Receipts[l.ReceiptNo].Currency == receipt.Currency).Take(s[2] % 2)))
                {
                    var quantity = s[3] % 9 == 0 ? line.NotInvoicedQuantity + 1 : Math.Max(1m, Math.Min(line.NotInvoicedQuantity, 1 + (s[4] % 3)));
                    // The price comes from the line's own order: a second matched line may be another receipt's, of
                    // another order of the same vendor and currency (#471).
                    var order = model.Orders[model.Receipts[line.ReceiptNo].OrderNo];
                    var price = decimal.Round(order.Lines[line.OrderLineNo].UnitPrice * Pick(PriceFactors, s[5]), 6, MidpointRounding.AwayFromZero);
                    lines.Add(Matched(line.ReceiptNo, line.LineNo, quantity, price));
                }

                if (s[6] % 4 == 0)
                {
                    lines.Add(Unmatched("Freight", 1m, 5.00m, OtherExpense));
                }

                return receipt.Currency == Usd
                    ? InvoiceIn(Usd, receipt.Vendor, $"VI-{i}", date, [.. lines])
                    : Invoice(receipt.Vendor, $"VI-{i}", date, [.. lines]);
            }

            case 14:
            {
                var invoices = model.Invoices.Where(x => !x.Value.Credited).Select(x => x.Key).Order(StringComparer.Ordinal).ToArray();
                var memos = model.CreditMemos.Where(x => !x.Value.Reversed).Select(x => x.Key).Order(StringComparer.Ordinal).ToArray();
                if (s[1] % 2 == 0 && invoices.Length > 0)
                {
                    return CreditMemo(Pick(invoices, s[2]), date);
                }

                return memos.Length > 0 ? ReverseCreditMemo(Pick(memos, s[2]), date) : StockIssue(date, Shop, IssueLine(W, 1m));
            }

            case 16:
            case 17:
            {
                // O3: a return shipment of an open receipt line, now and then more than is left (purchase.over-return).
                var open = model.OpenLines().Where(l => l.Quantity - l.Returned > 0).ToArray();
                if (open.Length == 0)
                {
                    return ToCommand(model, As(s, 7), i); // nothing to return yet: receive
                }

                // Every other time, a line with invoiced units still on hand, returning more than its uninvoiced rest, so that
                // the return has an invoiced part and case 18 finds a return line for the vendor to credit.
                var invoiced = open.Where(l => l.Quantity - l.Returned - l.NotInvoicedQuantity > 0).ToArray();
                if (s[5] % 2 == 0 && invoiced.Length > 0)
                {
                    var target = Pick(invoiced, s[1]);
                    var rest = target.Quantity - target.Returned;
                    var over = Math.Min(rest, target.NotInvoicedQuantity + 1 + (s[2] % 3));
                    return ReturnToVendor(model.Receipts[target.ReceiptNo].Vendor, date, PrtLine(target.ReceiptNo, target.LineNo, over, target.Bin, target.Lot));
                }

                var line = Pick(open, s[1]);
                var left = line.Quantity - line.Returned;
                var quantity = s[3] % 8 == 0 ? left + 1 : Math.Max(1m, Math.Min(left, 1 + (s[2] % 4)));
                return ReturnToVendor(model.Receipts[line.ReceiptNo].Vendor, date, PrtLine(line.ReceiptNo, line.LineNo, quantity, line.Bin, line.Lot));
            }

            case 15 when model.OpenReturnLines().Any(l => l.NotCreditedQuantity > 0):
            case 18:
            {
                // O3: the vendor's credit memo (kind 15 too while a return line is open, so credits are not rare) matched to a return line not credited, at a random price, in the receipt's currency.
                var open = model.OpenReturnLines().Where(l => l.NotCreditedQuantity > 0).ToArray();
                if (open.Length == 0)
                {
                    // Nothing to credit yet: return invoiced units if there are any, else invoice a receipt, so that the
                    // receipt → invoice → return → vendor credit path is reached in most samples, not by chance.
                    var returnable = model.OpenLines().Any(l => l.Quantity - l.Returned - l.NotInvoicedQuantity > 0);
                    return ToCommand(model, returnable ? As(s, 16, invoicedReturn: true) : As(s, 11), i);
                }

                var line = Pick(open, s[1]);
                var receipt = model.Receipts[line.ReceiptNo];
                var quantity = s[3] % 9 == 0 ? line.NotCreditedQuantity + 1 : Math.Max(1m, Math.Min(line.NotCreditedQuantity, 1 + (s[2] % 3)));
                var price = decimal.Round(model.Orders[receipt.OrderNo].Lines[receipt.Lines[line.ReceiptLineNo].OrderLineNo].UnitPrice * Pick(PriceFactors, s[4]), 6, MidpointRounding.AwayFromZero);
                var memoLine = ForReturn(line.ReturnNo, line.LineNo, quantity, price);
                return receipt.Currency == Usd
                    ? VendorCreditIn(Usd, receipt.Vendor, $"CN-{i}", date, memoLine)
                    : VendorCredit(receipt.Vendor, $"CN-{i}", date, memoLine);
            }

            case 19:
            {
                // O3: reverse a return (refused while it is credited, purchase.return-credited).
                var returns = model.Returns.Values.Where(r => r.ReversedOn is null).OrderBy(r => r.No, StringComparer.Ordinal).ToArray();
                return returns.Length == 0 ? ToCommand(model, As(s, 16), i) : ReverseReturnToVendor(Pick(returns, s[1]).No, date);
            }

            default:
            {
                var location = Pick(Locations, s[1]);
                return StockIssue(date, location, IssueLine(W, 1 + (s[2] % 3), location == Main ? (s[3] % 2 == 0 ? A01 : A02) : null));
            }
        }
    }

    /// <summary>The step <paramref name="s"/> as another kind (a fallback); <paramref name="invoicedReturn"/> makes kind 16 pick invoiced units.</summary>
    private static int[] As(int[] s, int kind, bool invoicedReturn = false)
    {
        var copy = (int[])s.Clone();
        copy[0] = kind;
        if (invoicedReturn)
        {
            copy[5] = 2 * (copy[5] / 2);
        }

        return copy;
    }

    private static OrdersModel ModelOf(InMemoryKernel kernel) => OrdersModel.From(kernel.Log.Select(e => e.Event));

    /// <summary>Totals across every sample, so the O3 part of the property cannot pass vacuously.</summary>
    private sealed class Coverage
    {
        public int Returns { get; set; }

        public int InvoicedReturns { get; set; }

        public int VendorCredits { get; set; }

        public int ReturnReversals { get; set; }

        public int InvoiceCredits { get; set; }
    }

    /// <summary>Runs the steps: each command is simulated, then executed, and compared; refusals must change nothing.</summary>
    private static (InMemoryKernel Kernel, List<Command> Committed) RunSteps(int[][] steps, Action<InMemoryKernel>? afterEach = null, Coverage? coverage = null)
    {
        var kernel = Fresh();
        var committed = new List<Command>();
        for (var i = 0; i < steps.Length; i++)
        {
            var command = ToCommand(ModelOf(kernel), steps[i], i);
            var before = (kernel.Log.Count, kernel.Journal.Count, Json(kernel.NumberSeries()));
            var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(before == (kernel.Log.Count, kernel.Journal.Count, Json(kernel.NumberSeries())), "A simulation wrote.");

            var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(Describe(simulated) == Describe(executed), $"Simulate and execute disagree on {ContractNameAttribute.Of(command.GetType())}:{Environment.NewLine}{Describe(simulated)}{Environment.NewLine}{Describe(executed)}");
            if (executed.Committed)
            {
                committed.Add(command);
                if (coverage is not null)
                {
                    var returned = Emitted<PurchaseReturnShipmentPosted>(executed);
                    coverage.Returns += returned.Length;
                    coverage.InvoicedReturns += returned.Count(r => r.Lines.Any(l => l.InvoicedQuantity > 0));
                    coverage.VendorCredits += Emitted<PurchaseReturnShipmentCredited>(executed).Length;
                    coverage.ReturnReversals += Emitted<PurchaseReturnShipmentReversed>(executed).Length;
                    coverage.InvoiceCredits += Emitted<PurchaseReceiptInvoiceCredited>(executed).Length;
                }
            }
            else
            {
                Assert.True(before == (kernel.Log.Count, kernel.Journal.Count, Json(kernel.NumberSeries())), $"A refused {ContractNameAttribute.Of(command.GetType())} wrote: {Json(executed.Errors)}");
                Assert.All(executed.Errors, e => Assert.False(e.Code.StartsWith("kernel.conflict", StringComparison.Ordinal), e.Code));
            }

            afterEach?.Invoke(kernel);
        }

        return (kernel, committed);
    }

    /// <summary>
    /// A fixed walk through the generator that always reaches a vendor credit: create W 4 at MAIN, issue, receive 4, invoice
    /// 3, return 3 (1 uninvoiced, 2 invoiced), credit the 2 invoiced, then try to reverse the credited return
    /// (purchase.return-credited), then credit the invoice (MJ1: allowed, gives back only the 1 kept unit).
    /// It runs before the random samples so the O3 credit path is checked on every run.
    /// </summary>
    private static readonly int[][] ReturnCreditPath =
    [
        [0, 1, 0, 1, 0, 3, 4, 0],
        [2, 0, 0, 0, 0, 0, 0, 0],
        [7, 0, 0, 3, 1, 0, 0, 0],
        [11, 0, 0, 1, 5, 0, 1, 0],
        [16, 0, 1, 0, 0, 0, 0, 0],
        [18, 0, 1, 1, 0, 0, 0, 0],
        [19, 0, 0, 0, 0, 0, 0, 0],
        [14, 0, 0, 0, 0, 0, 0, 0],
    ];

    /// <summary>
    /// A fixed walk through the generator that reaches the return reversal the path above refuses (#502): create W 4 at
    /// MAIN, issue, receive 4, return 2 (uninvoiced), reverse the return. With <see cref="ReturnCreditPath"/> it runs
    /// before the random samples, so every O3 path the coverage names is reached on every run, whatever the seed.
    /// </summary>
    private static readonly int[][] ReturnReversalPath =
    [
        [0, 1, 0, 1, 0, 3, 4, 0],
        [2, 0, 0, 0, 0, 0, 0, 0],
        [7, 0, 0, 3, 1, 0, 0, 0],
        [16, 0, 1, 1, 0, 1, 0, 0],
        [19, 0, 0, 0, 0, 0, 0, 0],
    ];

    /// <summary>Runs the steps with every invariant after each command, then retries, replay and read models.</summary>
    private static void CheckSteps(int[][] steps, Coverage coverage)
    {
        var (kernel, committed) = RunSteps(steps, AllInvariants, coverage);

        // A retry of anything committed is a duplicate and changes nothing.
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;
        foreach (var command in committed)
        {
            Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Duplicate, $"A retry of {ContractNameAttribute.Of(command.GetType())} must be a duplicate.");
        }

        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));

        // Replay rebuilds identical state, and the read models answer the same.
        LedgerAssert.Balanced(kernel);
        AuditAssert.EveryEntryAudited(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
        var replayed = kernel.Replay();
        Assert.Equal(Json(ReadModels(kernel)), Json(ReadModels(replayed)));
        AllInvariants(replayed);
    }

    [Fact]
    public void GRNI_equals_receipts_not_invoiced_and_every_invariant_holds_after_every_command()
    {
        // The fixed path first: it must reach exactly one invoiced return and one vendor credit, and the reversal of the
        // credited return must be refused, so the credit path is covered on every run, not by chance.
        var path = new Coverage();
        CheckSteps(ReturnCreditPath, path);
        Assert.True((path.Returns, path.InvoicedReturns, path.VendorCredits, path.ReturnReversals, path.InvoiceCredits) == (1, 1, 1, 0, 1), Json(path));

        var reversal = new Coverage();
        CheckSteps(ReturnReversalPath, reversal);
        Assert.True((reversal.Returns, reversal.InvoicedReturns, reversal.ReturnReversals) == (1, 0, 1), Json(reversal));

        // A failing sample throws CsCheckException, whose message starts with the seed ("Set seed: \"…\" or -e
        // CsCheck_Seed=… to reproduce") followed by the shrunk steps from print, and the failed assertion as the inner
        // exception. Rerun with that seed (CsCheck_Seed) to reproduce one failure, and keep the message in the issue.
        var coverage = new Coverage();
        Steps.Sample(
            steps => CheckSteps(steps, coverage),
            iter: 60, // the generator's fallbacks walk receipt → invoice → return → vendor credit (cases 16–19)
            threads: 1,
            print: steps => Json(steps));

        // The random samples must reach the O3 paths too, or the property proves little about them. Every O3 path is
        // reached by the fixed paths above whatever the seed; the bounds here sit below what any seed draws (60 runs of
        // 60 samples: 17 returns or more, 5 invoiced returns). Return reversals are no longer required of the samples:
        // one measured run drew a single one, the same flake as #502.
        Assert.True(coverage.Returns > 5 && coverage.InvoicedReturns > 0, Json(coverage));
    }

    [Fact]
    public void The_kernel_harness_holds_over_stateless_sequences_of_order_commands()
    {
        // Stateless commands over fixed names (PO-1..3, GR-1..6, PI-1..4): mostly refused or partly valid, which exercises
        // refusals; the harness checks simulate = execute, refusals change nothing, every entry is audited and balances,
        // every suggestion has a next step, and replay rebuilds state.
        var command = Gen.Select(Gen.Int[0, 7], Gen.Int[1, 6], Gen.Int[1, 2], Gen.Int[1, 5], (k, n, line, q) => k switch
        {
            0 => n % 2 == 0 ? CreatePoIn(Usd, V2, Nov(10), Shop, PoLine(W, q + 2, 3.333333m)) : (Command)CreatePo(V1, Nov(10), Shop, PoLine(W, q + 2, 3.333333m)),
            1 => Issue("PO-" + (1 + (n % 3))),
            2 => Receive("PO-" + (1 + (n % 3)), Nov(11), RcLine(line, q)),
            3 => Invoice(V1, $"S-{n}-{q}", Nov(12), Matched("GR-" + n, line, q, 3.50m)),
            4 => ReverseReceipt("GR-" + n, Nov(12)),
            5 => CreditMemo("PI-" + (1 + (n % 4)), Nov(13)),
            6 => ReverseCreditMemo("PC-" + (1 + (n % 2)), Nov(14)),
            _ => new ClosePurchaseOrder(Id(), "PO-" + (1 + (n % 3))),
        });

        KernelProperties.Check(Fresh, command, invariant: AllInvariants, iterations: 60, maxLength: 20);
    }

    [Fact]
    public void Reverse_is_undo_for_a_receipt_and_credit_memo_then_its_reversal_restore_the_matching()
    {
        Gen.Select(Steps, Gen.Int[1, 6], Gen.Int[0, PriceFactors.Length - 1]).Sample(
            sample =>
            {
                var (history, quantity, factor) = sample;
                var (kernel, _) = RunSteps(history);
                var date = Nov(28);

                var order = No(Run(kernel, CreatePo(V1, date, Shop, PoLine(W, quantity, 12.50m))));
                Run(kernel, Issue(order));
                var receipt = No(Run(kernel, Receive(order, date, RcLine(1, quantity))));
                var received = Snapshot(kernel);

                var invoice = No(Run(kernel, Invoice(V1, "UNDO-" + receipt, date, Matched(receipt, 1, quantity, Math.Round(12.50m * PriceFactors[factor], 6, MidpointRounding.AwayFromZero)))));
                var invoiced = Snapshot(kernel);

                var memo = No(Run(kernel, CreditMemo(invoice, date)));
                Assert.Equal(received.Grni, Snapshot(kernel).Grni);
                Assert.Equal(received.Quantities, Snapshot(kernel).Quantities);
                Assert.Equal(received.Balances, Snapshot(kernel).Balances);

                Run(kernel, ReverseCreditMemo(memo, date));
                Assert.Equal(invoiced, Snapshot(kernel));

                // The receipt is matched again, so it cannot be reversed until it is credited.
                Error(Refuse(kernel, ReverseReceipt(receipt, date)), "purchase.receipt-invoiced");
                AllInvariants(kernel);
            },
            iter: 30,
            threads: 1,
            print: sample => Print(sample));
    }

    [Fact]
    public void Reverse_is_undo_for_a_receipt_nothing_else_touched()
    {
        Gen.Select(Steps, Gen.Int[1, 6], Gen.Int[0, Prices.Length - 1], Gen.Int[0, 1]).Sample(
            sample =>
            {
                var (history, quantity, price, atMain) = sample;
                var (kernel, _) = RunSteps(history);
                var date = Nov(28);
                var order = No(Run(kernel, CreatePo(V1, date, atMain == 1 ? Main : Shop, PoLine(W, quantity, Prices[price], dimensions: DeptOf("OPS")))));
                Run(kernel, Issue(order));
                var before = Snapshot(kernel);

                var receipt = No(Run(kernel, Receive(order, date, RcLine(1, quantity, atMain == 1 ? A02 : null))));
                Run(kernel, ReverseReceipt(receipt, date));

                Assert.Equal(before, Snapshot(kernel));
                AllInvariants(kernel);
            },
            iter: 40,
            threads: 1,
            print: sample => Print(sample));
    }

    [Fact]
    public void Reverse_is_undo_for_a_return_and_a_vendor_credit_then_its_reversal_restores_the_return()
    {
        // O3: after any history, receive W at SHOP, invoice part of it, return some (the uninvoiced part first), credit
        // the returned invoiced part and reverse the credit, then reverse the return: each step back leaves GRNI, the
        // quantities and every balance as before (nothing else touches this stock in between).
        Gen.Select(Steps, Gen.Int[2, 6], Gen.Int[0, 5], Gen.Int[0, PriceFactors.Length - 1]).Sample(
            sample =>
            {
                var (history, quantity, seed, factor) = sample;
                var (kernel, _) = RunSteps(history);
                var date = Nov(28);
                var order = No(Run(kernel, CreatePo(V1, date, Shop, PoLine(W, quantity, 12.50m))));
                Run(kernel, Issue(order));
                var receipt = No(Run(kernel, Receive(order, date, RcLine(1, quantity))));
                var invoicedQuantity = 1 + (seed % (quantity - 1));
                Run(kernel, Invoice(V1, "RET-" + receipt, date, Matched(receipt, 1, invoicedQuantity, Math.Round(12.50m * PriceFactors[factor], 6, MidpointRounding.AwayFromZero))));
                var before = Snapshot(kernel);

                var returned = No(Run(kernel, ReturnToVendor(V1, date, PrtLine(receipt, 1, quantity))));
                var afterReturn = Snapshot(kernel);
                Assert.NotEqual(before.Grni, afterReturn.Grni);
                AllInvariants(kernel);

                var memo = No(Run(kernel, VendorCredit(V1, "CN-" + returned, date, ForReturn(returned, 1, invoicedQuantity, 12.50m))));
                Error(Refuse(kernel, ReverseReturnToVendor(returned, date)), "purchase.return-credited");
                Run(kernel, ReverseCreditMemo(memo, date));
                Assert.Equal(afterReturn, Snapshot(kernel));

                Run(kernel, ReverseReturnToVendor(returned, date));
                Assert.Equal(before, Snapshot(kernel));
                AllInvariants(kernel);
            },
            iter: 30,
            threads: 1,
            print: sample => Print(sample));
    }

    // --- snapshots and invariants --------------------------------------------------------------------------------------

    private sealed record State(string Grni, string Quantities, string Balances);

    /// <summary>GRNI per vendor, order line received quantities, receipt lines not invoiced, stock, and every balance.</summary>
    private static State Snapshot(InMemoryKernel kernel)
    {
        var model = ModelOf(kernel);
        var grni = Json(new[] { V1, V2 }.Select(v => Balance(kernel, Grni, Party(v))).Append(Balance(kernel, Grni)));
        var quantities = Json(new
        {
            orders = model.Orders.Values.OrderBy(o => o.No, StringComparer.Ordinal).Select(o => o.No + ":" + string.Join(",", o.Lines.Select(l => l.Key + "=" + l.Value.Received))),
            receipts = model.OpenLines().Select(l => $"{l.ReceiptNo}/{l.LineNo}={l.NotInvoicedQuantity}/{l.NotInvoicedValue}/{l.Returned}"),
            returns = model.OpenReturnLines().Select(l => $"{l.ReturnNo}/{l.LineNo}={l.NotCreditedQuantity}/{l.NotCreditedValue}"),
            stock = Items.SelectMany(i => Locations.Select(l => $"{i}/{l}={Position(kernel, i, l)}")),
        });
        var balances = Json(LedgerAssert.TrialBalance(kernel).Where(b => b.Value != 0).OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Key + "=" + b.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        return new State(grni, quantities, balances);
    }

    private static object ReadModels(InMemoryKernel kernel) => new
    {
        notInvoiced = Sync(NotInvoiced(kernel)).Select(r => $"{r.ReceiptNo}/{r.ReceiptLineNo}={r.Quantity}/{r.Value}").Order(StringComparer.Ordinal).ToArray(),
        orders = Sync(All<PurchaseOrderListRow>(kernel, OrderReadNames.PurchaseOrderList)).Select(r => $"{r.No}:{r.Status}:{r.ReceiptStatus}:{r.InvoiceStatus}:{r.NetTotal}").ToArray(),
        open = Sync(All<OpenPurchaseOrderLineRow>(kernel, OrderReadNames.OpenOrderLines)).Select(r => $"{r.OrderNo}/{r.LineNo}={r.Outstanding}").Order(StringComparer.Ordinal).ToArray(),
    };

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    /// <summary>The O1 invariants on a kernel's committed state.</summary>
    internal static void AllInvariants(InMemoryKernel kernel)
    {
        var model = ModelOf(kernel);
        model.AssertBounds();

        // GRNI = receipts not invoiced: per vendor, in total, and against the read model.
        Assert.Equal(-model.NotInvoiced(), Balance(kernel, Grni));
        foreach (var vendor in new[] { V1, V2 })
        {
            Assert.Equal(-model.NotInvoiced(vendor), Balance(kernel, Grni, Party(vendor)));
        }

        Assert.All(PrimaryLines(kernel).Where(l => l.Account == Grni), l => Assert.NotNull(l.Party));

        // ... equal to the read model row by row: a row per receipt line not invoiced, and (O3) a row per return line not
        // credited, signed negative (its quantity is compared by magnitude).
        var rows = Sync(NotInvoiced(kernel));
        // Review m4 (#194): a return row is keyed by the receipt line it returns against and names its return shipment.
        Assert.Equal(
            model.OpenLines().Where(l => l.NotInvoicedQuantity > 0).Select(l => FormattableString.Invariant($"{l.ReceiptNo}/{l.LineNo}/={l.NotInvoicedQuantity:0.######}/{l.NotInvoicedValue:0.00}"))
                .Concat(model.OpenReturnLines().Where(l => l.NotCreditedQuantity > 0).Select(l => FormattableString.Invariant($"{l.ReceiptNo}/{l.ReceiptLineNo}/{l.ReturnNo}={l.NotCreditedQuantity:0.######}/{-l.NotCreditedValue:0.00}")))
                .Order(StringComparer.Ordinal),
            rows.Select(r => FormattableString.Invariant($"{r.ReceiptNo}/{r.ReceiptLineNo}/{r.ReturnShipmentNo}={Math.Abs(r.Quantity):0.######}/{r.Value:0.00}")).Order(StringComparer.Ordinal));
        foreach (var vendor in new[] { V1, V2 })
        {
            Assert.Equal(-Balance(kernel, Grni, Party(vendor)), rows.Where(r => r.VendorId == vendor).Sum(r => r.Value));
        }

        // ... and as of every posting date.
        foreach (var date in model.Dates())
        {
            Assert.True(-model.NotInvoicedAsOf(date) == BalanceAsOf(kernel, Grni, date), $"GRNI as of {date:yyyy-MM-dd} is {BalanceAsOf(kernel, Grni, date)}, receipts not invoiced {model.NotInvoicedAsOf(date)}.");
        }

        // The price difference is split exactly into the stock share and the price-difference account.
        Assert.Equal(model.PriceDifferenceStays, Balance(kernel, PriceDifference));
        decimal shares = 0;

        // Inventory = value on hand; no negative stock; the stock ledger sums to the position.
        foreach (var item in Items)
        {
            foreach (var location in Locations)
            {
                var state = Stock(kernel, item, location);
                var quantity = state?.Quantity ?? 0m;
                var value = state?.Value ?? 0m;
                Assert.All(state?.Buckets ?? [], b => Assert.True(b.Quantity >= 0, $"{item}/{location} bucket {b.Bin}/{b.Lot} is {b.Quantity}."));
                Assert.True(value >= 0, $"{item}/{location} value is {value}.");
                Assert.True(quantity != 0 || value == 0, $"{item}/{location} holds {value} at quantity 0.");
                Assert.Equal(value, StockBalance(kernel, item, location));

                var version = StockVersion(kernel, item, location);
                var movements = Enumerable.Range(1, (int)version).Select(v => Movement(kernel, item, location, v)!).ToArray();
                Assert.Equal(value, movements.Sum(m => m.Lines.Sum(l => l.Value)));
                Assert.Equal(quantity, movements.Sum(m => m.Lines.Sum(l => l.Quantity)));
                Assert.All(movements.Where(m => m.Kind == StockMovementKind.PriceDifference).SelectMany(m => m.Lines), l =>
                {
                    Assert.Equal((0m, StockValuation.Revalue), (l.Quantity, l.Valuation));
                    Assert.NotNull(l.Paired);
                });
                shares += movements.Where(m => m.Kind == StockMovementKind.PriceDifference).Sum(m => m.Lines.Sum(l => l.Value));

                // O3: a return to a vendor goes out fixed to its receipt line, with the vendor as party; its reversal follows it.
                Assert.All(movements.Where(m => m.Kind == StockMovementKind.PurchaseReturn).SelectMany(m => m.Lines), l =>
                {
                    Assert.True(l.Quantity < 0 && l.Value <= 0, $"{item}/{location}: a purchase-return line of {l.Quantity} at {l.Value}.");
                    Assert.Equal(StockValuation.Fixed, l.Valuation);
                    Assert.NotNull(l.Paired);
                    Assert.NotNull(l.Party);
                });
                Assert.Equal(
                    model.OpenReturnLines().Concat(model.Returns.Values.Where(r => r.ReversedOn is not null).SelectMany(r => r.Lines.Values))
                        .Where(l => model.Receipts[l.ReceiptNo].Lines[l.ReceiptLineNo] is var rl && rl.Item == item && rl.Location == location).Sum(l => l.Quantity),
                    -movements.Where(m => m.Kind == StockMovementKind.PurchaseReturn).Sum(m => m.Lines.Sum(l => l.Quantity)));
                for (var v = 1; v < movements.Length; v++)
                {
                    Assert.True(movements[v].PostingDate >= movements[v - 1].PostingDate, $"{item}/{location} version {v + 1} is backdated.");
                }
            }
        }

        Assert.Equal(model.SharesToStock, shares);
        Assert.Equal(Balance(kernel, InventoryAccount), PrimaryLines(kernel).Where(l => l.Account == InventoryAccount && l.Stock is not null).Sum(l => l.Amount.Amount));
    }
}
