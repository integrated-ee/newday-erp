using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md "Invariants (property-tested)", the O2 part: random sequences of sales orders (create, change,
/// release, close, reopen, cancel), shipments, shipment reversals, invoices from shipments (with unmatched lines, at random
/// prices, in EUR and USD), credit memos and their reversals, and inventory receipts and issues in between, and (O3) return
/// receipts, their reversals and partial credit memos (some naming a return), with dates moving forward and refused
/// commands included. After every command:
/// <list type="bullet">
/// <item>SNI = shipments not yet invoiced at provisional value, per customer and in total, against the test's own model
/// (<see cref="SalesOrdersModel"/>, which re-derives every take), against <c>sales.shipped-not-invoiced</c>, and as of
/// every posting date; COGS = the takes of invoices less the give-backs of credit memos (average cost);</item>
/// <item>inventory = value on hand per item and location, no negative stock, and the O1 invariants
/// (<see cref="OrdersPropertyTests.AllInvariants"/>);</item>
/// <item>quantity bounds per order line and shipment line; no cent created or lost by the takes;</item>
/// <item><c>item.availability</c> agrees with stock and the orders;</item>
/// <item>the kernel harness: simulate equals execute and writes nothing, a refusal changes nothing, a retry is a
/// duplicate, replay rebuilds identical state and read models.</item>
/// </list>
/// </summary>
public sealed class SalesPropertyTests
{
    private static readonly string[] Locations = [Main, Shop];
    private static readonly Guid[] Customers = [C1, C2];
    private static readonly decimal[] Prices = [0m, 0.125m, 3.333333m, 12.50m, 20.00m, 100.00m];
    private static readonly decimal[] PriceFactors = [1m, 1.1m, 0.9m, 0.5m];
    private static readonly decimal[] Costs = [0.125m, 1.01m, 3.333333m, 12.50m, 99.99m];

    private static readonly Gen<int[]> Step = Gen.Int[0, 9999].Array[8];

    private static readonly Gen<int[][]> Steps = Step.Array[1, 35];

    /// <summary>The sales givens with stock to sell: W/MAIN 20 at 12.50 in A-01, W/SHOP 10 at 3.333333.</summary>
    private static InMemoryKernel Fresh() => NewSalesKernel(StockIn(Nov(2), Main, W, 20m, 12.50m, A01), StockIn(Nov(2), Shop, W, 10m, 3.333333m));

    private static DateOnly DateOf(int i) => Nov(Math.Min(10 + (i / 4), 28));

    private static T Pick<T>(IReadOnlyList<T> list, int n) => list[n % list.Count];

    /// <summary>A bin at MAIN that holds the item if there is one, else A-01 (a refusal then).</summary>
    private static string BinAtMain(InMemoryKernel kernel, string item, int n)
    {
        var buckets = Stock(kernel, item, Main)?.Buckets.Where(b => b.Quantity > 0 && b.Bin is not null).Select(b => b.Bin!).Order(StringComparer.Ordinal).ToArray() ?? [];
        return buckets.Length == 0 ? A01 : Pick(buckets, n);
    }

    /// <summary>Turns step <paramref name="i"/> into a command, reading the committed events through the model so most commands are valid.</summary>
    internal static Command ToCommand(InMemoryKernel kernel, SalesOrdersModel model, int[] s, int i)
    {
        var date = DateOf(i);
        var orders = model.Orders.Values.OrderBy(o => o.No, StringComparer.Ordinal).ToArray();
        var released = orders.Where(o => o.Status == SalesOrderStatus.Released).ToArray();
        var shipments = model.Shipments.Values.OrderBy(x => x.No, StringComparer.Ordinal).ToArray();
        var kind = orders.Length == 0 ? 0 : s[0] % 24;

        switch (kind)
        {
            case 0:
            case 1:
            {
                var usd = s[1] % 5 == 0;
                var lines = Enumerable.Range(0, 1 + (s[3] % 2)).Select(k =>
                    SoLine(W, 1 + ((s[5] >> k) % 6), Pick(Prices, s[6] >> k), Pick(Locations, s[4] >> k), (s[7] >> k) % 3 == 0 ? SalesDept : null)).ToArray();
                return usd ? CreateSoIn(Usd, C2, date, Main, lines) : CreateSo(Pick(Customers, s[2]), date, Main, lines);
            }

            case 2:
            case 3:
                return Release(Pick(orders, s[1]).No);

            case 4:
            {
                var order = Pick(orders, s[1]);
                var lines = order.Lines.Select((x, k) => k == s[2] % order.Lines.Count
                        ? SoLine(x.Value.Item, 1 + (s[3] % 8), Pick(Prices, s[4]), x.Value.Location, lineNo: x.Key)
                        : SoLine(x.Value.Item, x.Value.Ordered, x.Value.UnitPrice, x.Value.Location, lineNo: x.Key))
                    .ToList();
                if (s[5] % 5 == 0)
                {
                    lines.Add(SoLine(W, 2m, 5.00m, Shop));
                }

                return ChangeSo(order.No, [.. lines]);
            }

            case 5:
                return CloseSo(Pick(orders, s[1]).No);
            case 6:
                return ReopenSo(Pick(orders, s[1]).No);
            case 7:
                return CancelSo(Pick(orders, s[1]).No);

            case 8:
            case 9:
            case 10:
            case 11:
            {
                var order = released.Length > 0 ? Pick(released, s[1]) : Pick(orders, s[1]);
                var (lineNo, line) = order.Lines.ElementAt(s[2] % order.Lines.Count);
                var outstanding = Math.Max(0m, line.Ordered - line.Shipped);
                var quantity = s[4] % 7 == 0 ? outstanding + 1 : Math.Max(1m, Math.Min(outstanding, 1 + (s[3] % 4)));
                var bin = line.Location == Main ? BinAtMain(kernel, line.Item, s[5]) : null;
                return Ship(order.No, date, ShLine(lineNo, quantity, bin));
            }

            case 12:
                return shipments.Length == 0 ? Release(Pick(orders, s[1]).No) : ReverseShipment(Pick(shipments, s[1]).No, date);

            case 13:
            case 14:
            case 15:
            {
                var open = model.OpenLines().Where(l => l.NotInvoicedQuantity > 0).ToArray();
                if (open.Length == 0)
                {
                    return SalesInvoice(Pick(Customers, s[1]), date, PlainLine("Services", 1m, 10.00m, "SERVICES"));
                }

                var first = Pick(open, s[1]);
                var shipment = model.Shipments[first.ShipmentNo];
                var lines = new List<SalesLine>();
                foreach (var line in new[] { first }.Concat(open.Where(l => l != first && model.Shipments[l.ShipmentNo].Customer == shipment.Customer && model.Shipments[l.ShipmentNo].Currency == shipment.Currency).Take(s[2] % 2)))
                {
                    var quantity = s[3] % 9 == 0 ? line.NotInvoicedQuantity + 1 : Math.Max(1m, Math.Min(line.NotInvoicedQuantity, 1 + (s[4] % 3)));
                    var order = model.Orders[model.Shipments[line.ShipmentNo].OrderNo];
                    var price = decimal.Round(order.Lines[line.OrderLineNo].UnitPrice * Pick(PriceFactors, s[5]), 6, MidpointRounding.AwayFromZero);
                    lines.Add(FromShipment(line.ShipmentNo, line.LineNo, quantity, price));
                }

                if (s[6] % 4 == 0)
                {
                    lines.Add(PlainLine("Delivery", 1m, 5.00m));
                }

                // Now and then the other customer, which must be refused (sales.shipment-customer-mismatch).
                var customer = s[7] % 13 == 0 ? (shipment.Customer == C1 ? C2 : C1) : shipment.Customer;
                return shipment.Currency == Usd
                    ? SalesInvoiceIn(Usd, customer, date, [.. lines])
                    : SalesInvoice(customer, date, [.. lines]);
            }

            case 16:
            case 19:
            {
                // Credit memos prefer invoices matched to shipments (the fallback Services invoices touch no SNI), so
                // credits of shipment invoices and their reversals are common.
                var invoices = model.Invoices.Where(x => !x.Value.Credited).Select(x => x.Key).Order(StringComparer.Ordinal).ToArray();
                var matched = invoices.Where(no => model.Shipments.Values.SelectMany(x => x.Lines.Values).Any(l => l.Takes.Any(t => t.InvoiceNo == no))).ToArray();
                var memos = model.CreditMemos.Where(x => !x.Value.Reversed).Select(x => x.Key).Order(StringComparer.Ordinal).ToArray();
                if (s[1] % 3 != 0 && invoices.Length > 0)
                {
                    return SalesCreditMemo(matched.Length > 0 && s[3] % 4 != 0 ? Pick(matched, s[2]) : Pick(invoices, s[2]), date);
                }

                return memos.Length > 0 ? ReverseSalesMemo(Pick(memos, s[2]), date) : StockIn(date, Shop, W, 2m, 4.00m);
            }

            case 17:
            {
                var location = Pick(Locations, s[1]);
                return StockIn(date, location, W, 1 + (s[2] % 6), Pick(Costs, s[3]), location == Main ? (s[4] % 2 == 0 ? A01 : A02) : null);
            }

            case 20:
            case 21:
            {
                // O3: a return receipt of an open shipment line, now and then more than is left (sales.over-return) or from
                // the other customer (sales.return-customer-mismatch).
                var open = model.OpenLines().Where(l => l.Quantity - l.Returned > 0).ToArray();
                if (open.Length == 0)
                {
                    return StockIn(date, Shop, W, 2m, 4.00m);
                }

                var line = Pick(open, s[1]);
                var left = line.Quantity - line.Returned;
                var quantity = s[3] % 8 == 0 ? left + 1 : Math.Max(1m, Math.Min(left, 1 + (s[2] % 4)));
                var customer = model.Shipments[line.ShipmentNo].Customer;
                return ReturnFromCustomer(s[4] % 13 == 0 ? (customer == C1 ? C2 : C1) : customer, date, SrtLine(line.ShipmentNo, line.LineNo, quantity, line.Bin));
            }

            case 22:
            {
                // O3: reverse a return receipt.
                var returns = model.Returns.Values.Where(r => r.ReversedOn is null).OrderBy(r => r.No, StringComparer.Ordinal).ToArray();
                return returns.Length == 0 ? StockIn(date, Shop, W, 2m, 4.00m) : ReverseReturnFromCustomer(Pick(returns, s[1]).No, date);
            }

            case 23:
            {
                // O3 (S4): a partial credit memo of an invoice line, preferring lines matched to shipments, naming one of the
                // line's return receipts now and then; over-credits are refused (sales-credit-memo.over-credited).
                var lines = model.InvoiceLines.Keys.OrderBy(k => k.InvoiceNo, StringComparer.Ordinal).ThenBy(k => k.LineNo).ToArray();
                if (lines.Length == 0)
                {
                    return StockIn(date, Shop, W, 2m, 4.00m);
                }

                var matched = lines.Where(k => model.InvoiceLines[k].ShipmentNo is not null).ToArray();
                var key = matched.Length > 0 && s[2] % 4 != 0 ? Pick(matched, s[1]) : Pick(lines, s[1]);
                var invoiced = model.InvoiceLines[key];
                var quantity = Math.Max(1m, Math.Min(invoiced.Quantity, 1 + (s[3] % 3)));
                var returned = invoiced.ShipmentNo is null
                    ? null
                    : model.Returns.Values.Where(r => r.ReversedOn is null).SelectMany(r => r.Lines)
                        .FirstOrDefault(l => l.ShipmentNo == invoiced.ShipmentNo && l.ShipmentLineNo == invoiced.ShipmentLineNo && model.NotCreditedReturned(l) > 0);
                return returned is not null && s[4] % 2 == 0
                    ? PartialCreditMemo(key.InvoiceNo, date, CmLine(key.LineNo, Math.Min(quantity, model.NotCreditedReturned(returned)), returned.ReturnNo, returned.LineNo))
                    : PartialCreditMemo(key.InvoiceNo, date, CmLine(key.LineNo, quantity));
            }

            default:
            {
                var location = Pick(Locations, s[1]);
                return StockIssue(date, location, IssueLine(W, 1 + (s[2] % 3), location == Main ? BinAtMain(kernel, W, s[3]) : null));
            }
        }
    }

    private static SalesOrdersModel ModelOf(InMemoryKernel kernel) => SalesOrdersModel.From(kernel.Log.Select(e => e.Event));

    /// <summary>Totals across every sample, so the property cannot pass vacuously.</summary>
    private sealed class Coverage
    {
        public int Shipments { get; set; }

        public int Takes { get; set; }

        public int Credits { get; set; }

        public int Reversals { get; set; }

        public int Refusals { get; set; }

        public int Returns { get; set; }

        public int InvoicedReturns { get; set; }

        public int ReturnReversals { get; set; }

        public int PartialCredits { get; set; }

        public int AttributedCredits { get; set; }
    }

    /// <summary>
    /// Review M1/M2 (#194): a partial credit memo (lines given) never gives anything back to SNI. A line that names no
    /// return credits min(quantity, the shipment line's returned, invoiced units not yet credited) of its returns, oldest
    /// first; a line naming a return line credits that return line for its quantity.
    /// </summary>
    private static void AttributedAsReviewed(SalesOrdersModel before, PostSalesCreditMemo memo, ExecutionResult executed)
    {
        Assert.Empty(Emitted<SalesShipmentInvoiceCredited>(executed));
        var credited = Emitted<SalesReturnReceiptCredited>(executed).SelectMany(c => c.Lines.Select(l => (c.ReturnReceiptNo, l.LineNo, l.Quantity))).ToArray();
        var expected = new List<(string ReturnNo, int LineNo, decimal Quantity)>();
        foreach (var line in memo.Lines!)
        {
            var invoiced = before.InvoiceLines[(memo.InvoiceNo, line.InvoiceLineNo)];
            if (line.ReturnReceiptNo is { } named)
            {
                expected.Add((named, line.ReturnLineNo ?? 1, line.Quantity));
                continue;
            }

            if (invoiced.ShipmentNo is null)
            {
                continue;
            }

            var left = line.Quantity;
            foreach (var r in before.Returns.Values.Where(r => r.ReversedOn is null).OrderBy(r => r.No.Length).ThenBy(r => r.No, StringComparer.Ordinal)
                         .SelectMany(r => r.Lines).Where(l => l.ShipmentNo == invoiced.ShipmentNo && l.ShipmentLineNo == invoiced.ShipmentLineNo))
            {
                var take = Math.Min(left, before.NotCreditedReturned(r) - expected.Where(e => e.ReturnNo == r.ReturnNo && e.LineNo == r.LineNo).Sum(e => e.Quantity));
                if (take > 0)
                {
                    expected.Add((r.ReturnNo, r.LineNo, take));
                    left -= take;
                }
            }
        }

        Assert.Equal(
            expected.GroupBy(e => (e.ReturnNo, e.LineNo)).Select(g => $"{g.Key.ReturnNo}/{g.Key.LineNo}={g.Sum(e => e.Quantity):0.######}").Order(StringComparer.Ordinal),
            credited.GroupBy(e => (e.ReturnReceiptNo, e.LineNo)).Select(g => $"{g.Key.ReturnReceiptNo}/{g.Key.LineNo}={g.Sum(e => e.Quantity):0.######}").Order(StringComparer.Ordinal));
    }

    /// <summary>Runs the steps: each command is simulated, then executed, and compared; refusals must change nothing.</summary>
    private static (InMemoryKernel Kernel, List<Command> Committed) RunSteps(int[][] steps, Action<InMemoryKernel>? afterEach = null, Coverage? coverage = null)
    {
        var kernel = Fresh();
        var committed = new List<Command>();
        for (var i = 0; i < steps.Length; i++)
        {
            var model = ModelOf(kernel);
            var command = ToCommand(kernel, model, steps[i], i);
            var before = (kernel.Log.Count, kernel.Journal.Count, Json(kernel.NumberSeries()));
            var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(before == (kernel.Log.Count, kernel.Journal.Count, Json(kernel.NumberSeries())), "A simulation wrote.");

            var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(Describe(simulated) == Describe(executed), $"Simulate and execute disagree on {ContractNameAttribute.Of(command.GetType())}:{Environment.NewLine}{Describe(simulated)}{Environment.NewLine}{Describe(executed)}");
            if (executed.Committed)
            {
                committed.Add(command);
                if (command is PostSalesCreditMemo { Lines.Count: > 0 } partial)
                {
                    AttributedAsReviewed(model, partial, executed);
                }

                if (coverage is not null)
                {
                    coverage.AttributedCredits += Emitted<SalesReturnReceiptCredited>(executed).Length;
                    coverage.Shipments += Emitted<SalesShipmentPosted>(executed).Length;
                    coverage.Takes += Emitted<SalesShipmentInvoiced>(executed).Length;
                    coverage.Credits += Emitted<SalesShipmentInvoiceCredited>(executed).Length;
                    coverage.Reversals += Emitted<SalesShipmentReversed>(executed).Length;
                    var returned = Emitted<SalesReturnReceiptPosted>(executed);
                    coverage.Returns += returned.Length;
                    coverage.InvoicedReturns += returned.Count(r => r.Lines.Any(l => l.InvoicedQuantity > 0));
                    coverage.ReturnReversals += Emitted<SalesReturnReceiptReversed>(executed).Length;
                    coverage.PartialCredits += command is PostSalesCreditMemo { Lines.Count: > 0 } ? 1 : 0;
                }
            }
            else
            {
                Assert.True(before == (kernel.Log.Count, kernel.Journal.Count, Json(kernel.NumberSeries())), $"A refused {ContractNameAttribute.Of(command.GetType())} wrote: {Json(executed.Errors)}");
                Assert.NotEmpty(executed.Errors);
                Assert.All(executed.Errors, e => Assert.False(e.Code.StartsWith("kernel.conflict", StringComparison.Ordinal), e.Code));
                if (coverage is not null)
                {
                    coverage.Refusals++;
                }
            }

            afterEach?.Invoke(kernel);
        }

        return (kernel, committed);
    }

    /// <summary>
    /// A fixed walk through the generator that always reaches an attributed credit (review M1/M2): SO-1 C1 W 4 × 20.00 at
    /// MAIN, released, SH-1 ships 4, SI-1 invoices 3, SRT-1 returns 4 (1 uninvoiced, 3 invoiced), then an unnamed partial
    /// credit of 3 on SI-1 line 1, which must credit SRT-1's 3 and give nothing back to SNI. It runs before the random
    /// samples so the attribution check is made on every run.
    /// </summary>
    private static readonly int[][] ReturnCreditPath =
    [
        [0, 1, 0, 0, 0, 3, 4, 1],
        [2, 0, 0, 0, 0, 0, 0, 0],
        [8, 0, 0, 3, 1, 0, 0, 0],
        [13, 0, 0, 1, 2, 0, 1, 1],
        [20, 0, 3, 1, 1, 0, 0, 0],
        [23, 0, 1, 2, 1, 0, 0, 0],
    ];

    /// <summary>
    /// A fixed walk through the generator that commits each kind the coverage counts and the return path above does not
    /// (#502): SO-1 C1 W 4 × 20.00 at MAIN, released, a shipment of 5 refused (over-shipped), SH-1 ships 4, SI-1 invoices
    /// 3, a full credit memo of SI-1 gives the 3 back to SNI, SRT-1 returns 2 (uninvoiced), SRT-1 is reversed, SH-1 is
    /// reversed. Together with <see cref="ReturnCreditPath"/> it runs before the random samples, so every path the
    /// coverage check names is reached on every run, whatever CsCheck's seed draws.
    /// </summary>
    private static readonly int[][] EveryKindPath =
    [
        [0, 1, 0, 0, 0, 3, 4, 1],
        [2, 0, 0, 0, 0, 0, 0, 0],
        [8, 0, 0, 0, 7, 0, 0, 0],
        [8, 0, 0, 3, 1, 0, 0, 0],
        [13, 0, 0, 1, 2, 0, 1, 1],
        [16, 1, 0, 1, 0, 0, 0, 0],
        [20, 0, 1, 1, 1, 0, 0, 0],
        [22, 0, 0, 0, 0, 0, 0, 0],
        [12, 0, 0, 0, 0, 0, 0, 0],
    ];

    /// <summary>Runs the steps with every invariant after each command, then retries, replay and read models.</summary>
    private static void CheckSteps(int[][] steps, Coverage coverage)
    {
        var (kernel, committed) = RunSteps(steps, AllSalesInvariants, coverage);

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
        AllSalesInvariants(replayed);
    }

    [Fact]
    public void SNI_equals_shipments_not_invoiced_inventory_equals_stock_value_and_every_invariant_holds_after_every_command()
    {
        var path = new Coverage();
        CheckSteps(ReturnCreditPath, path);
        Assert.True((path.Shipments, path.Takes, path.Returns, path.InvoicedReturns, path.PartialCredits, path.AttributedCredits) == (1, 1, 1, 1, 1, 1), Json(path));

        // The scripted histories reach every path the coverage names on every run (#502): before, the random samples had
        // to draw them, and a run with no invoiced return failed although nothing was wrong.
        var scripted = new Coverage();
        CheckSteps(EveryKindPath, scripted);
        Assert.True((scripted.Shipments, scripted.Takes, scripted.Credits, scripted.Reversals, scripted.Refusals, scripted.Returns, scripted.ReturnReversals) == (1, 1, 1, 1, 1, 1, 1), Json(scripted));

        var coverage = new Coverage();
        Steps.Sample(
            steps => CheckSteps(steps, coverage),
            iter: 100, // 40 left matched credits and takes too rare: some runs drew none (coverage below)
            threads: 1,
            print: steps => Json(steps));

        // The random samples must still explore the interleavings, or the property proves little. Every path the coverage
        // names is reached by the scripted histories above whatever the seed; the bounds here sit below what any seed
        // draws (60 runs of 100 samples: shipments 62 or more, takes 15, returns 8, refusals 447, reversals 2, partial
        // credits 18). Invoiced returns, credits and return reversals are no longer required of the samples: some runs
        // drew none and failed although nothing was wrong (#502).
        Assert.True(
            coverage.Shipments > 20 && coverage.Takes > 5 && coverage.Returns > 0 && coverage.Refusals > 0 && coverage.Reversals > 0 && coverage.PartialCredits > 0,
            Json(coverage));
    }

    [Fact]
    public void The_kernel_harness_holds_over_stateless_sequences_of_sales_order_commands()
    {
        // Stateless commands over fixed names (SO-1..3, SH-1..6, SI-1..4, SC-1..2): mostly refused or partly valid, which
        // exercises refusals; the harness checks simulate = execute, refusals change nothing, every entry is audited and
        // balances, every suggestion has a next step, and replay rebuilds state.
        var command = Gen.Select(Gen.Int[0, 8], Gen.Int[1, 6], Gen.Int[1, 2], Gen.Int[1, 5], (k, n, line, q) => k switch
        {
            0 => n % 2 == 0 ? CreateSoIn(Usd, C2, Nov(10), Shop, SoLine(W, q + 2, 3.333333m)) : (Command)CreateSo(C1, Nov(10), Shop, SoLine(W, q + 2, 3.333333m)),
            1 => Release("SO-" + (1 + (n % 3))),
            2 => Ship("SO-" + (1 + (n % 3)), Nov(11), ShLine(line, q)),
            3 => SalesInvoice(n % 3 == 0 ? C2 : C1, Nov(12), FromShipment("SH-" + n, line, q, 3.50m)),
            4 => ReverseShipment("SH-" + n, Nov(12)),
            5 => SalesCreditMemo("SI-" + (1 + (n % 4)), Nov(13)),
            6 => ReverseSalesMemo("SC-" + (1 + (n % 2)), Nov(14)),
            7 => CloseSo("SO-" + (1 + (n % 3))),
            _ => CancelSo("SO-" + (1 + (n % 3))),
        });

        KernelProperties.Check(Fresh, command, invariant: AllSalesInvariants, iterations: 60, maxLength: 20);
    }

    [Fact]
    public void Reverse_is_undo_for_a_shipment_nothing_else_touched()
    {
        Gen.Select(Steps, Gen.Int[1, 6], Gen.Int[0, Costs.Length - 1], Gen.Int[0, 1]).Sample(
            sample =>
            {
                var (history, quantity, cost, atMain) = sample;
                var (kernel, _) = RunSteps(history);
                var date = Nov(28);
                var location = atMain == 1 ? Main : Shop;
                var bin = atMain == 1 ? A02 : null;
                Run(kernel, StockIn(date, location, W, quantity, Costs[cost], bin));
                var order = No(Run(kernel, CreateSo(C1, date, location, SoLine(W, quantity, 20.00m, dimensions: SalesDept))));
                Run(kernel, Release(order));
                var before = Snapshot(kernel);

                var shipment = No(Run(kernel, Ship(order, date, ShLine(1, quantity, bin))));
                Assert.NotEqual(before, Snapshot(kernel));
                Run(kernel, ReverseShipment(shipment, date));

                Assert.Equal(before, Snapshot(kernel));
                AllSalesInvariants(kernel);
            },
            iter: 30,
            threads: 1,
            print: sample => Print(sample));
    }

    [Fact]
    public void Reverse_is_undo_for_a_credit_memo_and_its_reversal_restores_the_matching()
    {
        Gen.Select(Steps, Gen.Int[1, 6], Gen.Int[0, PriceFactors.Length - 1]).Sample(
            sample =>
            {
                var (history, quantity, factor) = sample;
                var (kernel, _) = RunSteps(history);
                var date = Nov(28);

                Run(kernel, StockIn(date, Shop, W, quantity, 3.333333m));
                var order = No(Run(kernel, CreateSo(C2, date, Shop, SoLine(W, quantity, 7.77m))));
                Run(kernel, Release(order));
                var shipment = No(Run(kernel, Ship(order, date, ShLine(1, quantity))));
                var shipped = Snapshot(kernel);

                var invoice = No(Run(kernel, SalesInvoice(C2, date, FromShipment(shipment, 1, quantity, decimal.Round(7.77m * PriceFactors[factor], 6, MidpointRounding.AwayFromZero)))));
                var invoiced = Snapshot(kernel);
                Assert.NotEqual(shipped.Sni, invoiced.Sni);

                var memo = No(Run(kernel, SalesCreditMemo(invoice, date)));
                Assert.Equal(shipped.Sni, Snapshot(kernel).Sni);
                Assert.Equal(shipped.Quantities, Snapshot(kernel).Quantities);
                Assert.Equal(shipped.Balances, Snapshot(kernel).Balances);

                Run(kernel, ReverseSalesMemo(memo, date));
                Assert.Equal(invoiced, Snapshot(kernel));

                // The shipment is matched again, so it cannot be reversed until it is credited.
                Error(Refuse(kernel, ReverseShipment(shipment, date)), "sales.shipment-invoiced");
                AllSalesInvariants(kernel);
            },
            iter: 30,
            threads: 1,
            print: sample => Print(sample));
    }

    [Fact]
    public void Reverse_is_undo_for_a_return_receipt_nothing_else_touched()
    {
        // O3: after any history, ship W from SHOP, invoice part of it, take some back (the uninvoiced part first), then
        // reverse the return: SNI, COGS, the quantities and every balance are as before the return.
        Gen.Select(Steps, Gen.Int[2, 6], Gen.Int[0, 5], Gen.Int[0, Costs.Length - 1]).Sample(
            sample =>
            {
                var (history, quantity, seed, cost) = sample;
                var (kernel, _) = RunSteps(history);
                var date = Nov(28);
                Run(kernel, StockIn(date, Shop, W, quantity, Costs[cost]));
                var order = No(Run(kernel, CreateSo(C1, date, Shop, SoLine(W, quantity, 20.00m, dimensions: SalesDept))));
                Run(kernel, Release(order));
                var shipment = No(Run(kernel, Ship(order, date, ShLine(1, quantity))));
                Run(kernel, SalesInvoice(C1, date, FromShipment(shipment, 1, 1 + (seed % (quantity - 1)), 20.00m, SalesDept)));
                var before = Snapshot(kernel);

                var returned = No(Run(kernel, ReturnFromCustomer(C1, date, SrtLine(shipment, 1, quantity))));
                Assert.NotEqual(before, Snapshot(kernel));
                AllSalesInvariants(kernel);
                Error(Refuse(kernel, ReverseShipment(shipment, date)), "sales.shipment-returned");

                Run(kernel, ReverseReturnFromCustomer(returned, date));
                Assert.Equal(before, Snapshot(kernel));
                AllSalesInvariants(kernel);
            },
            iter: 30,
            threads: 1,
            print: sample => Print(sample));
    }

    // --- snapshots and invariants --------------------------------------------------------------------------------------

    private sealed record State(string Sni, string Quantities, string Balances);

    /// <summary>SNI and COGS per customer, order line shipped quantities, shipment lines not invoiced, stock, and every balance.</summary>
    private static State Snapshot(InMemoryKernel kernel)
    {
        var model = ModelOf(kernel);
        var sni = Json(Customers.Select(c => Balance(kernel, Sni, CustomerParty(c))).Append(Balance(kernel, Sni)).Concat(Customers.Select(c => Balance(kernel, Cogs, CustomerParty(c)))));
        var quantities = Json(new
        {
            orders = model.Orders.Values.OrderBy(o => o.No, StringComparer.Ordinal).Select(o => o.No + ":" + string.Join(",", o.Lines.Select(l => l.Key + "=" + l.Value.Shipped))),
            shipments = model.OpenLines().Select(l => $"{l.ShipmentNo}/{l.LineNo}={l.NotInvoicedQuantity}/{l.NotInvoicedValue}/{l.Returned}/{l.ReturnedValue}"),
            stock = Locations.Select(l => $"{W}/{l}={Position(kernel, W, l)}"),
        });
        var balances = Json(LedgerAssert.TrialBalance(kernel).Where(b => b.Value != 0).OrderBy(b => b.Key, StringComparer.Ordinal).Select(b => b.Key + "=" + b.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)));
        return new State(sni, quantities, balances);
    }

    private static object ReadModels(InMemoryKernel kernel) => new
    {
        sni = Sync(ShippedNotInvoiced(kernel)).Select(r => $"{r.ShipmentNo}/{r.ShipmentLineNo}={r.Quantity}/{r.Value}").Order(StringComparer.Ordinal).ToArray(),
        orders = Sync(All<SalesOrderListRow>(kernel, OrderReadNames.SalesOrderList)).Select(r => $"{r.No}:{r.Status}:{r.ShipmentStatus}:{r.InvoiceStatus}:{r.NetTotal}").ToArray(),
        open = Sync(All<OpenSalesOrderLineRow>(kernel, OrderReadNames.SalesOpenOrderLines)).Select(r => $"{r.OrderNo}/{r.LineNo}={r.Outstanding}").Order(StringComparer.Ordinal).ToArray(),
        shipments = Sync(All<SalesShipmentListRow>(kernel, OrderReadNames.ShipmentList)).Select(r => r.No).ToArray(),
        availability = Sync(Availability(kernel)).Select(r => $"{r.ItemNo}/{r.LocationCode}={r.OnHand}/{r.OnSalesOrders}/{r.OnPurchaseOrders}/{r.Available}/{r.Projected}").Order(StringComparer.Ordinal).ToArray(),
    };

    private static T Sync<T>(Task<T> task) => task.GetAwaiter().GetResult();

    private static string Line(decimal quantity, decimal value) => FormattableString.Invariant($"{quantity:0.######}/{value:0.00}");

    /// <summary>The O2 invariants (and the O1 ones) on a kernel's committed state.</summary>
    internal static void AllSalesInvariants(InMemoryKernel kernel)
    {
        var model = ModelOf(kernel);
        model.AssertBounds();

        // SNI = shipments not invoiced: per customer, in total, every SNI line with a party.
        Assert.Equal(model.NotInvoiced(), Balance(kernel, Sni));
        foreach (var customer in Customers)
        {
            Assert.Equal(model.NotInvoiced(customer), Balance(kernel, Sni, CustomerParty(customer)));
        }

        Assert.All(PrimaryLines(kernel).Where(l => l.Account == Sni || l.Account == Cogs), l => Assert.NotNull(l.Party));

        // ... equal to the read model, row by row and per customer ...
        var rows = Sync(ShippedNotInvoiced(kernel));
        Assert.Equal(
            model.OpenLines().Where(l => l.NotInvoicedQuantity > 0).Select(l => $"{l.ShipmentNo}/{l.LineNo}={Line(l.NotInvoicedQuantity, l.NotInvoicedValue)}").Order(StringComparer.Ordinal),
            rows.Select(r => $"{r.ShipmentNo}/{r.ShipmentLineNo}={Line(r.Quantity, r.Value)}").Order(StringComparer.Ordinal));
        foreach (var customer in Customers)
        {
            Assert.Equal(Balance(kernel, Sni, CustomerParty(customer)), rows.Where(r => r.CustomerId == customer).Sum(r => r.Value));
        }

        // ... and as of every posting date.
        foreach (var date in model.Dates())
        {
            Assert.True(model.NotInvoicedAsOf(date) == BalanceAsOf(kernel, Sni, date), $"SNI as of {date:yyyy-MM-dd} is {BalanceAsOf(kernel, Sni, date)}, shipments not invoiced {model.NotInvoicedAsOf(date)}.");
        }

        // COGS is exactly the takes less the give-backs (average adjustments are zero), per customer.
        Assert.Equal(model.Cogs, Balance(kernel, Cogs));
        foreach (var customer in Customers)
        {
            Assert.Equal(model.CogsByCustomer.GetValueOrDefault(customer), Balance(kernel, Cogs, CustomerParty(customer)));
        }

        // A shipment's value is the stock it took out, and a reversal brings back exactly that.
        foreach (var location in Locations)
        {
            var version = StockVersion(kernel, W, location);
            var movements = Enumerable.Range(1, (int)version).Select(v => Movement(kernel, W, location, v)!).ToArray();
            var shipped = model.Shipments.Values.SelectMany(x => x.Lines.Values).Where(l => l.Location == location && l.Item == W).ToArray();
            Assert.Equal(shipped.Sum(l => l.Value), -movements.Where(m => m.Kind == StockMovementKind.Shipment).Sum(m => m.Lines.Sum(l => l.Value)));
            Assert.Equal(shipped.Sum(l => l.Quantity), -movements.Where(m => m.Kind == StockMovementKind.Shipment).Sum(m => m.Lines.Sum(l => l.Quantity)));
            Assert.All(movements.Where(m => m.Kind == StockMovementKind.Shipment).SelectMany(m => m.Lines), l =>
            {
                Assert.Equal((StockValuation.Outbound, Sni, Cogs), (l.Valuation, l.OffsetAccount, l.AdjustmentAccount));
                Assert.NotNull(l.Party);
            });
            var reversedShipments = model.Shipments.Values.Where(x => x.ReversedOn is not null).Select(x => x.No).ToHashSet(StringComparer.Ordinal);
            var backIn = movements.Where(m => m.Kind == StockMovementKind.Reversal && reversedShipments.Contains(m.DocumentNo)).SelectMany(m => m.Lines).ToArray();
            Assert.All(backIn, l => Assert.Equal(StockValuation.Follows, l.Valuation));
            Assert.Equal(
                model.Shipments.Values.Where(x => x.ReversedOn is not null).SelectMany(x => x.Lines.Values).Where(l => l.Location == location).Sum(l => l.Value),
                backIn.Sum(l => l.Value));

            // O3: a return comes back at what it followed, with the customer as party; its reversal is fixed to it.
            var returnLines = model.Returns.Values.SelectMany(r => r.Lines).Where(l => model.Shipments[l.ShipmentNo].Lines[l.ShipmentLineNo].Location == location).ToArray();
            var returnMovements = movements.Where(m => m.Kind == StockMovementKind.SalesReturn).SelectMany(m => m.Lines).ToArray();
            Assert.Equal((returnLines.Sum(l => l.Quantity), returnLines.Sum(l => l.Value)), (returnMovements.Sum(l => l.Quantity), returnMovements.Sum(l => l.Value)));
            Assert.All(returnMovements, l =>
            {
                Assert.Equal(StockValuation.Follows, l.Valuation);
                Assert.NotNull(l.Paired);
                Assert.NotNull(l.Party);
            });
            var reversedReturns = model.Returns.Values.Where(r => r.ReversedOn is not null).Select(r => r.No).ToHashSet(StringComparer.Ordinal);
            var backOut = movements.Where(m => m.Kind == StockMovementKind.Reversal && reversedReturns.Contains(m.DocumentNo)).SelectMany(m => m.Lines).ToArray();
            Assert.All(backOut, l => Assert.Equal(StockValuation.Fixed, l.Valuation));
            Assert.Equal(
                -model.Returns.Values.Where(r => r.ReversedOn is not null).SelectMany(r => r.Lines).Where(l => model.Shipments[l.ShipmentNo].Lines[l.ShipmentLineNo].Location == location).Sum(l => l.Value),
                backOut.Sum(l => l.Value));
        }

        // Availability agrees with stock and the open orders (no purchase orders in this generator).
        var availability = Sync(Availability(kernel, Filter(("itemNo", W))));
        foreach (var location in Locations)
        {
            var onSales = model.Orders.Values.Where(o => o.Status is SalesOrderStatus.Released or SalesOrderStatus.Draft)
                .SelectMany(o => o.Lines.Values).Where(l => l.Item == W && l.Location == location).Sum(l => l.Ordered - l.Shipped);
            var onHand = Position(kernel, W, location).Quantity;
            var row = availability.SingleOrDefault(r => r.LocationCode == location);
            if (row is null)
            {
                Assert.Equal((0m, 0m), (onHand, onSales));
                continue;
            }

            Assert.Equal((onHand, onSales, 0m, onHand - onSales, onHand - onSales), (row.OnHand, row.OnSalesOrders, row.OnPurchaseOrders, row.Available, row.Projected));
        }

        // Inventory = value on hand, no negative stock, GRNI and price difference untouched by the sales side.
        OrdersPropertyTests.AllInvariants(kernel);
    }
}
