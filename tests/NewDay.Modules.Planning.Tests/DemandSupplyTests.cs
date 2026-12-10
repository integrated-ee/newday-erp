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
/// docs/specs/planning.md §2 "Demand and supply (P1)", MRP10–MRP18: what is demand and what is supply, their dates and
/// order, the scope (levels, BOM versions, cycles, partial scope).
/// </summary>
public sealed class DemandSupplyTests
{
    [Fact]
    public async Task MRP10_G_PLAN_gives_four_rows_and_two_proposals()
    {
        // [SCENARIO] MRP10
        var (k, d) = GPlan();

        var plan = await PlanAsync(k, Door);

        Assert.Equal(Mrp10Scope, plan.Scope);
        Assert.Empty(plan.Warnings);
        Assert.Equal(Mrp10Rows(d), plan.AllRows);
        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
    }

    [Fact]
    public async Task MRP10_the_two_queries_page_over_the_same_plan()
    {
        // [SCENARIO] MRP10: planning.requirements and planning.proposals return the plan's rows and proposals.
        var (k, d) = GPlan();

        var (rows, _) = await QueryAllAsync(k, PlanningReadNames.Requirements, Filters(Door, AsOf));
        var (proposals, _) = await QueryAllAsync(k, PlanningReadNames.Proposals, Filters(Door, AsOf));

        Assert.Equal(Mrp10Rows(d), rows.Select(RowText));
        Assert.Equal(Mrp10Proposals(d), proposals.Select(ProposalText));
    }

    [Fact]
    public async Task MRP11_a_draft_sales_order_is_not_demand_and_consumption_shipment_close_and_location_change_count()
    {
        // [SCENARIO] MRP11, step by step on one history.
        var (k, d) = GPlan();

        // A draft sales order SO-2 DOOR 5 is not demand: the plan is MRP10's.
        var so2 = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 5m, 250.00m)], RequestedDate: Dec(14))), "SO");
        var plan = await PlanAsync(k, Door);
        Assert.Equal(Mrp10Rows(d), plan.AllRows);
        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
        Assert.DoesNotContain(plan.Rows, r => (Opt(r, "document") ?? "").StartsWith(so2 + "/", StringComparison.Ordinal));

        // MO-1 consumes 1 BLANK (lot BL-90): MO-1/1 is 3 and its reservation was used, so it shows reserved 0.
        // Dated on MO-1's start, 9 Dec: a posting cannot be dated before it (production.posting-before-order).
        Run(k, Consume(d.Mo1, Dec(9), Comp(1, 1m, lot: "BL-90")));
        plan = await PlanAsync(k, Door);
        var mo1Line = plan.Row(Blank, $"{d.Mo1}/1");
        Assert.Equal(3m, Num(mo1Line, "quantity"));
        Assert.Equal(0m, Num(mo1Line, "reserved"));
        Assert.Equal($"{Blank} production-component {d.Mo1}/1 2026-12-09 3: incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed", RowText(mo1Line));

        // SO-1 ships 3 (D-1, D-2 and D-3, received first): SO-1/1 is 7, and no DOOR is left in stock.
        Run(k, StockIn(Dec(4), Plant, new StockReceiptLine(Door, 1m, 81.50m, Serials: ["D-3"])));
        Run(k, new PostSalesShipment(Id(), d.So1, Dec(5), [new SalesShipmentLineInput(1, 3m, Serials: ["D-1", "D-2", "D-3"])]));
        plan = await PlanAsync(k, Door);
        Assert.Equal(
            $"{Door} sales-line {d.So1}/1 2026-12-14 7: incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 3 => proposed",
            Assert.Single(plan.RowsOf(Door)));

        // A closed production order of DOOR is neither demand (its BLANK line) nor supply (its DOOR output).
        var before = plan.Whole();
        var closed = OrderNo(Run(k, new CreateProductionOrder(Id(), Door, Plant, Dec(9), 1m, DueDate: Dec(10))));
        Run(k, Release(closed, Dec(4)));
        Run(k, CloseOrder(closed, Dec(5)));
        plan = await PlanAsync(k, Door);
        Assert.Equal(before, plan.Whole());
        Assert.DoesNotContain(plan.Rows, r => (Opt(r, "document") ?? "").StartsWith(closed + "/", StringComparison.Ordinal));
        Assert.DoesNotContain(plan.Rows.SelectMany(r => Arr(r, "coverage")), p => Opt(p, "orderNo") == closed);

        // MO-1's BLANK line moved to STORE (posted on MO-1's start, 9 Dec): MO-1/1 is not a PLANT row, and MO-2's 2 now go to P-1/1.
        Run(k, new ChangeProductionOrder(Id(), d.Mo1, Dec(9), Components: [new ProductionComponentInput(1, Blank, 4m, Store)]));
        plan = await PlanAsync(k, Door);
        Assert.DoesNotContain(plan.Rows, r => Opt(r, "document") == $"{d.Mo1}/1");
        Assert.Equal(
            [$"{Blank} planned-component P-1/1 2026-12-12 3: incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed"],
            plan.RowsOf(Blank));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MRP12_a_sales_line_dated_before_asOf_is_past_due_and_dated_asOf(bool requested)
    {
        // [SCENARIO] MRP12: requested 1 Dec, or no requested date (order date 3 Dec): dated 7 Dec, pastDue true. The DOOR
        // proposal starts on asOf (7 − 2 = 5 Dec is before 7 Dec), so it is due 9 Dec and late; MO-1 (10 Dec) is late too.
        var (k, d) = GPlan(new GPlanOptions { So1Requested = requested ? Dec(1) : null });

        var plan = await PlanAsync(k, Door);

        var row = plan.Row(Door, $"{d.So1}/1");
        Assert.True(Bool(row, "pastDue"));
        Assert.Equal("2026-12-07", Txt(row, "date"));
        Assert.Equal(
            $"{Door} sales-line {d.So1}/1 2026-12-07 10 past-due: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4 late, proposed P-1 4 late => late",
            RowText(row));
        Assert.Equal($"P-1 production {Door} 1 q=4 excess=0 start 2026-12-07 due 2026-12-09 late for [{d.So1}/1 4]", plan.AllProposals[0]);
    }

    [Fact]
    public async Task MRP12_a_sales_line_after_the_horizon_end_is_not_a_row_and_gets_no_proposal()
    {
        // [SCENARIO] MRP12: requested 10 Mar 2027, after the horizon end 7 Mar 2027.
        var (k, d) = GPlan(new GPlanOptions { So1Requested = new DateOnly(2027, 3, 10) });

        var plan = await PlanAsync(k, Door);

        Assert.Equal("2027-03-07", Txt(plan.Header, "horizonEnd"));
        Assert.Equal(Mrp10Scope, plan.Scope);
        Assert.Empty(plan.RowsOf(Door));
        Assert.DoesNotContain(plan.Proposals, p => Txt(p, "itemNo") == Door);
        Assert.DoesNotContain(plan.Rows, r => Opt(r, "document") == $"{d.So1}/1");
    }

    [Theory]
    [InlineData(7, true)]
    [InlineData(8, false)]
    public async Task MRP12_edge_the_horizon_end_itself_is_inside_the_horizon(int marchDay, bool isRow)
    {
        // Edge of MRP12 ("within asOf … asOf + horizonDays", erratum PE8: both ends included): 7 Mar 2027 is a row, 8 Mar is not.
        var (k, d) = GPlan(new GPlanOptions { So1Requested = new DateOnly(2027, 3, marchDay) });

        var plan = await PlanAsync(k, Door);

        Assert.Equal(isRow, plan.Rows.Any(r => Opt(r, "document") == $"{d.So1}/1"));
    }

    [Fact]
    public async Task MRP12_horizonDays_shortens_the_horizon()
    {
        // MRP12 with horizonDays 7: the horizon ends 14 Dec, so SO-1 requested 15 Dec is not a row.
        var (k, d) = GPlan(new GPlanOptions { So1Requested = Dec(15) });

        var plan = await PlanAsync(k, Door, horizonDays: 7);

        Assert.Equal("2026-12-14", Txt(plan.Header, "horizonEnd"));
        Assert.DoesNotContain(plan.Rows, r => Opt(r, "document") == $"{d.So1}/1");
    }

    [Fact]
    public async Task MRP13_demand_order_is_date_then_kind_rank_then_document_number_order()
    {
        // [SCENARIO] MRP13
        const string panel = "PANEL";
        var (k, d) = GPlan(more: GPlanParameter(Door, p => p with { SafetyStock = 1m }));
        Run(k, Item(panel, "Panel", "PCS", Products, CostingMethod.Fifo));
        Run(k, Bom(panel, V1Code, Oct(1), Line(Door, 1m)));
        Run(k, Certify(panel, V1Code));
        Run(k, Routing(panel, V1Code, Oct(1), 1m, new RoutingOperation(10, Assy, "Assembly", RunHours: 1.0m)));
        Run(k, CertifyRouting(panel, V1Code));

        var so2 = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 1m, 250.00m)], RequestedDate: Dec(9))), "SO");
        for (var i = 3; i <= 9; i++)
        {
            var cancelled = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 1m, 250.00m)], RequestedDate: Dec(9))), "SO");
            Run(k, new CancelSalesOrder(Id(), cancelled));
        }

        var so10 = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 1m, 250.00m)], RequestedDate: Dec(9))), "SO");
        Run(k, new ReleaseSalesOrder(Id(), so10));
        Run(k, new ReleaseSalesOrder(Id(), so2));
        var mo3 = OrderNo(Run(k, new CreateProductionOrder(Id(), panel, Plant, Dec(9), 1m)));
        Assert.Equal(("SO-2", "SO-10"), (so2, so10));

        var plan = await PlanAsync(k, Door);

        Assert.Equal(
        [
            $"{Door} safety-stock - 2026-12-07 1: stock D-1 1 => covered",
            $"{Door} production-component {mo3}/1 2026-12-09 1: stock D-2 1 => covered",
            $"{Door} sales-line {so2}/1 2026-12-09 1: incoming {d.Mo1}/1 2026-12-10 1 late => late",
            $"{Door} sales-line {so10}/1 2026-12-09 1: incoming {d.Mo1}/1 2026-12-10 1 late => late",
            $"{Door} sales-line {d.So1}/1 2026-12-14 10: incoming {d.Mo1}/1 2026-12-10 2, proposed P-1 8 => proposed",
        ],
            plan.RowsOf(Door));
        Assert.Contains($"planning.partial-scope {{item={Door}, usedBy={panel}}}", plan.WarningsByCode());
    }

    [Fact]
    public async Task MRP14_a_proposal_explodes_through_the_BOM_version_valid_on_its_start_date()
    {
        // [SCENARIO] MRP14, as given: P-1 starts 12 Dec, before V2 (13 Dec), so the plan is MRP10's.
        var (k, d) = GPlan(more: [Bom(Door, "V2", Dec(13), Line(Blank, 1m, 5m)), Certify(Door, "V2")]);

        var plan = await PlanAsync(k, Door);

        Assert.Equal(Mrp10Scope, plan.Scope);
        Assert.Equal(Mrp10Rows(d), plan.AllRows);
        Assert.Equal(Mrp10Proposals(d), plan.AllProposals);
    }

    [Fact]
    public async Task MRP14_with_SO_1_on_16_Dec_P_1_uses_V2_with_scrap_and_BLANK_needs_a_second_proposal()
    {
        // [SCENARIO] MRP14, SO-1 requested 16 Dec: P-1 DOOR 4 starts 14 Dec and explodes through V2: BLANK 4 × 1.05 = 4.2.
        // P-2 (made for MO-1/1's 1, excess 1) gives P-1/1 1; 3.2 cannot join P-2 (9 Dec < 14 − 3), so P-3 is 2 batches.
        var (k, d) = GPlan(new GPlanOptions { So1Requested = Dec(16) }, Bom(Door, "V2", Dec(13), Line(Blank, 1m, 5m)), Certify(Door, "V2"));

        var plan = await PlanAsync(k, Door);

        Assert.Equal(
        [
            $"{Door} sales-line {d.So1}/1 2026-12-16 10: stock D-1+D-2 2, incoming {d.Mo1}/1 2026-12-10 4, proposed P-1 4 => proposed",
            $"{Blank} production-component {d.Mo1}/1 2026-12-09 4: reserved BL-90 1, incoming {d.Mo2}/1 2026-12-08 2, proposed P-2 1 => proposed",
            $"{Blank} planned-component P-1/1 2026-12-14 4.2: proposed P-2 1, proposed P-3 3.2 => proposed",
            $"{Coil2000} planned-component P-2/1 2026-12-08 3: stock K-21 3 => covered",
            $"{Coil2000} planned-component P-3/1 2026-12-13 6: stock K-21 6 => covered",
        ],
            plan.AllRows);
        Assert.Equal(
        [
            $"P-1 production {Door} 1 q=4 excess=0 start 2026-12-14 due 2026-12-16 for [{d.So1}/1 4]",
            $"P-2 production {Blank} A q=2 batches=1 excess=0 start 2026-12-08 due 2026-12-09 for [{d.Mo1}/1 1, P-1/1 1]",
            $"P-3 production {Blank} A q=4 batches=2 excess=0.8 start 2026-12-13 due 2026-12-14 for [P-1/1 3.2]",
        ],
            plan.AllProposals);
        Assert.Equal(4.200000m, Num(plan.Row(Blank, "P-1/1"), "quantity"));
    }

    private const string Plate = "PLATE";

    /// <summary>PLATE: a co-product BOM from 1 Oct of COIL-1000 2.5 m with 10 % scrap per batch → PLATE 2 (PE20).</summary>
    private static Command[] PlateData() =>
    [
        Item(Plate, "Plate", "PCS", Products, CostingMethod.Fifo),
        CoBom(Plate, V1Code, Oct(1), [Line(Coil1000, 2.5m, 10m)], [new BomOutput(Plate, 2m, Weight: 1m)], new BomAllocation(AllocationMethod.Physical)),
        Certify(Plate, V1Code),
        Params(Plate, PlanningReplenishment.Production, lead: 1),
    ];

    [Fact]
    public async Task PE20_a_co_product_proposals_input_demand_applies_the_scrap_as_a_production_order_does()
    {
        // Erratum PE20 (the review of #492): Manufacturing's co-product order expects input per batch × (1 + scrap%) ×
        // batches (manufacturing.md "components"), so a co-product proposal's planned-component is the same: SO PLATE 6 →
        // P-1 3 batches, COIL-1000 2.5 × 1.1 × 3 = 8.25 m on 13 Dec.
        var k = BaseKernel(PlateData());
        var so = ReleasedSale(k, Plate, 6m, Dec(14));

        var plan = await PlanAsync(k, Plate);

        var proposal = plan.Proposal("P-1");
        Assert.Equal(3m, Num(proposal, "batches"));
        var row = plan.Row(Coil1000, "P-1/1");
        Assert.Equal("planned-component", Txt(row, "kind"));
        Assert.Equal("2026-12-13", Txt(row, "date"));
        Assert.Equal(8.25m, Num(row, "quantity"));

        // The same order made by Manufacturing (another kernel, so it does not change the plan).
        var manufacturing = BaseKernel(PlateData());
        var mo = OrderNo(Run(manufacturing, CoOrder(Plate, 3m, Dec(13))));
        var order = manufacturing.State<ProductionOrderState>(ProductionStreams.Order(TestContexts.Default.Company, mo))!;
        Assert.Equal(Assert.Single(order.Components).ExpectedQuantity, Num(row, "quantity"));
        Assert.Equal(so + "/1", Opt(Assert.Single(Arr(proposal, "pegging")), "document"));
    }

    [Fact]
    public async Task PE21_a_production_proposal_with_no_BOM_version_valid_on_its_start_warns_and_is_not_exploded()
    {
        // Erratum PE21 (the review of #492): GADGET's only certified BOM starts 1 Jan 2027; P-1 for SO 14 Dec starts 13 Dec.
        // P-1 stays a production proposal; it has no planned-component rows, and the read warns planning.no-bom-version
        // (field itemNo, args item and the start date).
        const string gadget = "GADGET", part = "PART-G";
        var k = BaseKernel(
            Item(gadget, "Gadget", "PCS", Products, CostingMethod.Fifo),
            Item(part, "Part", "PCS", Goods, CostingMethod.Fifo),
            Bom(gadget, V1Code, new DateOnly(2027, 1, 1), Line(part, 2m)),
            Certify(gadget, V1Code),
            Params(gadget, PlanningReplenishment.Production, lead: 1),
            Params(part, PlanningReplenishment.Purchase));
        var so = ReleasedSale(k, gadget, 5m, Dec(14));

        var plan = await PlanAsync(k, gadget);

        var p1 = Assert.Single(plan.Proposals);
        Assert.Equal(("P-1", "production", gadget, 5m), (Txt(p1, "id"), Txt(p1, "kind"), Txt(p1, "itemNo"), Num(p1, "quantity")));
        Assert.Equal(("2026-12-13", "2026-12-14"), (Opt(p1, "startDate"), Txt(p1, "dueDate")));
        Assert.Equal(so + "/1", Opt(Assert.Single(Arr(p1, "pegging")), "document"));
        Assert.DoesNotContain(plan.Rows, r => Txt(r, "kind") == "planned-component");
        Assert.Empty(plan.RowsOf(part));
        var warning = Assert.Single(plan.Warnings, w => w.StartsWith("planning.no-bom-version", StringComparison.Ordinal));
        Assert.Equal($"planning.no-bom-version itemNo {{date=2026-12-13, item={gadget}}}", warning);
    }

    [Fact]
    public async Task MRP15_an_item_is_planned_once_at_its_longest_path_level()
    {
        // [SCENARIO] MRP15
        const string x = "X", y = "Y", z = "Z";
        var k = BaseKernel(
            Item(x, "X", "PCS", Products, CostingMethod.Fifo),
            Item(y, "Y", "PCS", Products, CostingMethod.Fifo),
            Item(z, "Z", "PCS", Goods, CostingMethod.Fifo),
            Bom(x, V1Code, Oct(1), Line(y, 1m), Line(z, 1m)),
            Certify(x, V1Code),
            Bom(y, V1Code, Oct(1), Line(z, 2m)),
            Certify(y, V1Code),
            Params(x, PlanningReplenishment.Production),
            Params(y, PlanningReplenishment.Production),
            Params(z, PlanningReplenishment.Purchase));
        var so = ReleasedSale(k, x, 1m, Dec(14));

        var plan = await PlanAsync(k, x);

        Assert.Equal(["X 0", "Y 1", "Z 2"], plan.Scope);
        Assert.Equal(
        [
            $"X sales-line {so}/1 2026-12-14 1: proposed P-1 1 => proposed",
            "Y planned-component P-1/1 2026-12-14 1: proposed P-2 1 => proposed",
            "Z planned-component P-1/2 2026-12-14 1: proposed P-3 1 => proposed",
            "Z planned-component P-2/1 2026-12-14 2: proposed P-3 2 => proposed",
        ],
            plan.AllRows);
        Assert.Equal(
        [
            $"P-1 production X 1 q=1 excess=0 start 2026-12-14 due 2026-12-14 for [{so}/1 1]",
            "P-2 production Y 1 q=1 excess=0 start 2026-12-14 due 2026-12-14 for [P-1/1 1]",
            "P-3 purchase Z no-vendor - q=3 excess=0 order 2026-12-14 due 2026-12-14 for [P-1/2 1, P-2/1 2]",
        ],
            plan.AllProposals);
        Assert.Null(Opt(plan.Proposal("P-3"), "vendorId"));
        Assert.Equal(["planning.no-sourcing {item=Z}"], plan.WarningsByCode());
    }

    [Fact]
    public async Task MRP16_a_cycle_of_average_items_is_refused_cycle_in_scope_with_the_items_sorted()
    {
        // [SCENARIO] MRP16 (erratum PE4: a pair of average items S and R whose certified BOMs use each other).
        var k = BaseKernel(
            Item("S", "Solvent S", "L", Goods, CostingMethod.Average),
            Item("R", "Recovered R", "L", Goods, CostingMethod.Average),
            Bom("R", V1Code, Oct(1), Line("S", 1m)),
            Certify("R", V1Code),
            Bom("S", V1Code, Oct(1), Line("R", 0.5m)),
            Certify("S", V1Code),
            Params("S", PlanningReplenishment.Production),
            Params("R", PlanningReplenishment.Production));

        var error = await PlanRefusedAsync(k, new PlanRequest(Plant, ["S"], AsOf));

        Assert.Equal("planning.cycle-in-scope itemNo {items=R,S}", ErrorText(error));
        Assert.Equal(PlanningErrors.CycleInScope, error.Code);
    }

    [Fact]
    public async Task MRP16_an_item_with_an_edge_to_itself_is_a_cycle_of_one()
    {
        // MRP16 edge ("an item with an edge to itself"): AA's BOM uses AA.
        var k = BaseKernel(
            Item("AA", "Self", "L", Goods, CostingMethod.Average),
            Bom("AA", V1Code, Oct(1), Line("AA", 0.1m), Line(Sw, 1m)),
            Certify("AA", V1Code),
            Params("AA", PlanningReplenishment.Production));

        var error = await PlanRefusedAsync(k, new PlanRequest(Plant, ["AA"], AsOf));

        Assert.Equal("planning.cycle-in-scope itemNo {items=AA}", ErrorText(error));
    }

    [Fact]
    public async Task MRP16b_a_loop_through_a_standard_item_is_still_a_cycle_for_planning()
    {
        // [SCENARIO] MRP16b: U (standard) and W (FIFO); Manufacturing accepts the BOMs because U cuts the costing cycle.
        var k = BaseKernel(
            Item("U", "U", "PCS", Products, CostingMethod.Standard),
            Item("W", "W", "PCS", Products, CostingMethod.Fifo),
            Bom("W", V1Code, Oct(1), Line("U", 0.5m)),
            Certify("W", V1Code),
            Bom("U", V1Code, Oct(1), Line("W", 1m)),
            Certify("U", V1Code),
            Params("U", PlanningReplenishment.Production),
            Params("W", PlanningReplenishment.Production));

        var error = await PlanRefusedAsync(k, new PlanRequest(Plant, ["U"], AsOf));

        Assert.Equal("planning.cycle-in-scope itemNo {items=U,W}", ErrorText(error));
    }

    [Fact]
    public async Task MRP16c_a_returned_output_closes_no_cycle_and_only_an_existing_orders_output_is_supply()
    {
        // [SCENARIO] MRP16c: SOLV-R (co-product BOM: SOLVENT 10 in; SOLV-R 1 and SPENT 8 returned from SOLVENT out).
        // A draft order of 2 batches offers SOLV-R 2 (output line 1) and SPENT 16 (line 2) on 8 Dec. SOLV-R 5 and SPENT 20
        // are sold for 14 Dec. P-1 (SOLV-R 3 batches) would make SPENT 24, but a proposal's planned SPENT is never supply
        // (decision 10): SPENT's other 4 need a purchase, P-2, though SOLV-R is planned before SPENT (same level, item order).
        const string solvR = "SOLV-R", solvent = "SOLVENT", spent = "SPENT";
        var k = BaseKernel(
            Item(solvR, "Solvent run", "PCS", Products, CostingMethod.Fifo),
            Item(solvent, "Solvent", "L", Goods, CostingMethod.Average),
            Item(spent, "Spent solvent", "L", Goods, CostingMethod.Average),
            CoBom(solvR, V1Code, Oct(1), [Line(solvent, 10m)], [new BomOutput(solvR, 1m), new BomOutput(spent, 8m, BomOutputRole.Returned, ReturnsComponent: solvent)], new BomAllocation(AllocationMethod.Physical)),
            Certify(solvR, V1Code),
            Routing(solvR, V1Code, Oct(1), 1m, new RoutingOperation(10, Assy, "Recovery", RunHours: 0.5m)),
            CertifyRouting(solvR, V1Code),
            Params(solvR, PlanningReplenishment.Production),
            Params(solvent, PlanningReplenishment.Purchase),
            Params(spent, PlanningReplenishment.Purchase));
        var mo = OrderNo(Run(k, CoOrder(solvR, 2m, Dec(8)) with { DueDate = Dec(8) }));
        var soR = ReleasedSale(k, solvR, 5m, Dec(14));
        var soSpent = ReleasedSale(k, spent, 20m, Dec(14));

        var plan = await PlanAsync(k, $"{solvR},{spent}");

        // SPENT is a top item without a BOM (level 0); SOLVENT is reached from SOLV-R only (level 1). The scope's order within
        // a level is not the point here, so it is compared sorted.
        Assert.Equal([$"{solvR} 0", $"{solvent} 1", $"{spent} 0"], plan.Scope.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
        [
            $"{solvR} sales-line {soR}/1 2026-12-14 5: incoming {mo}/1 2026-12-08 2, proposed P-1 3 => proposed",
            $"{spent} sales-line {soSpent}/1 2026-12-14 20: incoming {mo}/2 2026-12-08 16, proposed P-2 4 => proposed",
            $"{solvent} production-component {mo}/1 2026-12-08 20: proposed P-3 20 => proposed",
            $"{solvent} planned-component P-1/1 2026-12-14 30: proposed P-4 30 => proposed",
        ],
            plan.AllRows);
        Assert.Equal(
        [
            $"P-1 production {solvR} 1 q=3 batches=3 excess=0 start 2026-12-14 due 2026-12-14 for [{soR}/1 3]",
            $"P-2 purchase {spent} no-vendor - q=4 excess=0 order 2026-12-14 due 2026-12-14 for [{soSpent}/1 4]",
            $"P-3 purchase {solvent} no-vendor - q=20 excess=0 order 2026-12-08 due 2026-12-08 for [{mo}/1 20]",
            $"P-4 purchase {solvent} no-vendor - q=30 excess=0 order 2026-12-14 due 2026-12-14 for [P-1/1 30]",
        ],
            plan.AllProposals);
        Assert.Equal([$"planning.no-sourcing {{item={solvent}}}", $"planning.no-sourcing {{item={spent}}}"], plan.WarningsByCode());
    }

    [Fact]
    public async Task MRP17_a_scope_item_used_by_a_BOM_outside_the_scope_warns_partial_scope()
    {
        // [SCENARIO] MRP17
        const string shelf = "SHELF";
        var (k, d) = GPlan(more:
        [
            Item(shelf, "Shelf", "PCS", Products, CostingMethod.Fifo),
            Bom(shelf, V1Code, Oct(1), Line(Coil2000, 1m)),
            Certify(shelf, V1Code),
        ]);

        var plan = await PlanAsync(k, Door);

        Assert.Equal([$"planning.partial-scope {{item={Coil2000}, usedBy={shelf}}}"], plan.WarningsByCode());
        Assert.Equal(Mrp10Rows(d), plan.AllRows);
    }

    [Fact]
    public async Task MRP18_a_purchased_item_alone_is_its_own_scope_and_its_reserved_lot_covers_MO_2()
    {
        // [SCENARIO] MRP18. BLANK's alternative B (certified, outside this scope) uses COIL-1000, so the read also warns
        // planning.partial-scope (item COIL-1000, usedBy BLANK) by the rule of "Partial scope"; the scenario does not list it.
        var (k, d) = GPlan();

        var plan = await PlanAsync(k, Coil1000);

        Assert.Equal([$"{Coil1000} 0"], plan.Scope);
        Assert.Equal([$"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered"], plan.AllRows);
        Assert.Empty(plan.Proposals);
        Assert.Equal([$"planning.partial-scope {{item={Coil1000}, usedBy={Blank}}}"], plan.WarningsByCode());
    }
}
