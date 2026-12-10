using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// docs/specs/planning.md "Reads O(scope)" and §5: MRP44 (what lies outside the scope is never read) and MRP45c (the
/// where-used read stops after 6 parents outside the scope).
/// </summary>
public sealed class ReadBoundTests
{
    /// <summary>
    /// MRP10's R, counted from the givens as an upper estimate: open order lines of the scope items (SO-1/1, MO-1's BLANK
    /// line and DOOR output, MO-2's BLANK output: 4), lots (D-1, D-2, BL-90, K-21, K-25: 5), reservations (MO-1's: 1),
    /// BOM versions (DOOR V1, BLANK A, B, C: 4), routings (2), work centers (2), sourcing (COIL-2000 V1: 1), vendor (1),
    /// currencies and rate rows (EUR, USD and its 3 rows: 5). That is 25.
    /// </summary>
    private const int Mrp10R = 25;

    private const int Mrp10I = 3;

    private static int Mrp10Bound => (4 * (Mrp10R + Mrp10I + 1)) + 50;

    private static async Task<(Plan Plan, int StatesRead)> CountedPlanAsync(InMemoryKernel k, string items = Door)
    {
        var store = new CountingStateStore(k);
        var plan = await PlanAsync(k, items, store: store);
        return (plan, store.StatesRead);
    }

    /// <summary>MRP44's extras: SHELF (production, BOM SCREW 4) and SCREW (purchase), n draft orders of SHELF and n released sales lines of SHELF and SCREW.</summary>
    private static void AddOutsideTheScope(InMemoryKernel k, int n)
    {
        const string shelf = "SHELF";
        foreach (var command in new Command[]
        {
            Item(shelf, "Shelf", "PCS", Products, CostingMethod.Fifo),
            Bom(shelf, V1Code, Oct(1), Line(Sw, 4m)),
            Certify(shelf, V1Code),
            Routing(shelf, V1Code, Oct(1), 1m, new RoutingOperation(10, Assy, "Assembly", RunHours: 0.1m)),
            CertifyRouting(shelf, V1Code),
            Params(shelf, PlanningReplenishment.Production),
            Params(Sw, PlanningReplenishment.Purchase),
        })
        {
            Run(k, command);
        }

        for (var i = 0; i < n; i++)
        {
            Run(k, new CreateProductionOrder(Id(), shelf, Plant, Dec(10).AddDays(i % 60), 1m));
        }

        for (var done = 0; done < n; done += 100)
        {
            var lines = Enumerable.Range(done, Math.Min(100, n - done)).Select(i => (i % 2 == 0 ? shelf : Sw, 1m));
            ReleasedSaleLines(k, Dec(14), lines);
        }
    }

    [Fact]
    public async Task MRP44_what_lies_outside_the_scope_is_never_read()
    {
        // [SCENARIO] MRP44 with 200 orders and 200 lines outside the scope (the 20,000 run is the Performance test below).
        await AssertOScope(200);
    }

    [Fact]
    [Trait("Category", "Performance")]
    public async Task MRP44_with_20000_orders_and_20000_lines_outside_the_scope()
    {
        // [SCENARIO] MRP44 at the spec's size.
        await AssertOScope(20_000);
    }

    private static async Task AssertOScope(int n)
    {
        var (bare, d) = GPlan();
        var (crowded, _) = GPlan();
        AddOutsideTheScope(crowded, n);

        var (plain, plainRead) = await CountedPlanAsync(bare);
        var (busy, busyRead) = await CountedPlanAsync(crowded);

        Assert.Equal(Mrp10Rows(d), busy.AllRows);
        Assert.Equal(Mrp10Proposals(d), busy.AllProposals);
        Assert.Equal(plain.Whole(), busy.Whole());
        Assert.Equal(plainRead, busyRead);
        Assert.True(busyRead <= Mrp10Bound, $"The plan read {busyRead} states; at most 4 × (R + I + 1) + 50 = {Mrp10Bound}.");
    }

    [Fact]
    public async Task MRP44_the_query_pages_read_O_scope_too()
    {
        // MRP44 through planning.requirements and planning.proposals: each page reads no more than the whole plan's bound.
        var (k, _) = GPlan();
        AddOutsideTheScope(k, 200);

        foreach (var query in new[] { PlanningReadNames.Requirements, PlanningReadNames.Proposals })
        {
            var store = new CountingStateStore(k);
            await PageAsync(k, query, Filters(Door, AsOf), store: store);
            Assert.True(store.StatesRead <= Mrp10Bound, $"{query} read {store.StatesRead} states; at most {Mrp10Bound}.");
        }
    }

    [Fact]
    public async Task PE18_open_sales_lines_of_a_scope_item_at_another_location_add_no_reads()
    {
        // Erratum PE18 (the review of #492): sales demand is read per item and location, so 200 released DOOR lines at
        // STORE (two orders of 100 lines, and 200 more orders of one line) are never read by a plan of PLANT.
        var (bare, d) = GPlan();
        var (crowded, _) = GPlan();
        for (var order = 0; order < 2; order++)
        {
            var so = No(Run(crowded, new CreateSalesOrder(Id(), C1, Dec(3), Store, [.. Enumerable.Repeat(new SalesOrderLineInput(Door, 1m, 100.00m), 100)], RequestedDate: Dec(14))), "SO");
            Run(crowded, new ReleaseSalesOrder(Id(), so));
        }

        for (var i = 0; i < 200; i++)
        {
            ReleasedSale(crowded, i % 2 == 0 ? Door : Blank, 1m, Dec(14), location: Store);
        }

        var (plain, plainRead) = await CountedPlanAsync(bare);
        var (busy, busyRead) = await CountedPlanAsync(crowded);

        Assert.Equal(Mrp10Rows(d), busy.AllRows);
        Assert.Equal(plain.Whole(), busy.Whole());
        Assert.Equal(plainRead, busyRead);
    }

    private static Command[] Parents(int count) =>
    [
        .. Enumerable.Range(1, count).SelectMany(i => new Command[]
        {
            Item($"PA-{i}", $"Parent {i}", "PCS", Products, CostingMethod.Fifo),
            Bom($"PA-{i}", V1Code, Oct(1), Line(Blank, 1m)),
            Certify($"PA-{i}", V1Code),
        }),
    ];

    [Fact]
    public async Task MRP45c_the_where_used_read_stops_after_six_parents_outside_the_scope()
    {
        // [SCENARIO] MRP45c (erratum PE7: DOOR, a parent in the scope, does not count among the 6).
        var (k7, d) = GPlan(more: Parents(7));
        var (k6, _) = GPlan(more: Parents(6));

        var (plan7, read7) = await CountedPlanAsync(k7);
        var (plan6, read6) = await CountedPlanAsync(k6);

        Assert.Equal([$"planning.partial-scope {{item={Blank}, more=true, usedBy=PA-1,PA-2,PA-3,PA-4,PA-5}}"], plan7.WarningsByCode());
        Assert.Equal(plan7.WarningsByCode(), plan6.WarningsByCode());
        Assert.Equal(Mrp10Rows(d), plan7.AllRows);
        Assert.Equal(read6, read7);
    }

    [Fact]
    public async Task MRP45c_edge_five_parents_outside_the_scope_have_no_more()
    {
        // MRP45c's edge: with 5 parents outside the scope there is no sixth, so the warning has no "more".
        var (k, _) = GPlan(more: Parents(5));

        var plan = await PlanAsync(k, Door);

        Assert.Equal([$"planning.partial-scope {{item={Blank}, usedBy=PA-1,PA-2,PA-3,PA-4,PA-5}}"], plan.WarningsByCode());
    }
}
