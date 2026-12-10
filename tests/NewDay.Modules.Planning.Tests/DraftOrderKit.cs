using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Orders;
using NewDay.Modules.Planning.Tests.Proposals;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>A C1 world: the kernel, G-PLAN's documents (MO-1 or PO-2 being the drafts an acceptance created) and SO-3 when the given has it.</summary>
public sealed record DraftWorld(InMemoryKernel Kernel, GPlanDocs Docs, string? So3 = null)
{
    /// <summary>MO-1's stream version (the production <c>orderVersion</c> a read takes, C1-1).</summary>
    public long Mo1Version => DraftOrderKit.ProductionVersion(Kernel, Docs.Mo1);

    /// <summary>PO-2's <c>PurchaseOrderState.Version</c> (v of G-DRAFT-PO).</summary>
    public long Po2Version => DraftOrderKit.PurchaseVersion(Kernel, Docs.Po2);
}

/// <summary>
/// The givens of docs/specs/planning.md <i>C1: change proposals for draft orders</i> (#610) on <see cref="PlanningKit"/>:
/// G-DRAFT-MO and G-DRAFT-PO, where the given's draft is made "in the given order's place" by person P accepting a set
/// saved without a basis that holds exactly that order (<i>Givens (C1)</i>, C1-3). Everything is built with commands;
/// order numbers are read from the results.
/// <para>
/// A change proposal's quantity is the order's <b>new total</b> (C1-1), so a plan with change proposals keeps
/// quantity = quantityBefore + Σ pegging + excess (C1-5), not P1's quantity = Σ pegging + excess. <see cref="ReadAsync"/>
/// therefore checks the conservation invariant in that form (<see cref="AssertConsistentC1"/>); on every proposal without
/// <c>changesOrder</c> it is exactly <see cref="PlanningKit.AssertConsistent"/>.
/// </para>
/// </summary>
public static class DraftOrderKit
{
    /// <summary>The set ids of the givens' acceptances (S0 and S0' of the spec; set ids allow no apostrophe).</summary>
    public const string SetMo = "S0";
    public const string SetPo = "S0P";

    public const string ChangeProduction = "production.change-order";
    public const string ChangePurchase = "purchase.change-order";

    // ---- versions and states ------------------------------------------------------------------------------------------------

    public static long ProductionVersion(InMemoryKernel kernel, string orderNo) => kernel.Load(ProductionStreams.Order(Company, orderNo)).Version;

    public static PurchaseOrderState PurchaseOrder(InMemoryKernel kernel, string orderNo) =>
        kernel.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, orderNo)) ?? throw new Xunit.Sdk.XunitException($"No purchase order {orderNo}.");

    public static long PurchaseVersion(InMemoryKernel kernel, string orderNo) => PurchaseOrder(kernel, orderNo).Version;

    // ---- making drafts by acceptance ----------------------------------------------------------------------------------------

    /// <summary>Saves a set without a basis holding <paramref name="proposal"/> and accepts it as person P; returns the order number drawn.</summary>
    public static string ByAcceptance(InMemoryKernel kernel, string setId, ProposalInput proposal) =>
        ByAcceptance(c => Run(kernel, c), setId, proposal);

    /// <summary><see cref="ByAcceptance(InMemoryKernel, string, ProposalInput)"/> on any kernel: <paramref name="run"/> executes one command as person P and must commit.</summary>
    public static string ByAcceptance(Func<Command, ExecutionResult> run, string setId, ProposalInput proposal)
    {
        ArgumentNullException.ThrowIfNull(run);
        run(ProposalKit.Save([proposal], setId: setId));
        var accepted = run(new AcceptProposals(Id(), setId));
        var series = proposal.Kind == ProposalKind.Production ? MoSeries : "PO";
        return Assert.Single(accepted.Numbers, n => n.Series == series).Value;
    }

    /// <summary>S0: production DOOR 4, alternative 1, start 9 Dec, due 10 Dec.</summary>
    public static ProposalInput S0Mo1() => ProposalKit.Production("P-1", Door, "1", Dec(9), Dec(10), quantity: 4m);

    /// <summary>S0': purchase COIL-1000 V1, 30 × 16.50 EUR, order date 3 Dec, due 16 Dec.</summary>
    public static ProposalInput S0Po2() => ProposalKit.Purchase("P-1", Coil1000, V1, 30m, Dec(3), Dec(16), 16.50m, "EUR");

    // ---- the givens -------------------------------------------------------------------------------------------------------------

    /// <summary>How G-PLAN's MO-1 and PO-2 are made in a C1 given.</summary>
    public enum Made
    {
        /// <summary>As G-PLAN: by hand (MO-1 released, PO-2 issued unless said otherwise).</summary>
        AsGPlan,

        /// <summary>By person P accepting a set saved without a basis (C1-3).</summary>
        ByAcceptance,

        /// <summary>By hand and left a draft (MRP105).</summary>
        ByHandDraft,
    }

    /// <summary>
    /// G-PLAN (planning.md Givens), with MO-1 and PO-2 made as <paramref name="mo1"/> and <paramref name="po2"/>, in their
    /// place; PO-2 issued when <paramref name="po2Issued"/>; then G-PLAN's parameters (changed by <paramref name="parameters"/>),
    /// G-SOURCING and <paramref name="more"/>.
    /// </summary>
    public static (InMemoryKernel Kernel, GPlanDocs Docs) Build(
        Made mo1,
        Made po2,
        bool po2Issued,
        Func<SetItemPlanningParameters, SetItemPlanningParameters>? parameters = null,
        IModule[]? extraModules = null,
        params Command[] more)
    {
        var k = BaseKernelWith(extraModules ?? []);
        return (k, BuildOn(c => Run(k, c), mo1, po2, po2Issued, parameters, [], more));
    }

    /// <summary>
    /// <see cref="Build"/>'s commands on any kernel that already holds the M1 givens and <see cref="PlanningKit.PlanningBase"/>:
    /// <paramref name="run"/> executes one command as person P and must commit. <paramref name="beforeOrders"/> run after the
    /// stock and before MO-1 (a BOM version MO-1 must be created on).
    /// </summary>
    public static GPlanDocs BuildOn(
        Func<Command, ExecutionResult> run,
        Made mo1,
        Made po2,
        bool po2Issued,
        Func<SetItemPlanningParameters, SetItemPlanningParameters>? parameters,
        Command[] beforeOrders,
        params Command[] more)
    {
        ArgumentNullException.ThrowIfNull(run);
        var po1 = No(run(Po(V1, Dec(1), Plant, PoLine(Coil2000, 60m, 32.00m), PoLine(Coil1000, 30m, 16.00m), PoLine(Coil1000, 30m, 16.00m), PoLine(Coil1250, 24m, 20.00m), PoLine(Coil2000, 12m, 32.00m))), "PO");
        run(IssuePo(po1));
        var gr1 = No(
            run(Receive(
                po1,
                Dec(1),
                RcLine(1, 60m, "K-21").WithLotAttributes(Coil(2000m, 60m, 1884m)),
                RcLine(2, 30m, "K-22").WithLotAttributes(Coil(1000m, 30m, 471m)),
                RcLine(3, 30m, "K-23").WithLotAttributes(Coil(1000m, 30m, 471m)),
                RcLine(4, 24m, "K-24").WithLotAttributes(Coil(1250m, 24m, 471m)),
                RcLine(5, 12m, "K-25").WithLotAttributes(Coil(1000m, 12m, 188.4m)))),
            "GR");
        run(StockOut(Dec(2), Plant, ILine(Coil2000, 27m, "K-21"), ILine(Coil1000, 23m, "K-23")));
        run(StockIn(Dec(2), Plant, RLine(Blank, 1m, 49.50m, lot: "BL-90"), new StockReceiptLine(Door, 2m, 81.50m, Serials: ["D-1", "D-2"])));

        foreach (var command in beforeOrders)
        {
            run(command);
        }

        string mo1No;
        if (mo1 == Made.ByAcceptance)
        {
            mo1No = ByAcceptance(run, SetMo, S0Mo1());
        }
        else
        {
            mo1No = OrderNo(run(new CreateProductionOrder(Id(), Door, Plant, Dec(9), 4m, DueDate: Dec(10))));
            if (mo1 == Made.AsGPlan)
            {
                run(Release(mo1No, Dec(3)));
            }
        }

        var mo2 = OrderNo(run(CoOrder(Blank, 2m, Dec(8), "B") with { DueDate = Dec(8) }));
        run(Release(mo2, Dec(3)));
        run(new ReserveProductionMaterial(Id(), mo2, 1, 6m, Lot: "K-22"));

        var po2No = po2 == Made.ByAcceptance
            ? ByAcceptance(run, SetPo, S0Po2())
            : No(run(Po(V1, Dec(3), Plant, PoLine(Coil1000, 30m, 16.50m) with { ExpectedDate = Dec(16) })), "PO");
        if (po2Issued)
        {
            run(IssuePo(po2No));
        }

        var so1 = No(run(new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, 10m, 250.00m)], RequestedDate: Dec(14))), "SO");
        run(new ReleaseSalesOrder(Id(), so1));

        foreach (var command in GPlanParameters(parameters).Concat(GSourcing()).Concat(more))
        {
            run(command);
        }

        return new GPlanDocs(po1, gr1, mo1No, mo2, po2No, so1);
    }

    /// <summary>
    /// G-DRAFT-MO: G-PLAN with MO-1 not released and created by an acceptance (S0); DOOR's parameters
    /// <c>joinDraftOrders</c> true, <c>batchWindowDays</c> 5, then <paramref name="door"/> applied to DOOR's row.
    /// </summary>
    public static DraftWorld DraftMo(Func<SetItemPlanningParameters, SetItemPlanningParameters>? door = null, IModule[]? extraModules = null, params Command[] more)
    {
        var (k, d) = Build(
            Made.ByAcceptance,
            Made.AsGPlan,
            po2Issued: true,
            p => p.ItemNo == Door ? (door ?? (x => x))(p with { JoinDraftOrders = true, BatchWindowDays = 5 }) : p,
            extraModules,
            more);
        return new DraftWorld(k, d);
    }

    /// <summary>
    /// G-DRAFT-PO: G-PLAN with PO-2 created by an acceptance (S0') and left a draft; COIL-1000's parameters
    /// <c>joinDraftOrders</c> true, <c>batchWindowDays</c> 7; SO-3 C1 COIL-1000 80 requested 20 Dec.
    /// <paramref name="po2"/> and <paramref name="po2Issued"/> vary PO-2 (MRP95, MRP105).
    /// </summary>
    public static DraftWorld DraftPo(Made po2 = Made.ByAcceptance, bool po2Issued = false, Func<SetItemPlanningParameters, SetItemPlanningParameters>? coil = null, IModule[]? extraModules = null, params Command[] more)
    {
        var (k, d) = Build(
            Made.AsGPlan,
            po2,
            po2Issued,
            p => p.ItemNo == Coil1000 ? (coil ?? (x => x))(p with { JoinDraftOrders = true, BatchWindowDays = 7 }) : p,
            extraModules,
            more);
        var so3 = ReleasedSale(k, Coil1000, 80m, Dec(20));
        return new DraftWorld(k, d, so3);
    }

    // ---- reading ----------------------------------------------------------------------------------------------------------------

    /// <summary>The plan of <paramref name="items"/> at PLANT on 7 Dec through <see cref="PlanningReads.PlanAsync"/>, checked by <see cref="AssertConsistentC1"/>.</summary>
    public static Task<Plan> ReadAsync(InMemoryKernel kernel, string items, ReadScope? scope = null) =>
        ReadInAsync(scope ?? ScopeOf(kernel, AsOf), items);

    /// <summary>The plan of <paramref name="items"/> at PLANT on 7 Dec on any read scope (the PostgreSQL kernel's too), checked by <see cref="AssertConsistentC1"/>.</summary>
    public static async Task<Plan> ReadInAsync(ReadScope scope, string items)
    {
        var result = await PlanningReads.PlanAsync(scope, new PlanRequest(Plant, items.Split(','), AsOf), PlanningKit.Ct);
        var json = WireJson(result);
        var plan = new Plan(json["header"]!.AsObject(), Arr(json, "requirements"), Arr(json, "proposals"));
        AssertConsistentC1(plan);
        return plan;
    }

    /// <summary>
    /// <see cref="PlanningKit.AssertConsistent"/> with C1-5: per proposal, quantity = (quantityBefore, 0 for a new proposal) +
    /// Σ pegging + excess, excess ≥ 0, and the proposed parts naming it add up to its pegging; per row as P1.
    /// </summary>
    public static void AssertConsistentC1(Plan plan)
    {
        foreach (var row in plan.Rows)
        {
            var text = RowText(row);
            decimal reserved = Num(row, "reserved"), stock = Num(row, "stock"), incoming = Num(row, "incoming"), proposed = Num(row, "proposed"), uncovered = Num(row, "uncovered");
            Assert.True(reserved >= 0m && stock >= 0m && incoming >= 0m && proposed >= 0m && uncovered >= 0m, $"Negative coverage: {text}");
            Assert.True(reserved + stock + incoming + proposed + uncovered == Num(row, "quantity"), $"Coverage + uncovered ≠ quantity: {text}");
            var parts = Arr(row, "coverage");
            foreach (var (source, column) in new[] { ("reserved", reserved), ("stock", stock), ("incoming", incoming), ("proposed", proposed) })
            {
                Assert.True(parts.Where(p => Txt(p, "source") == source).Sum(p => Num(p, "quantity")) == column, $"The {source} parts do not add up to {column}: {text}");
            }
        }

        foreach (var proposal in plan.Proposals)
        {
            var id = Txt(proposal, "id");
            var pegged = Arr(proposal, "pegging").Sum(p => Num(p, "quantity"));
            var before = NumOpt(proposal, "quantityBefore") ?? 0m;
            Assert.True(Num(proposal, "quantity") == before + pegged + Num(proposal, "excess"), $"Quantity ≠ quantityBefore + served + excess: {ProposalText(proposal)} {ChangeText(proposal)}");
            Assert.True(Num(proposal, "excess") >= 0m, $"Negative excess: {ProposalText(proposal)}");
            var drawn = plan.Rows.SelectMany(r => Arr(r, "coverage")).Where(p => Txt(p, "source") == "proposed" && Opt(p, "proposalId") == id).Sum(p => Num(p, "quantity"));
            Assert.True(drawn == pegged, $"{id}: the rows draw {N(drawn)} but its pegging is {N(pegged)}.");
        }
    }

    /// <summary>
    /// The C1 members of a proposal row as "ORDER[/LINE] v=VERSION before=QTY", or "-" for a proposal that changes no order
    /// (all four members null or absent).
    /// </summary>
    public static string ChangeText(JsonObject p)
    {
        var order = Opt(p, "changesOrder");
        if (order is null)
        {
            Assert.True(NumOpt(p, "changesLine") is null && NumOpt(p, "orderVersion") is null && NumOpt(p, "quantityBefore") is null, $"A proposal without changesOrder has another C1 member: {p.ToJsonString()}");
            return "-";
        }

        var line = NumOpt(p, "changesLine") is { } l ? "/" + N(l) : "";
        return $"{order}{line} v={N(NumOpt(p, "orderVersion") ?? -1m)} before={N(NumOpt(p, "quantityBefore") ?? -1m)}";
    }

    /// <summary>Every proposal as "<see cref="PlanningKit.ProposalText"/> | <see cref="ChangeText"/>".</summary>
    public static string[] WithChanges(Plan plan) => [.. plan.Proposals.Select(p => ProposalText(p) + " | " + ChangeText(p))];

    /// <summary>
    /// A proposal row of <c>planning.proposals</c> as the input the web's <i>Save proposals</i> sends
    /// (<see cref="ProposalKit.ToInput"/>) with the four C1 members carried over.
    /// </summary>
    public static ProposalInput ToInputC1(JsonObject row) =>
        ProposalKit.ToInput(row) with
        {
            ChangesOrder = Opt(row, "changesOrder"),
            ChangesLine = NumOpt(row, "changesLine") is { } line ? (int)line : null,
            OrderVersion = NumOpt(row, "orderVersion") is { } version ? (long)version : null,
            QuantityBefore = NumOpt(row, "quantityBefore"),
        };

    /// <summary>The proposals and basis of <c>planning.proposals</c> for <paramref name="items"/> as a save command of <paramref name="setId"/> (scope {items, 90}).</summary>
    public static async Task<(SaveProposals Command, JsonObject[] Rows)> SaveFromReadC1Async(InMemoryKernel kernel, string setId, string items)
    {
        var (rows, basis) = await ProposalKit.ReadProposalsAsync(kernel, items);
        var command = ProposalKit.Save([.. rows.Select(ToInputC1)], setId, basis, new ProposalScope(items.Split(','), 90));
        return (command, rows);
    }

    /// <summary>The follow-up id of a production change (spec C1 <c>planning.accept-proposals</c>), computed independently.</summary>
    public static Guid ProductionChangeFollowUp(string setId, string orderNo) =>
        DerivedIds.For(ProposalKit.Tenant, "planning-accept", Company.Value.ToString("D"), setId, "production-change", orderNo);

    /// <summary>The follow-up id of a purchase change (one per changed purchase order).</summary>
    public static Guid PurchaseChangeFollowUp(string setId, string orderNo) =>
        DerivedIds.For(ProposalKit.Tenant, "planning-accept", Company.Value.ToString("D"), setId, "purchase-change", orderNo);
}
