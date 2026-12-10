using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ProductionWeb.ProductionWebKit;

namespace NewDay.Modules.Manufacturing.Tests.ProductionWeb;

/// <summary>
/// docs/specs/production-web.md (#517) section 12 on the in-memory kernel: tenancy of every new list, record and lookup
/// (PW120), paging of the reservation and location-lot lists at a test size (PW121; the order, posting and WIP lists are
/// PW15, PW46 and PW57), replay = state for every new list index with identical pages and cursors (PW122, property),
/// simulate writes no index entry (PW123), and a garbage cursor (PW124). The PostgreSQL form of PW122 is
/// ProductionWebPostgresTests.
/// </summary>
public sealed class PagingTenancyReplayTests
{
    private static readonly CompanyId Teine = new(new Guid("00000000-0000-4000-8000-00000000504c"));

    private static CommandContext InTeine => TestContexts.Default with { Company = Teine };

    /// <summary>Every new list with the filters it needs, as (query, filters, bounded).</summary>
    internal static readonly (string Query, (string, string)[] Filters, bool Bounded)[] Lists =
    [
        ("production.order-list", [], true),
        ("production.order-list", [("status", "released")], true),
        ("production.order-list", [("itemNo", T)], true),
        ("production.posting-list", [], true),
        ("production.posting-list", [("kind", "consumption")], true),
        ("production.posting-list", [("orderNo", "MO-1")], true),
        ("production.posting-list", [("itemNo", Sw)], true),
        ("production.wip", [], true),
        ("production.wip", [("closed", "true")], true),
        ("production.wip-reconciliation", [], false),
        ("stock.reservations", [("orderNo", "MO-1")], true),
        ("stock.reservations", [("itemNo", Sw)], true),
        ("stock.lots", [("locationCode", Plant)], true),
        ("stock.lots", [("itemNo", R)], true),
        ("production.unit-costs", [("orderNo", "MO-1")], false),
    ];

    private static async Task<string> ListsTextAsync(InMemoryKernel kernel, DateOnly today, int limit, CompanyId? company = null)
    {
        var parts = new List<string>();
        foreach (var (query, filters, bounded) in Lists)
        {
            var (rows, cursors) = await PagesAsync(kernel, query, today, Request(Filters(filters), limit: limit), bounded, company);
            parts.Add($"{query}?{string.Join('&', filters.Select(f => $"{f.Item1}={f.Item2}"))}: {string.Join(", ", rows.Select(r => r.ToJsonString()))} | {string.Join(", ", cursors)}");
        }

        return string.Join('\n', parts);
    }

    // ==== PW120: tenancy ==================================================================================================

    /// <summary>Teine OÜ: the M1 givens in its own books, its own RESIN lot L-TEINE, a KIT order MO-1 with four consumptions (MP-1 … MP-4).</summary>
    private static void TeineHistory(ManufacturingHarness h)
    {
        h.Run(new CreateCompany(Id(), Teine.Value, "Teine OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)), InTeine);
        foreach (var command in Givens().Skip(1))
        {
            h.Run(command, InTeine);
        }

        h.Run(StockIn(Nov(1), Plant, RLine(Sw, 100m, 0.10m), RLine(R, 10m, 8.00m, lot: "L-TEINE")), InTeine);
        var order = OrderNo(h.Run(CreateOrder(K, 2m, Nov(2)), InTeine));
        h.Run(Release(order, Nov(2)), InTeine);
        h.Run(Consume(order, Nov(3), Comp(1, 1m)), InTeine);
        h.Run(Consume(order, Nov(3), Comp(1, 1m)), InTeine);
        h.Run(Consume(order, Nov(3), Comp(2, 0.5m, lot: "L-TEINE")), InTeine);
        h.Run(Consume(order, Nov(4), Comp(1, 1m)), InTeine);
    }

    /// <summary>Demo OÜ: G-MO1 (MO-1, MP-1 … MP-3) and MO-2 TABLE released (reservations).</summary>
    private static void DemoHistory(ManufacturingHarness h)
    {
        GMo1(h);
        var mo2 = OrderNo(h.Run(CreateOrder(T, 5m, Nov(6))));
        h.Run(Release(mo2, Nov(6)));
    }

    [Fact]
    public async Task PW120_every_list_record_and_lookup_of_Demo_reads_the_same_with_or_without_Teine()
    {
        // [SCENARIO] PW120: Demo OÜ and Teine OÜ (its own TABLE BOM, MO-1 and postings). Every list in Demo, unfiltered and
        // with each filter; every new lookup; /records/production-order/MO-1: never a row or option of Teine (Demo reads
        // exactly what a Demo-only kernel reads). A Teine posting number (MP-4) or lot id in Demo: "This record does not
        // exist".
        var both = NewHarness();
        TeineHistory(both);
        DemoHistory(both);
        var alone = NewHarness();
        DemoHistory(alone);
        var today = Nov(20);

        Assert.Equal(await ListsTextAsync(alone.Kernel, today, 4), await ListsTextAsync(both.Kernel, today, 4));

        foreach (var (entity, id) in new[] { ("production-order", "MO-1"), ("production-order", "MO-2"), ("production-posting", "MP-1"), ("stock-lot", $"{R}:L-R1") })
        {
            Assert.Equal((await RecordAsync(alone.Kernel, entity, id, today)).ToJsonString(), (await RecordAsync(both.Kernel, entity, id, today)).ToJsonString());
        }

        Assert.Null(await RecordOrNullAsync(both.Kernel, "production-posting", "MP-4", today));
        Assert.Null(await RecordOrNullAsync(both.Kernel, "stock-lot", $"{R}:L-TEINE", today));
        Assert.NotNull(await RecordOrNullAsync(both.Kernel, "production-posting", "MP-4", today, company: Teine));
        Assert.Equal(K, Txt(await RecordAsync(both.Kernel, "production-order", "MO-1", today, company: Teine), "itemNo"));
        Assert.Equal(T, Txt(await RecordAsync(both.Kernel, "production-order", "MO-1", today), "itemNo"));

        (string Entity, string Text, (string, string)[] Filters)[] lookups =
        [
            ("production-order", "mo", []), ("production-posting", "mp", []), ("overhead-rule", "", []),
            ("production-component-line", "", [("orderNo", "MO-1")]), ("production-operation", "", [("orderNo", "MO-1")]),
            ("production-output-line", "", [("orderNo", "MO-1")]), ("production-component-lot", "", [("orderNo", "MO-2"), ("componentLineNo", "3")]),
        ];
        foreach (var (entity, text, filters) in lookups)
        {
            var expected = await LookupAsync(alone.Kernel, entity, text, today, Filters(filters));
            Assert.Equal(expected, await LookupAsync(both.Kernel, entity, text, today, Filters(filters)));
        }

        Assert.DoesNotContain(await LookupAsync(both.Kernel, "production-component-lot", "", today, Filters(("orderNo", "MO-2"), ("componentLineNo", "3"))), o => o.Id == "L-TEINE");
        Assert.Contains(await LookupAsync(both.Kernel, "production-posting", "mp-4", today, company: Teine), o => o.Id == "MP-4");
    }

    // ==== PW121: paging at a test size ====================================================================================

    [Fact]
    public async Task PW121_reservations_and_the_lots_of_a_location_page_every_row_once_in_order_O_page()
    {
        // [SCENARIO] PW121 (test size): 60 TABLE orders released (180 reservation rows; SCREW's item partition 60) and 150 RESIN
        // lots at PLANT, paged with limit 7 and the cursor; the last page has no cursor; each page O(page).
        // The givens' 100 BOARD cover 25 orders at 4 each; 200 more cover all 60, so every order reserves its three
        // components (erratum PW-E17).
        var more = Enumerable.Range(1, 150).Select(i => (Command)StockIn(Nov(1), Plant, RLine(R, 1m, 8.00m, lot: $"LP-{i:D3}")))
            .Append(StockIn(Nov(1), Plant, RLine(B, 200m, 4.00m))).ToArray();
        var h = NewHarness(more);
        var orders = new List<string>();
        for (var i = 0; i < 60; i++)
        {
            var order = OrderNo(h.Run(CreateOrder(T, 1m, Nov(2))));
            h.Run(Release(order, Nov(2)));
            orders.Add(order);
        }

        var (screw, cursors) = await PagesAsync(h.Kernel, "stock.reservations", Nov(3), Request(Filters(("itemNo", Sw)), limit: 7));
        Assert.Equal(orders, Col(screw, "orderNo"));
        Assert.Equal(screw.Count / 7, cursors.Count);
        Assert.Equal(cursors.Count, cursors.Distinct().Count());
        var sequences = screw.Select(r => Num(r, "creationSequence")).ToList();
        Assert.Equal(sequences.Order(), sequences);

        foreach (var order in new[] { orders[0], orders[59] })
        {
            Assert.Equal([B, Sw, R], Col(await RowsAsync(h.Kernel, "stock.reservations", Nov(3), Request(Filters(("orderNo", order)), limit: 2)), "itemNo"));
        }

        var lots = await RowsAsync(h.Kernel, "stock.lots", Nov(3), Request(Filters(("locationCode", Plant)), limit: 7));
        var resin = lots.Where(r => Txt(r, "itemNo") == R).Select(r => Txt(r, "lot")).ToList();
        Assert.Equal(resin.Order(StringComparer.Ordinal), resin);
        Assert.Equal(resin.Count, resin.Distinct().Count());
        Assert.Equal(150, resin.Count(l => l.StartsWith("LP-", StringComparison.Ordinal)));
        var items = lots.Select(r => Txt(r, "itemNo")).ToList();
        Assert.Equal(items.Order(StringComparer.Ordinal), items);
    }

    // ==== PW122: replay ===================================================================================================

    private static readonly Gen<(int Kind, int Pick, int Qty)> Step = Gen.Select(Gen.Int[0, 10], Gen.Int[0, 99], Gen.Int[1, 3]);

    /// <summary>Runs one generated step; failures (a refusal for the state) are part of the history and leave nothing.</summary>
    internal static void RunStep(ManufacturingHarness h, List<string> orders, List<string> postings, (int Kind, int Pick, int Qty) step, ref DateOnly date)
    {
        var (kind, pick, qty) = step;
        date = date.AddDays(pick % 2);
        var o = orders.Count == 0 ? null : orders[pick % orders.Count];
        Command? command = kind switch
        {
            0 => CreateOrder(pick % 2 == 0 ? K : T, 4m, Nov(2)),
            1 when o is not null => Release(o, date),
            2 when o is not null => Consume(o, date, Comp(1, qty)),
            3 when o is not null => Order(h.Kernel, o)?.ItemNo == T ? Output(o, date, 1m, lot: $"RP-{pick}-{qty}") : Output(o, date, qty),
            4 when postings.Count > 0 => ReversePosting(postings[pick % postings.Count], date),
            5 when o is not null => new ReserveProductionMaterial(Id(), o, 1, qty),
            6 when o is not null => new ReleaseProductionReservation(Id(), o, 1),
            7 => StockIn(date, Plant, RLine(R, qty, 8.00m, lot: $"RL-{pick % 5}")),
            8 when o is not null => CloseOrder(o, date),
            9 when o is not null => ReopenOrder(o, date),
            10 when o is not null => new CancelProductionOrder(Id(), o),
            _ => null,
        };
        if (command is null)
        {
            return;
        }

        var result = h.Execute(command);
        if (result.Committed && result.Numbers.Any(n => n.Series == MoSeries))
        {
            orders.Add(OrderNo(result));
        }
        else if (result.Committed && command is PostProductionConsumption or PostProductionOutput)
        {
            postings.Add(PostingNo(result));
        }

        h.Quiesce();
    }

    [Fact]
    public void PW122_property_every_new_list_pages_the_same_on_the_live_kernel_and_on_its_replay()
    {
        // [SCENARIO] PW122 (property, as L26, L27): random creations, releases, postings, reversals, reservations, lot
        // receipts, closes, reopens and cancellations; every new list and index paged on the live kernel and on its replay:
        // identical pages and cursors.
        Gen.Select(Step.Array[2, 14], Gen.Int[1, 5]).Sample(
            sample =>
            {
                var (steps, limit) = sample;
                var h = NewHarness();
                var orders = new List<string>();
                var postings = new List<string>();
                var date = Nov(2);
                foreach (var step in steps)
                {
                    RunStep(h, orders, postings, step, ref date);
                }

                var live = ListsTextAsync(h.Kernel, Dec(1), limit).GetAwaiter().GetResult();
                Assert.Equal(live, ListsTextAsync(h.Kernel.Replay(), Dec(1), limit).GetAwaiter().GetResult());
            },
            iter: 20,
            threads: 1,
            print: s => $"{string.Join(" ", s.Item1)} limit {s.Item2}");
    }

    [Fact]
    public async Task PW122_a_fixed_history_with_every_kind_of_step_pages_the_same_on_its_replay()
    {
        // [SCENARIO] PW122 deterministic coverage (as R9): every step kind at least once, whatever the random seed.
        var h = NewHarness();
        var orders = new List<string>();
        var postings = new List<string>();
        var date = Nov(2);
        foreach (var step in new[] { (0, 1, 1), (0, 0, 1), (1, 0, 1), (1, 1, 1), (7, 3, 2), (2, 0, 1), (2, 1, 2), (3, 0, 1), (3, 1, 1), (5, 0, 1), (6, 1, 1), (4, 0, 1), (8, 1, 1), (9, 1, 1), (0, 0, 1), (10, 2, 1) })
        {
            RunStep(h, orders, postings, step, ref date);
        }

        Assert.True(orders.Count >= 3 && postings.Count >= 3, $"orders {orders.Count}, postings {postings.Count}");
        Assert.Equal(await ListsTextAsync(h.Kernel, Dec(1), 2), await ListsTextAsync(h.Kernel.Replay(), Dec(1), 2));
        Assert.NotEmpty(await RowsAsync(h.Kernel, "production.posting-list", Dec(1)));
        Assert.NotEmpty(await RowsAsync(h.Kernel, "stock.lots", Dec(1), Request(Filters(("locationCode", Plant)))));
    }

    // ==== PW123: simulate writes no index entry ===========================================================================

    [Fact]
    public async Task PW123_simulating_every_action_of_the_spec_leaves_every_list_and_record_as_it_was()
    {
        // [SCENARIO] PW123 (L2): simulate each action's command (create, change, change lines, cancel, release, the three
        // postings, report progress, reserve, release reservation, close, reopen, update cost, settle variances, reverse,
        // settle fixed overhead, the costing method change, a lot receipt) and every list and record reads as before.
        var h = NewHarness();
        var closed = GK(h, secondOutput: false); // G-K first: its dates come before G-MO1's (erratum PW-E1)
        var m = GMo1(h);
        h.Run(CloseOrder(closed.Order, Nov(6)));
        var mo2 = OrderNo(h.Run(CreateOrder(T, 5m, Nov(6))));
        h.Run(Release(mo2, Nov(6)));
        var draft = OrderNo(h.Run(CreateOrder(K, 1m, Nov(6))));
        var today = Dec(1);

        async Task<string> Snapshot() => string.Join(
            '\n',
            await ListsTextAsync(h.Kernel, today, 3),
            (await RecordAsync(h.Kernel, "production-order", m.Order, today)).ToJsonString(),
            (await RecordAsync(h.Kernel, "production-order", mo2, today)).ToJsonString(),
            (await RecordAsync(h.Kernel, "production-posting", m.Consumption, today)).ToJsonString(),
            (await RecordAsync(h.Kernel, "item", Sw, today)).ToJsonString());

        var before = await Snapshot();
        Command[] actions =
        [
            CreateOrder(T, 3m, Nov(7)),
            new CancelProductionOrder(Id(), draft),
            Release(draft, Nov(7)),
            Consume(mo2, Nov(7), Comp(1, 1m)),
            Time(mo2, Nov(7), Op(10, 1m)),
            Output(mo2, Nov(7), 1m, lot: "SIM-1"),
            new ReserveProductionMaterial(Id(), mo2, 1, 1m),
            new ReleaseProductionReservation(Id(), mo2, 1),
            CloseOrder(m.Order, Nov(7)),
            ReopenOrder(closed.Order, Nov(7)),
            SettleVariances(m.Order, Nov(1)),
            ReversePosting(m.Consumption, Nov(7)),
            new ChangeCostingMethod(Id(), Sw, Nov(7), CostingMethod.Fifo),
            StockIn(Nov(7), Plant, RLine(R, 1m, 8.00m, lot: "SIM-L")),
        ];
        foreach (var action in actions)
        {
            _ = h.Kernel.Simulate(TestContexts.Default, CommandPlan.Of(action));
        }

        Assert.Equal(before, await Snapshot());
    }

    // ==== PW124: a garbage cursor =========================================================================================

    [Fact]
    public async Task PW124_a_garbage_cursor_on_every_new_list_is_refused_invalid_paging()
    {
        // [SCENARIO] PW124: ?after=garbage on every new list → 400 query.invalid-paging.
        var h = NewHarness();
        GMo1(h);

        foreach (var (query, filters, _) in Lists.Append(("production.absorption", [], false)))
        {
            await AssertInvalidPagingAsync(h.Kernel, query, Request(Filters(filters)) with { After = "garbage" });
        }
    }

    // ---- the cursor is bound to its query and parameters (LV9) ----------------------------------------------------------

    [Fact]
    public async Task A_cursor_of_one_partition_is_refused_on_another()
    {
        // [SCENARIO] "A cursor is bound to its query and parameters (LV9)": the posting list's cursor for MO-1 used for MO-2.
        var h = NewHarness();
        var k = GK(h);
        var m = GMo1(h);

        var page = await PageAsync(h.Kernel, "production.posting-list", Request(Filters(("orderNo", m.Order)), limit: 1), Dec(1));
        Assert.NotNull(page.Next);
        await AssertInvalidPagingAsync(h.Kernel, "production.posting-list", Request(Filters(("orderNo", k.Order)), limit: 1) with { After = page.Next });
    }

    /// <summary>
    /// A cursor the list did not issue: the read throws <see cref="FormatException"/> (which the REST endpoint maps to 400
    /// query.invalid-paging, NewDay.Host.Tests PagedReadModelRestTests) or refuses with query.invalid-paging itself.
    /// </summary>
    private static async Task AssertInvalidPagingAsync(InMemoryKernel kernel, string query, QueryRequest request)
    {
        var error = await Record.ExceptionAsync(() => PageAsync(kernel, query, request, Dec(1)));
        Assert.True(
            error is FormatException || (error is QueryRefusedException refused && refused.Error.Code == "query.invalid-paging"),
            $"{query}: a foreign cursor must be refused, got {error?.GetType().Name ?? "a page"}.");
    }

    internal static string RowsText(IEnumerable<JsonObject> rows) => string.Join(", ", rows.Select(r => r.ToJsonString()));
}
