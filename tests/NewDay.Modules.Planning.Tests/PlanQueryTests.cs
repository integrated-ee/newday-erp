using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.Expected;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// Erratum PE13 (the coordinator's ruling on #492 question 1): the third query <c>planning.plan</c> returns one row, the
/// plan's header (scope, <c>asOf</c>, horizon, basis, status, warnings), under the same arguments, refusals and read
/// bounds as <c>planning.requirements</c>, and equals <see cref="PlanningReads.PlanAsync"/>'s header. Over REST and MCP:
/// <c>NewDay.Host.Tests/PlanningPlanHostTests</c>; in the contracts: <c>PlanningP1ContractTests</c>.
/// </summary>
public sealed class PlanQueryTests
{
    private static readonly string[] Worst = ["covered", "proposed", "late", "uncovered"];

    /// <summary>The worst status of the rows (PE3 order), "covered" for none.</summary>
    private static string WorstStatus(IEnumerable<JsonObject> rows) =>
        Worst[rows.Select(r => Array.IndexOf(Worst, Txt(r, "status"))).DefaultIfEmpty(0).Max()];

    private static async Task<JsonObject> PlanRowAsync(InMemoryKernel k, string items, int limit = 100, IStateStore? store = null, DateOnly? asOf = null)
    {
        var page = await PageAsync(k, PlanningReadNames.Plan, Filters(items, asOf ?? AsOf), limit: limit, store: store);
        var row = WireJson(Assert.Single(page.Rows));
        Assert.Null(page.Next);
        return row;
    }

    /// <summary>The row's header members as one text, in the form <see cref="Plan"/> shows the header.</summary>
    private static string HeaderText(JsonObject header) =>
        string.Join(
            " | ",
            Txt(header, "asOf"),
            Txt(header, "horizonEnd"),
            Txt(header, "locationCode"),
            string.Join(", ", Arr(header, "scope").Select(s => $"{Txt(s, "itemNo")} {Num(s, "level")}")),
            string.Join(", ", Arr(header, "warnings").Select(WarningText).Order(StringComparer.Ordinal)),
            Txt(header, "basis"));

    [Fact]
    public async Task PE13_MRP10_planning_plan_is_one_row_with_the_header_and_the_status()
    {
        // MRP10's plan through planning.plan: one row and no cursor, even with limit 1.
        var (k, _) = GPlan();
        var plan = await PlanAsync(k, Door);

        var row = await PlanRowAsync(k, Door, limit: 1);

        Assert.Equal(Door, Txt(row, "itemNo"));
        Assert.Equal(Plant, Txt(row, "locationCode"));
        Assert.Equal("2026-12-07", Txt(row, "asOf"));
        Assert.Equal(90m, Num(row, "horizonDays"));
        Assert.Equal("2027-03-07", Txt(row, "horizonEnd"));
        Assert.Equal(Mrp10Scope, Arr(row, "scope").Select(s => $"{Txt(s, "itemNo")} {Num(s, "level")}"));
        Assert.Empty(Arr(row, "warnings"));
        Assert.Equal("proposed", Txt(row, "status"));
        Assert.Matches("^[0-9a-f]{64}$", Txt(row, "basis"));
        Assert.Equal(plan.Basis, Txt(row, "basis"));
        Assert.Equal(HeaderText(plan.Header), HeaderText(row));
    }

    [Fact]
    public async Task PE13_the_basis_is_the_basis_of_every_requirement_and_proposal_row_of_the_same_read()
    {
        var (k, _) = GPlan();

        var row = await PlanRowAsync(k, Door);
        var (requirements, _) = await QueryAllAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf));
        var (proposals, _) = await QueryAllAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf));

        Assert.NotEmpty(requirements);
        Assert.NotEmpty(proposals);
        Assert.All(requirements.Concat(proposals), r => Assert.Equal(Txt(row, "basis"), Txt(r, "basis")));
    }

    /// <summary>The cases of the status: each builds its kernel and names the items read and the status expected.</summary>
    public static TheoryData<string> Cases() => ["mrp10", "late", "uncovered", "partial-scope", "no-demand", "two-items"];

    private static (InMemoryKernel Kernel, string Items, string Status, string[] Warnings) Case(string name)
    {
        switch (name)
        {
            case "mrp10":
                return (GPlan().Kernel, Door, "proposed", []);
            case "late":
            {
                // MRP22: PO-2 covers SO-3 late; no proposal. COIL-1000 alone warns partial-scope: BLANK's alternative B
                // uses it (erratum PE9).
                var (k, _) = GPlan();
                ReleasedSale(k, Coil1000, 50m, Dec(12));
                return (k, Coil1000, "late", [$"planning.partial-scope {{item={Coil1000}, usedBy={Blank}}}"]);
            }

            case "uncovered":
            {
                // MRP28's second step: COIL-2000 replenishment none with K-21 and K-25 issued: P-2/1 is uncovered 9.
                var (k, _) = GPlan(more: GPlanParameter(Coil2000, p => p with { Replenishment = PlanningReplenishment.None }));
                Run(k, StockOut(Dec(4), Plant, ILine(Coil2000, 33m, "K-21")));
                Run(k, StockOut(Dec(4), Plant, ILine(Coil2000, 12m, "K-25")));
                return (k, Door, "uncovered", [$"planning.replenishment-none {{item={Coil2000}}}"]);
            }

            case "partial-scope":
            {
                // MRP17: SHELF uses COIL-2000 outside the scope.
                const string shelf = "SHELF";
                var (k, _) = GPlan(more:
                [
                    Item(shelf, "Shelf", "PCS", Products, CostingMethod.Fifo),
                    Bom(shelf, V1Code, Oct(1), Line(Coil2000, 1m)),
                    Certify(shelf, V1Code),
                ]);
                return (k, Door, "proposed", [$"planning.partial-scope {{item={Coil2000}, usedBy={shelf}}}"]);
            }

            case "no-demand":
            {
                // A purchased item no order names: no requirement row, so the plan is covered.
                var (k, _) = GPlan(more: Item("PLN-NUT", "Nut", "PCS", Goods, CostingMethod.Fifo));
                return (k, "PLN-NUT", "covered", []);
            }

            case "two-items":
            {
                // DOOR and COIL-1000 with MRP22's late SO-3: the worst over both items is late.
                var (k, _) = GPlan();
                ReleasedSale(k, Coil1000, 50m, Dec(12));
                return (k, $"{Door},{Coil1000}", "late", []);
            }

            default:
                throw new ArgumentOutOfRangeException(nameof(name), name, null);
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task PE13_the_row_equals_PlanAsyncs_header_and_its_status_is_the_worst_row_status(string name)
    {
        var (k, items, status, warnings) = Case(name);
        var plan = await PlanAsync(k, items);

        var row = await PlanRowAsync(k, items);

        Assert.Equal(HeaderText(plan.Header), HeaderText(row));
        Assert.Equal(status, Txt(row, "status"));
        Assert.Equal(WorstStatus(plan.Rows), Txt(row, "status"));
        Assert.Equal(warnings, Arr(row, "warnings").Select(CodeArgs).Order(StringComparer.Ordinal));
        if (name == "no-demand")
        {
            Assert.Empty(plan.Rows);
            Assert.Equal(["PLN-NUT 0"], Arr(row, "scope").Select(s => $"{Txt(s, "itemNo")} {Num(s, "level")}"));
        }
    }

    [Fact]
    public async Task PE13_without_asOf_the_row_is_for_ReadScope_Today_like_the_rows_queries()
    {
        var (k, _) = GPlan();

        var page = await PageAsync(k, PlanningReadNames.Plan, Filters(Door), today: Dec(9));
        var row = WireJson(Assert.Single(page.Rows));

        Assert.Equal("2026-12-09", Txt(row, "asOf"));
        Assert.Equal("2027-03-09", Txt(row, "horizonEnd"));
        Assert.Equal((await PlanAsync(k, Door, today: Dec(9), useToday: true)).Basis, Txt(row, "basis"));
    }

    [Fact]
    public async Task PE13_a_changed_state_changes_the_rows_basis_and_status()
    {
        // MRP28 step by step: issuing K-25 too turns the plan from proposed to uncovered and changes the basis.
        var (k, _) = GPlan(more: GPlanParameter(Coil2000, p => p with { Replenishment = PlanningReplenishment.None }));
        Run(k, StockOut(Dec(4), Plant, ILine(Coil2000, 33m, "K-21")));
        var before = await PlanRowAsync(k, Door);

        Run(k, StockOut(Dec(4), Plant, ILine(Coil2000, 12m, "K-25")));
        var after = await PlanRowAsync(k, Door);

        Assert.Equal("proposed", Txt(before, "status"));
        Assert.Equal("uncovered", Txt(after, "status"));
        Assert.NotEqual(Txt(before, "basis"), Txt(after, "basis"));
    }

    /// <summary>The arguments the rows queries refuse (MRP45, MRP45b): planning.plan refuses each the same way.</summary>
    public static TheoryData<string> Refusals() => ["no-item", "no-location", "21-items", "horizon-0", "horizon-367", "unknown-item", "unknown-location"];

    private static Dictionary<string, string> RefusedFilters(string name) => name switch
    {
        "no-item" => new(StringComparer.Ordinal) { ["locationCode"] = Plant },
        "no-location" => new(StringComparer.Ordinal) { ["itemNo"] = Door },
        "21-items" => Filters(string.Join(',', Enumerable.Range(1, 21).Select(i => $"PLN-{i:00}")), AsOf),
        "horizon-0" => Filters(Door, AsOf, horizonDays: 0),
        "horizon-367" => Filters(Door, AsOf, horizonDays: 367),
        "unknown-item" => Filters("NOPE", AsOf),
        "unknown-location" => Filters(Door, AsOf, location: "NOWHERE"),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public async Task PE13_planning_plan_takes_the_same_arguments_and_refuses_them_as_the_requirements_do(string name)
    {
        var (k, _) = GPlan(more: [.. Enumerable.Range(1, 21).Select(i => (Command)Item($"PLN-{i:00}", $"PLN-{i:00}", "PCS", Goods, CostingMethod.Fifo))]);

        var requirements = await QueryRefusedAsync(k, PlanningReadNames.Requirements, RefusedFilters(name));
        var plan = await QueryRefusedAsync(k, PlanningReadNames.Plan, RefusedFilters(name));

        Assert.Equal(ErrorText(requirements), ErrorText(plan));
        Assert.Equal(requirements.Suggestion?.Command, plan.Suggestion?.Command);
        var expected = name switch
        {
            "no-item" => "query.parameter-required itemNo",
            "no-location" => "query.parameter-required locationCode",
            "21-items" => "query.parameter-invalid itemNo {max=20}",
            "horizon-0" or "horizon-367" => "query.parameter-invalid horizonDays {max=366, min=1}",
            "unknown-item" => "item.not-found itemNo {item=NOPE}",
            "unknown-location" => "location.not-found locationCode",
            _ => throw new ArgumentOutOfRangeException(nameof(name), name, null),
        };
        Assert.StartsWith(expected, ErrorText(plan), StringComparison.Ordinal);
    }

    [Fact]
    public async Task PE13_a_cycle_in_the_scope_is_refused_by_planning_plan_too()
    {
        // MRP45b's cycle: S and R, each the other's component.
        var k = BaseKernel(
            Item("S", "S", "L", Goods, CostingMethod.Average),
            Item("R", "R", "L", Goods, CostingMethod.Average),
            Bom("R", V1Code, Oct(1), Line("S", 1m)),
            Certify("R", V1Code),
            Bom("S", V1Code, Oct(1), Line("R", 0.5m)),
            Certify("S", V1Code));

        var requirements = await QueryRefusedAsync(k, PlanningReadNames.Requirements, Filters("S", AsOf));
        var plan = await QueryRefusedAsync(k, PlanningReadNames.Plan, Filters("S", AsOf));

        Assert.Equal(PlanningErrors.CycleInScope, plan.Code);
        Assert.Equal(ErrorText(requirements), ErrorText(plan));
    }

    [Fact]
    public async Task PE13_planning_plan_reads_what_the_plan_reads_and_nothing_outside_the_scope()
    {
        // The read bound of MRP44: the row reads no more states than PlanAsync, and SHELF's 200 orders and lines outside
        // the scope add none.
        var (bare, _) = GPlan();
        var (crowded, _) = GPlan();
        const string shelf = "SHELF";
        Run(crowded, Item(shelf, "Shelf", "PCS", Products, CostingMethod.Fifo));
        for (var i = 0; i < 200; i++)
        {
            ReleasedSale(crowded, shelf, 1m, Dec(14));
        }

        var planStore = new CountingStateStore(bare);
        await PlanAsync(bare, Door, store: planStore);
        var bareStore = new CountingStateStore(bare);
        await PlanRowAsync(bare, Door, store: bareStore);
        var crowdedStore = new CountingStateStore(crowded);
        await PlanRowAsync(crowded, Door, store: crowdedStore);

        Assert.True(bareStore.StatesRead <= planStore.StatesRead, $"planning.plan read {bareStore.StatesRead} states; the plan reads {planStore.StatesRead}.");
        Assert.Equal(bareStore.StatesRead, crowdedStore.StatesRead);
    }
}
