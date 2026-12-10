using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 5: <c>production.wip</c> lists open orders unless <c>closed=true</c>
/// (decision 5; the index entry is written from the cost stream and the order's status, M7), with description and status
/// (PW50, PW50a, PW52, PW57), the element view and the WIP identity on the record (PW51), the invariant Σ WIP = the WIP
/// accounts' production-referenced balance (PW53, property), and the reconciliation as a paged list with its ledger side
/// read once per request and bounded by the injectable <c>MaxLedgerPages</c> (PW54–PW57). G-K, G-MO1 and G-V together
/// are posted in date order (erratum PW-E1); order numbers come from the results.
/// </summary>
public sealed class WipTests
{
    private const string WipList = "production.wip";
    private const string Reconciliation = "production.wip-reconciliation";

    private sealed record Pw50Docs(ManufacturingHarness H, string Kit, string Table, string Machine);

    /// <summary>PW50's given: MO-2 (G-K, 4 output) closed and caught up (MF103); G-MO1 before November's settlement; G-V steps 1–5.</summary>
    private static Pw50Docs Pw50()
    {
        var h = NewHarness(MTolerances());
        var k = GK(h, secondOutput: false);
        h.Run(CloseOrder(k.Order, Nov(6)));
        var m = GMo1(h);
        var v = GV(h, throughStep: 5);
        return new Pw50Docs(h, k.Order, m.Order, v.Order);
    }

    [Fact]
    public async Task PW50_the_WIP_list_shows_open_orders_by_default_and_closed_ones_with_closed_true()
    {
        // [SCENARIO] PW50: MO-10 Machine Released 1,800.01 / 520.00 / 1,280.01, cost pending No; MO-1 Table 761.33 / 674.70 /
        // 86.63; MO-2 not listed; with closed=true MO-2 Closed WIP 0.00; a row opens production-order.
        var d = Pw50();

        var open = await RowsAsync(d.H.Kernel, WipList, Dec(1));
        Assert.Equal(
            [
                (d.Machine, M, "Machine", "released", 1800.01m, 520.00m, 1280.01m, false),
                (d.Table, T, "Table", "released", 761.33m, 674.70m, 86.63m, false),
            ],
            open.Select(r => (Txt(r, "orderNo"), Txt(r, "itemNo"), Txt(r, "description"), Txt(r, "status"), Num(r, "charged"), Num(r, "attributed"), Num(r, "wip"), Bool(r, "costPending"))));

        var closed = await RowsAsync(d.H.Kernel, WipList, Dec(1), Request(Filters(("closed", "true"))));
        Assert.Equal([(d.Kit, "closed", 0.00m)], closed.Select(r => (Txt(r, "orderNo"), Txt(r, "status"), Num(r, "wip"))));
        Assert.Equal("production-order", QueryOf(d.H.Kernel.Catalog, WipList).Entity);
        Assert.Equal(open.Select(r => Txt(r, "orderNo")), (await RowsAsync(d.H.Kernel, WipList, Dec(1), Request(Filters(("closed", "false"))))).Select(r => Txt(r, "orderNo")));
    }

    [Fact]
    public async Task PW50a_a_cancelled_order_with_a_cost_stream_moves_to_the_closed_partition()
    {
        // [SCENARIO] PW50a: MO-7 TABLE created, released, the production costing worker run (cost stream exists), cancelled
        // ("duplicate", the default context's reason) before any posting: not in the default list; closed=true lists it
        // Cancelled with WIP 0.00. The index entry follows the order's status, not only the cost stream (M7).
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        Assert.NotNull(CostOf(h.Kernel, order));
        Assert.Equal([order], Col(await RowsAsync(h.Kernel, WipList, Nov(20)), "orderNo"));

        h.Run(new CancelProductionOrder(Id(), order));

        Assert.Empty(await RowsAsync(h.Kernel, WipList, Nov(20)));
        var closed = Assert.Single(await RowsAsync(h.Kernel, WipList, Nov(20), Request(Filters(("closed", "true")))));
        Assert.Equal((order, "cancelled", 0.00m), (Txt(closed, "orderNo"), Txt(closed, "status"), Num(closed, "wip")));
    }

    [Fact]
    public async Task PW50a_close_and_reopen_move_the_entry_between_the_partitions()
    {
        // [SCENARIO] "WIP index tests: the index entry is now also written on the order's status change (cancel, close, reopen)".
        var h = NewHarness();
        var k = GK(h, secondOutput: false);

        h.Run(CloseOrder(k.Order, Nov(6)));
        Assert.Empty(await RowsAsync(h.Kernel, WipList, Nov(20)));
        Assert.Equal([k.Order], Col(await RowsAsync(h.Kernel, WipList, Nov(20), Request(Filters(("closed", "true")))), "orderNo"));

        h.Run(ReopenOrder(k.Order, Nov(7)));
        Assert.Equal([(k.Order, "released", 30.00m)], (await RowsAsync(h.Kernel, WipList, Nov(20))).Select(r => (Txt(r, "orderNo"), Txt(r, "status"), Num(r, "wip"))));
        Assert.Empty(await RowsAsync(h.Kernel, WipList, Nov(20), Request(Filters(("closed", "true")))));
    }

    [Fact]
    public async Task PW51_MO_10_cost_by_element_and_the_WIP_identity_for_an_actual_cost_order()
    {
        // [SCENARIO] PW51: material 1,200.01 / 400.00 / 800.01; labour 600.00 / 120.00 / 480.00; the rest 0.00; WIP 1,280.01
        // = 800.01 + 480.00 − 0.00 + 0 (no unsettled variance on an actual-cost order).
        var h = NewHarness(MTolerances());
        var v = GV(h, throughStep: 5);

        var r = await RecordAsync(h.Kernel, "production-order", v.Order, Dec(1));

        Assert.Equal(
            [
                ("material", 1200.01m, 400.00m, 800.01m), ("material-overhead", 0m, 0m, 0m), ("labour", 600.00m, 120.00m, 480.00m),
                ("machine", 0m, 0m, 0m), ("manufacturing-overhead", 0m, 0m, 0m), ("subcontracting", 0m, 0m, 0m),
            ],
            Arr(r, "costByElement").Select(e => (Txt(e, "element"), Num(e, "charged"), Num(e, "attributed"), Num(e, "remaining"))));
        Assert.Equal((1280.01m, (decimal?)null, (string?)null, (decimal?)null, (string?)null), (Num(r, "wip"), NumOpt(r, "unsettledVariance"), Opt(r, "costVersion"), NumOpt(r, "standardCost"), Opt(r, "variancesUnsettledFrom")));
        Assert.Empty(Arr(r, "variances"));
        OrderRecordTests.AssertWipIdentity(r);
    }

    [Fact]
    public async Task PW52_an_output_posted_with_the_worker_stopped_shows_cost_pending_in_the_list_and_on_the_record()
    {
        // [SCENARIO] PW52: MP-1 and MP-2 costed (the cost stream exists), MP-3 with the production costing worker stopped.
        var h = NewHarness();
        var m = GMo1(h, output: false);
        h.StopProduction();
        h.Run(Output(m.Order, Nov(5), 10m, lot: "T-1"));

        var row = Assert.Single(await RowsAsync(h.Kernel, WipList, Nov(6)));
        Assert.True(Bool(row, "costPending"));
        var record = await RecordAsync(h.Kernel, "production-order", m.Order, Nov(6));
        Assert.True(Bool(record, "costPending"));
        Assert.Contains("Update cost", OfferedLabels(h.Kernel, "production-order", record));
    }

    [Fact]
    public async Task PW52_a_released_order_without_a_cost_stream_is_listed_with_cost_pending_and_its_record_says_so()
    {
        // [SCENARIO] Amended by #596 (manufacturing.md A2, MF289): an order is listed from its release on, before the
        // worker has created its cost stream, with charged, attributed and WIP 0.00 and costPending true; its record shows
        // Cost pending Yes ("true also while the cost stream does not exist and a movement row does"). This test once
        // asserted that such an order is not listed (production-web.md before #596).
        var h = NewHarness();
        h.StopProduction();
        var order = OrderNo(h.Run(CreateOrder(T, 10m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        Assert.Null(CostOf(h.Kernel, order));

        Assert.Equal(
            [(order, "released", 0.00m, 0.00m, 0.00m, true)],
            (await RowsAsync(h.Kernel, WipList, Nov(3))).Select(r => (Txt(r, "orderNo"), Txt(r, "status"), Num(r, "charged"), Num(r, "attributed"), Num(r, "wip"), Bool(r, "costPending"))));
        Assert.Empty(await RowsAsync(h.Kernel, WipList, Nov(3), Request(Filters(("closed", "true")))));
        Assert.True(Bool(await RecordAsync(h.Kernel, "production-order", order, Nov(3)), "costPending"));
    }

    // ---- PW53: the invariant ------------------------------------------------------------------------------------------------

    private static readonly Gen<(int Kind, int Pick, int Qty)> Step = Gen.Select(Gen.Int[0, 8], Gen.Int[0, 99], Gen.Int[1, 4]);

    /// <summary>Σ wip over the open and the closed rows = the WIP account's production-referenced balance, per order and overall.</summary>
    private static async Task AssertWipMatchesLedger(ManufacturingHarness h, DateOnly today)
    {
        var open = await RowsAsync(h.Kernel, WipList, today, Request(limit: 3));
        var closed = await RowsAsync(h.Kernel, WipList, today, Request(Filters(("closed", "true")), limit: 3));
        var rows = open.Concat(closed).ToList();
        Assert.Equal(rows.Count, rows.Select(r => Txt(r, "orderNo")).Distinct().Count());

        var orders = h.Kernel.Streams().Where(s => s.Key.Category == ProductionStreams.CostCategory).Select(s => ((ProductionCostState)s.Value.State!).OrderNo).ToHashSet(StringComparer.Ordinal);
        Assert.Equal(orders.Order(StringComparer.Ordinal), rows.Select(r => Txt(r, "orderNo")).Order(StringComparer.Ordinal));
        foreach (var row in rows)
        {
            Assert.Equal(WipOf(h.Kernel, Txt(row, "orderNo")), Num(row, "wip"));
        }

        var referenced = PrimaryLines(h.Kernel).Where(l => l.Account == Wip && l.CostObject?.Kind == CostObjectKinds.ProductionOrder).Sum(l => l.Amount.Amount);
        Assert.Equal(referenced, rows.Sum(r => Num(r, "wip")));
        Assert.All(closed, r => Assert.Contains(Txt(r, "status"), new[] { "closed", "cancelled" }));
        Assert.All(open, r => Assert.Equal("released", Txt(r, "status")));

        // Nothing here posts WIP outside the cost streams, so the reconciliation shows no difference on any order (PW54).
        var reconciliation = await RowsAsync(h.Kernel, Reconciliation, today, Request(limit: 3));
        Assert.All(reconciliation, r => Assert.True(Num(r, "difference") == 0m, $"{Txt(r, "orderNo")}: difference {Num(r, "difference")}"));
    }

    /// <summary>
    /// MF105 / PW82 as a step: a TABLE (standard) order created, released, consumed and timed, then closed without output;
    /// the close settles every variance, so its WIP is 0 in the closed partition and in the reconciliation.
    /// </summary>
    private static void CloseStandardWithoutOutput(ManufacturingHarness h, List<string> orders, ref DateOnly date, int qty)
    {
        var order = OrderNo(h.Run(CreateOrder(T, 10m, date)));
        orders.Add(order);
        h.Run(Release(order, date));
        h.Execute(Consume(order, date, Comp(2, qty)));
        h.Execute(Time(order, date, Op(10, qty / 2m)));
        date = date.AddDays(1);
        h.Run(CloseOrder(order, date));
    }

    [Fact]
    public void PW53_property_the_WIP_rows_open_and_closed_sum_to_the_production_referenced_WIP_balance()
    {
        // [SCENARIO] PW53 (property, MF176): random releases, consumptions, outputs, reversals, closes, reopens and
        // cancellations on KIT and TABLE orders, and standard orders closed without output (MF105, PW82; review M1), the
        // workers caught up after each step.
        Step.Array[3, 14].Sample(
            steps =>
            {
                var h = NewHarness();
                var orders = new List<string>();
                var postings = new List<string>();
                var date = Nov(2);
                foreach (var (kind, pick, qty) in steps)
                {
                    date = date.AddDays(1);
                    if (kind == 8)
                    {
                        CloseStandardWithoutOutput(h, orders, ref date, qty);
                        continue;
                    }

                    string? o = orders.Count == 0 ? null : orders[pick % orders.Count];
                    Command? command = kind switch
                    {
                        0 => CreateOrder(pick % 2 == 0 ? K : T, 10m, Nov(2)),
                        1 when o is not null => Release(o, date),
                        2 when o is not null => Consume(o, date, Comp(1, qty)),
                        3 when o is not null => Order(h.Kernel, o)?.ItemNo == T ? Output(o, date, 1m, lot: $"W-{pick}-{qty}") : Output(o, date, qty),
                        4 when postings.Count > 0 => ReversePosting(postings[pick % postings.Count], date),
                        5 when o is not null => CloseOrder(o, date),
                        6 when o is not null => ReopenOrder(o, date),
                        7 when o is not null => new CancelProductionOrder(Id(), o),
                        _ => null,
                    };
                    if (command is null)
                    {
                        continue;
                    }

                    var result = h.Execute(command);
                    if (result.Committed && result.Numbers.Any(n => n.Series == MoSeries))
                    {
                        orders.Add(OrderNo(result));
                    }

                    if (result.Committed && result.Numbers.Any(n => n.Series == MpSeries))
                    {
                        postings.Add(PostingNo(result));
                    }
                }

                AssertWipMatchesLedger(h, date).GetAwaiter().GetResult();
            },
            iter: 30,
            threads: 1,
            print: steps => string.Join(" ", steps.Select(s => s.ToString())));
    }

    [Fact]
    public async Task PW53_on_PW50s_given_the_open_and_closed_rows_sum_to_the_ledger()
    {
        // [SCENARIO] PW53 on a fixed history (G-K closed, G-MO1, G-V): deterministic coverage of closed, standard and actual.
        var d = Pw50();
        await AssertWipMatchesLedger(d.H, Dec(1));
    }

    [Fact]
    public async Task PW53_a_standard_order_closed_without_output_has_WIP_0_in_the_list_and_the_reconciliation()
    {
        // [SCENARIO] PW53 deterministic coverage of review M1: MF105's order closed without output (PW82) beside G-MO1.
        var h = NewHarness();
        GMo1(h);
        var orders = new List<string>();
        var date = Nov(6);
        CloseStandardWithoutOutput(h, orders, ref date, 2);
        await AssertWipMatchesLedger(h, Nov(20));
        var row = Assert.Single(await RowsAsync(h.Kernel, WipList, Nov(20), Request(Filters(("closed", "true")))), r => Txt(r, "orderNo") == orders[0]);
        Assert.Equal(0.00m, Num(row, "wip"));
    }

    // ---- PW54–PW57: the reconciliation ---------------------------------------------------------------------------------------

    [Fact]
    public async Task PW54_the_reconciliation_lists_every_order_once_by_number_descending_with_difference_0()
    {
        // [SCENARIO] PW54 (MF110): ledger WIP = charged − attributed, difference 0.00; differenceOnly=true lists nothing.
        var d = Pw50();

        var rows = await RowsAsync(d.H.Kernel, Reconciliation, Dec(1), Request(limit: 2));

        Assert.Equal([d.Machine, d.Table, d.Kit], Col(rows, "orderNo"));
        Assert.All(rows, r =>
        {
            Assert.Equal(Num(r, "charged") - Num(r, "attributed"), Num(r, "ledgerWip"));
            Assert.Equal(0.00m, Num(r, "difference"));
        });
        Assert.Empty(await RowsAsync(d.H.Kernel, Reconciliation, Dec(1), Request(Filters(("differenceOnly", "true"))), bounded: false));
        Assert.Equal("production-order", QueryOf(d.H.Kernel.Catalog, Reconciliation).Entity);
    }

    [Fact]
    public async Task PW55_a_WIP_line_the_cost_stream_does_not_know_shows_as_a_difference_on_its_order()
    {
        // [SCENARIO] PW55 (fault injection): a test host posts a 1520 line with MO-1's production reference that the
        // production cost stream does not carry, as a worker that mislabelled a CA line would. differenceOnly lists MO-1
        // only, with the difference; the row opens production-order (MO-1).
        var h = new ManufacturingHarness(ClockedKernel(Givens(), [.. TestModules(), new WipFaultModule()]), Company);
        foreach (var command in GStockM2())
        {
            h.Run(command);
        }

        _ = GK(h, secondOutput: false); // G-K first: its dates come before G-MO1's (erratum PW-E1)
        var m = GMo1(h);
        h.Run(new PostWipFault(Id(), Nov(10), "FAULT-1", 12.34m, m.Order));

        var rows = await RowsAsync(h.Kernel, Reconciliation, Dec(1), Request(Filters(("differenceOnly", "true"))), bounded: false);

        var row = Assert.Single(rows);
        Assert.Equal((m.Order, 12.34m), (Txt(row, "orderNo"), Num(row, "difference")));
        Assert.Equal(Num(row, "charged") - Num(row, "attributed") + 12.34m, Num(row, "ledgerWip"));
    }

    private static IModule[] ModulesWith(ProductionReadOptions? options) =>
        [.. TestModules().Select(m => m is ManufacturingModule && options is not null ? ProductionWebPending.ManufacturingWith(options) : m), new WipFaultModule()];

    [Fact]
    public async Task PW56_an_order_whose_referenced_WIP_entries_pass_MaxLedgerPages_is_refused_too_large_naming_it()
    {
        // [SCENARIO] PW56 as amended by PW-E30 / E90 (#515): the reconciliation reads each order's WIP by its production
        // reference, and MaxLedgerPages caps that per-order read. G-K's order with 2 × 1,000 + 1 WIP entries carrying its
        // reference, MaxLedgerPages 2: 400 production.wip-reconciliation-too-large naming the order (args `order`, `account`
        // 1520), with a next step. With the default (1000) the same history reads: the order's difference is exactly the
        // 2,001.00 posted.
        IReadOnlyList<Command> Faults(string order) =>
            [.. Enumerable.Range(1, (2 * ExplainRequest.MaxEntriesLimit) + 1).Select(i => (Command)new PostWipFault(Id(), Nov(10), $"F-{i}", 1.00m, order))];

        (InMemoryKernel Kernel, string Order) Build(ProductionReadOptions options)
        {
            var h = new ManufacturingHarness(ClockedKernel(Givens(), ModulesWith(options)), Company);
            foreach (var command in GStockM2())
            {
                h.Run(command);
            }

            var order = GK(h).Order;
            foreach (var fault in Faults(order))
            {
                Run(h.Kernel, fault);
            }

            return (h.Kernel, order);
        }

        var (small, order) = Build(new ProductionReadOptions { MaxLedgerPages = 2 });
        var error = await RefusedAsync(small, Reconciliation, Request(), Dec(1));
        Assert.Equal("production.wip-reconciliation-too-large", error.Code);
        Assert.Equal((order, Wip), (error.Args?.GetValueOrDefault("order"), error.Args?.GetValueOrDefault("account")));

        var field = typeof(ProductionErrors).GetField(nameof(ProductionErrors.WipReconciliationTooLarge))!;
        var texts = field.GetCustomAttributes(typeof(TextAttribute), false).Cast<TextAttribute>().ToArray();
        Assert.All(texts, t => Assert.Contains("{order}", t.Text, StringComparison.Ordinal));
        Assert.Equal(["en", "et"], texts.Select(t => t.Language).Order(StringComparer.Ordinal));
        var steps = field.GetCustomAttributes(typeof(NextStepAttribute), false).Cast<NextStepAttribute>().ToArray();
        Assert.Equal(["en", "et"], steps.Select(t => t.Language).Order(StringComparer.Ordinal));

        var (standard, same) = Build(new ProductionReadOptions());
        var row = Assert.Single(await RowsAsync(standard, Reconciliation, Dec(1), Request(), bounded: false), r => Txt(r, "orderNo") == same);
        Assert.Equal(2001.00m, Num(row, "difference"));
        Assert.Equal(1000, new ProductionReadOptions().MaxLedgerPages);
    }

    [Fact]
    public async Task PW56_unreferenced_WIP_lines_past_the_old_cap_are_not_refused_and_read_by_the_page()
    {
        // [SCENARIO] PW-E30 / E90 guard: no production orders, MaxLedgerPages 2 and 3 × 1,000 + 1 WIP entries without a
        // production reference (once refused too large because the whole account was read). Not refused; no rows, none
        // with differenceOnly (unreferenced WIP has no row or total here; showing it is a follow-up); a page of 50 reads
        // at most PagedReadProbe.Bound(50) journal entries (E89).
        Command[] history = [.. Enumerable.Range(1, (3 * ExplainRequest.MaxEntriesLimit) + 1).Select(i => (Command)new PostWipFault(Id(), Nov(10), $"F-{i}", 1.00m, null))];
        var kernel = ClockedKernel([.. Givens(), .. GStockM2(), .. history], ModulesWith(new ProductionReadOptions { MaxLedgerPages = 2 }));

        var counting = new CountingKernelHistory(kernel);
        var scope = ScopeOf(kernel, Dec(1)) with { Explain = new ExplainService(kernel.Catalog, counting) };
        var page = await QueryOf(kernel.Catalog, Reconciliation).Read(scope, Request(), Ct);

        Assert.Empty(page.Rows);
        Assert.Null(page.Next);
        Assert.True(counting.EntriesRead.Count <= PagedReadProbe.Bound(50), $"The page read {counting.EntriesRead.Count} journal entries; at most {PagedReadProbe.Bound(50)}.");
        Assert.Empty(await RowsAsync(kernel, Reconciliation, Dec(1), Request(Filters(("differenceOnly", "true"))), bounded: false));
    }

    [Fact]
    public async Task PW57_WIP_and_closed_pages_and_the_reconciliations_cost_streams_read_O_page()
    {
        // [SCENARIO] PW57 at a test size: 300 orders, 290 closed (the spec's 10,000 / 9,990 scale down); pages of 25.
        var h = NewHarness();
        var orders = new List<string>();
        for (var i = 0; i < 300; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(K, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            if (i >= 10)
            {
                h.Run(CloseOrder(order, Nov(3)));
            }

            orders.Add(order);
        }

        var open = await RowsAsync(h.Kernel, WipList, Nov(20), Request(limit: 25));
        Assert.Equal(orders.Take(10).Reverse(), Col(open, "orderNo"));
        var closed = await RowsAsync(h.Kernel, WipList, Nov(20), Request(Filters(("closed", "true")), limit: 25));
        Assert.Equal(290, closed.Count);
        Assert.Equal(orders.Skip(10).Reverse(), Col(closed, "orderNo"));
        Assert.Equal(300, (await RowsAsync(h.Kernel, Reconciliation, Nov(20), Request(limit: 25))).Count);
    }

    [Fact]
    public async Task PW57_standard_orders_with_output_page_the_WIP_and_the_reconciliation_in_O_page()
    {
        // [SCENARIO] PW57 with standard orders (review): 60 TABLE orders, each with consumption, time and output (variances
        // posted, a settled total to show), 50 closed; pages of 25 within the same bound 4 × (n + 1) + 20 states per page
        // (RowsAsync checks it on every page).
        var more = new Command[] { StockIn(Nov(1), Plant, RLine(B, 300m, 4.00m), RLine(Sw, 1000m, 0.10m)) };
        var h = NewHarness(more);
        var orders = new List<string>();
        for (var i = 0; i < 60; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            h.Run(Consume(order, Nov(3), Comp(1, 5m), Comp(2, 16m)));
            h.Run(Time(order, Nov(3), Op(10, 0.5m)));
            h.Run(Output(order, Nov(3), 1m, lot: $"S-{i}"));
            if (i >= 10)
            {
                h.Run(CloseOrder(order, Nov(4)));
            }

            orders.Add(order);
        }

        var open = await RowsAsync(h.Kernel, WipList, Nov(20), Request(limit: 25));
        Assert.Equal(orders.Take(10).Reverse(), Col(open, "orderNo"));
        var closed = await RowsAsync(h.Kernel, WipList, Nov(20), Request(Filters(("closed", "true")), limit: 25));
        Assert.Equal(orders.Skip(10).Reverse(), Col(closed, "orderNo"));
        Assert.All(closed, r => Assert.Equal(0.00m, Num(r, "wip")));
        var reconciliation = await RowsAsync(h.Kernel, Reconciliation, Nov(20), Request(limit: 25));
        Assert.Equal(60, reconciliation.Count);
        Assert.All(reconciliation, r => Assert.Equal(0.00m, Num(r, "difference")));
    }
}
