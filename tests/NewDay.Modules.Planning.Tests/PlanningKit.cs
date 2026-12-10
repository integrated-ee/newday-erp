using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Planning.Tests;

/// <summary>What G-PLAN (docs/specs/planning.md "Givens") does, where a scenario changes it.</summary>
public sealed record GPlanOptions
{
    /// <summary>SO-1's requested date (14 Dec); null for none (MRP12: dated by its order date, 3 Dec).</summary>
    public DateOnly? So1Requested { get; init; } = Dec(14);

    /// <summary>SO-1's DOOR quantity (10).</summary>
    public decimal So1Quantity { get; init; } = 10m;

    /// <summary>MO-1 released on 3 Dec (true); false leaves it a draft with no reservation (MRP24).</summary>
    public bool Mo1Released { get; init; } = true;

    /// <summary>MO-2's <c>production.reserve</c> of lot K-22 (true); false keeps the release's reservation for no lot (MRP20).</summary>
    public bool Mo2LotReservation { get; init; } = true;

    /// <summary>PO-2 issued (true); false leaves it a draft (MRP21).</summary>
    public bool Po2Issued { get; init; } = true;

    /// <summary>G-SOURCING (true).</summary>
    public bool Sourcing { get; init; } = true;

    /// <summary>Modules added after the planning modules (MRP34's rate source with a publication calendar).</summary>
    public IModule[] ExtraModules { get; init; } = [];
}

/// <summary>G-PLAN's documents, as drawn (the M1 givens' G-STOCK draws PO-1 and PO-2 first, so the spec's PO-1 is PO-3).</summary>
public sealed record GPlanDocs(string Po1, string Gr1, string Mo1, string Mo2, string Po2, string So1);

/// <summary>
/// The givens of docs/specs/planning.md on the kits of manufacturing.md (M1 givens, G-STOCK, G-DOOR's master data without
/// GR-80) and orders.md (V2 "Supplier Inc" and the USD rates): G-PLAN's stock, orders, parameters and sourcing, built with
/// commands only. Document numbers are read from the results, never assumed. The plan is read through
/// <see cref="PlanningReads.PlanAsync"/> and the two queries, by wire name (camelCase members, kebab-case enum values),
/// and every plan read is checked for the conservation invariant (<see cref="AssertConsistent"/>).
/// </summary>
public static class PlanningKit
{
    public const string Store = "STORE";
    public const string Usd = "USD";
    public const string Gbp = "GBP";
    public const string V2Name = "Supplier Inc";
    public const string V1Name = "Tarnija OÜ";

    public static readonly Guid V2 = new("00000000-0000-4000-8000-0000000000a2");

    /// <summary>MRP34's V4 "Brit Ltd" (GBP); not M3's carrier V4.</summary>
    public static readonly Guid Brit = new("00000000-0000-4000-8000-0000004920a4");

    /// <summary>The planning date of every scenario: 7 Dec 2026.</summary>
    public static DateOnly AsOf => Dec(7);

    /// <summary>1 ÷ 1.08: G-PLAN's USD rate from 1 Dec, EUR per USD.</summary>
    public const decimal UsdDec1 = 0.9259259259m;

    private static readonly JsonSerializerOptions RowJson = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower) },
    };

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static string Iso(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string N(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    // ---- modules and kernels ----------------------------------------------------------------------------------------

    /// <summary>The test modules of manufacturing.md with Planning after Manufacturing.</summary>
    public static IModule[] Modules()
    {
        var modules = TestModules().ToList();
        modules.Insert(modules.FindIndex(m => m is ManufacturingModule) + 1, new PlanningModule());
        return [.. modules];
    }

    /// <summary>The commands every planning kernel starts with besides the M1 givens: G-STOCK, G-DOOR's master data (no GR-80), V2, USD, GBP, STORE.</summary>
    public static Command[] PlanningBase() =>
    [
        .. GStock(),
        .. DoorGivens(),
        new CreateVendor(Id(), V2, V2Name, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic),
        new CreateCurrency(Id(), Usd, "US dollar", 2),
        new SetExchangeRate(Id(), Usd, Nov(10), 0.900000m),
        new SetExchangeRate(Id(), Usd, Nov(20), 0.920000m),
        new SetExchangeRate(Id(), Usd, Dec(1), UsdDec1),
        new CreateCurrency(Id(), Gbp, "Pound sterling", 2),
        new CreateLocation(Id(), Store, "Store"),
    ];

    /// <summary>A kernel on the M1 givens and <see cref="PlanningBase"/>, then <paramref name="more"/>; no G-PLAN stock or orders.</summary>
    public static InMemoryKernel BaseKernel(params Command[] more) => BaseKernelWith([], more);

    /// <summary><see cref="BaseKernel"/> with <paramref name="extra"/> modules after the planning modules (a rate calendar, MRP34).</summary>
    public static InMemoryKernel BaseKernelWith(IModule[] extra, params Command[] more)
    {
        var kernel = ClockedKernel(Givens(), [.. Modules(), .. extra]);
        foreach (var command in PlanningBase().Concat(more))
        {
            Run(kernel, command);
        }

        return kernel;
    }

    // ---- G-PLAN ------------------------------------------------------------------------------------------------------

    public static SetItemPlanningParameters Params(
        string item,
        PlanningReplenishment? replenishment,
        int lead = 0,
        int window = 0,
        decimal? nominalLength = null,
        decimal? nominalWidth = null,
        decimal? remnantLength = null,
        decimal safetyStock = 0m,
        decimal minimum = 0m,
        decimal multiple = 0m,
        string location = Plant) =>
        new(Id(), item, location, replenishment, lead, safetyStock, minimum, multiple, window, nominalLength, nominalWidth, remnantLength);

    /// <summary>G-PLAN's parameters table, one command per item; <paramref name="change"/> edits an item's row (by item no.).</summary>
    public static Command[] GPlanParameters(Func<SetItemPlanningParameters, SetItemPlanningParameters>? change = null)
    {
        SetItemPlanningParameters[] rows =
        [
            Params(Door, PlanningReplenishment.Production, lead: 2),
            Params(Blank, PlanningReplenishment.Production, lead: 1, window: 3),
            Params(Coil2000, PlanningReplenishment.Purchase, lead: 14, nominalLength: 60m, nominalWidth: 2000m, remnantLength: 10m),
            Params(Coil1000, PlanningReplenishment.Purchase, lead: 7, nominalLength: 30m, nominalWidth: 1000m, remnantLength: 10m),
            Params(Coil1250, PlanningReplenishment.Purchase, lead: 10, nominalLength: 24m, nominalWidth: 1250m, remnantLength: 10m),
        ];
        return [.. rows.Select(r => (Command)(change is null ? r : change(r)))];
    }

    /// <summary>G-PLAN's parameters row of <paramref name="item"/>, changed (a new version of its record).</summary>
    public static SetItemPlanningParameters GPlanParameter(string item, Func<SetItemPlanningParameters, SetItemPlanningParameters> change) =>
        change(GPlanParameters().Cast<SetItemPlanningParameters>().Single(p => p.ItemNo == item) with { CommandId = Id() });

    public static SetSourcing Sourcing(string item, Guid vendor, decimal price, string currency, int lead, decimal minimum, decimal multiple, DateOnly? from = null, bool blocked = false) =>
        new(Id(), item, vendor, from ?? Dec(1), price, currency, lead, minimum, multiple, blocked);

    /// <summary>G-SOURCING, from 1 Dec.</summary>
    public static Command[] GSourcing() =>
    [
        Sourcing(Coil1000, V1, 16.50m, "EUR", 7, 30m, 30m),
        Sourcing(Coil1000, V2, 16.20m, Usd, 21, 30m, 30m),
        Sourcing(Coil2000, V1, 33.00m, "EUR", 14, 60m, 60m),
        Sourcing(Coil1250, V2, 20.52m, Usd, 10, 24m, 24m),
    ];

    /// <summary>
    /// G-PLAN on <see cref="BaseKernel"/>: PO-1/GR-1 (1 Dec, K-21 … K-25 with their dimensions), the 2 Dec issues, BL-90
    /// and D-1, D-2, MO-1, MO-2 (and its lot reservation), PO-2, SO-1, the parameters and G-SOURCING; then
    /// <paramref name="more"/>.
    /// </summary>
    public static (InMemoryKernel Kernel, GPlanDocs Docs) GPlan(GPlanOptions? options = null, params Command[] more)
    {
        var o = options ?? new GPlanOptions();
        var k = BaseKernelWith(o.ExtraModules);
        var po1 = No(Run(k, Po(V1, Dec(1), Plant, PoLine(Coil2000, 60m, 32.00m), PoLine(Coil1000, 30m, 16.00m), PoLine(Coil1000, 30m, 16.00m), PoLine(Coil1250, 24m, 20.00m), PoLine(Coil2000, 12m, 32.00m))), "PO");
        Run(k, IssuePo(po1));
        var gr1 = No(
            Run(k, Receive(
                po1,
                Dec(1),
                RcLine(1, 60m, "K-21").WithLotAttributes(Coil(2000m, 60m, 1884m)),
                RcLine(2, 30m, "K-22").WithLotAttributes(Coil(1000m, 30m, 471m)),
                RcLine(3, 30m, "K-23").WithLotAttributes(Coil(1000m, 30m, 471m)),
                RcLine(4, 24m, "K-24").WithLotAttributes(Coil(1250m, 24m, 471m)),
                RcLine(5, 12m, "K-25").WithLotAttributes(Coil(1000m, 12m, 188.4m)))),
            "GR");
        Run(k, StockOut(Dec(2), Plant, ILine(Coil2000, 27m, "K-21"), ILine(Coil1000, 23m, "K-23")));
        Run(k, StockIn(Dec(2), Plant, RLine(Blank, 1m, 49.50m, lot: "BL-90"), new StockReceiptLine(Door, 2m, 81.50m, Serials: ["D-1", "D-2"])));

        var mo1 = OrderNo(Run(k, new CreateProductionOrder(Id(), Door, Plant, Dec(9), 4m, DueDate: Dec(10))));
        if (o.Mo1Released)
        {
            Run(k, Release(mo1, Dec(3)));
        }

        var mo2 = OrderNo(Run(k, CoOrder(Blank, 2m, Dec(8), "B") with { DueDate = Dec(8) }));
        Run(k, Release(mo2, Dec(3)));
        if (o.Mo2LotReservation)
        {
            Run(k, new ReserveProductionMaterial(Id(), mo2, 1, 6m, Lot: "K-22"));
        }

        var po2 = No(Run(k, Po(V1, Dec(3), Plant, PoLine(Coil1000, 30m, 16.50m) with { ExpectedDate = Dec(16) })), "PO");
        if (o.Po2Issued)
        {
            Run(k, IssuePo(po2));
        }

        var so1 = No(Run(k, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(Door, o.So1Quantity, 250.00m)], RequestedDate: o.So1Requested)), "SO");
        Run(k, new ReleaseSalesOrder(Id(), so1));

        foreach (var command in GPlanParameters().Concat(o.Sourcing ? GSourcing() : []).Concat(more))
        {
            Run(k, command);
        }

        return (k, new GPlanDocs(po1, gr1, mo1, mo2, po2, so1));
    }

    // ---- documents -----------------------------------------------------------------------------------------------------

    /// <summary>A released sales order of one line at PLANT (C1); returns its number.</summary>
    public static string ReleasedSale(InMemoryKernel kernel, string item, decimal quantity, DateOnly? requested, DateOnly? orderDate = null, string location = Plant)
    {
        var so = No(Run(kernel, new CreateSalesOrder(Id(), C1, orderDate ?? Dec(3), location, [new SalesOrderLineInput(item, quantity, 100.00m)], RequestedDate: requested)), "SO");
        Run(kernel, new ReleaseSalesOrder(Id(), so));
        return so;
    }

    /// <summary>A released sales order of many lines at PLANT (C1), all requested on <paramref name="requested"/>.</summary>
    public static string ReleasedSaleLines(InMemoryKernel kernel, DateOnly requested, IEnumerable<(string Item, decimal Quantity)> lines)
    {
        var so = No(Run(kernel, new CreateSalesOrder(Id(), C1, Dec(3), Plant, [.. lines.Select(l => new SalesOrderLineInput(l.Item, l.Quantity, 10.00m))], RequestedDate: requested)), "SO");
        Run(kernel, new ReleaseSalesOrder(Id(), so));
        return so;
    }

    // ---- reading the plan ----------------------------------------------------------------------------------------------

    public static ReadScope ScopeOf(InMemoryKernel kernel, DateOnly today, IStateStore? store = null, CompanyId? company = null) =>
        new(TestContexts.Default.Tenant, company ?? TestContexts.Default.Company, store ?? kernel, kernel, kernel.Explainer())
        {
            Committed = kernel,
            Today = today,
        };

    /// <summary>A plan as its wire JSON: the header, the requirement rows and the proposals.</summary>
    public sealed record Plan(JsonObject Header, JsonObject[] Rows, JsonObject[] Proposals)
    {
        public string Basis => Txt(Header, "basis");

        /// <summary>The rows of <paramref name="item"/>, in order, as <see cref="RowText"/>.</summary>
        public string[] RowsOf(string item) => [.. Rows.Where(r => Txt(r, "itemNo") == item).Select(RowText)];

        /// <summary>Every row, in order, as <see cref="RowText"/>.</summary>
        public string[] AllRows => [.. Rows.Select(RowText)];

        /// <summary>Every proposal, in id order, as <see cref="ProposalText"/>.</summary>
        public string[] AllProposals => [.. Proposals.Select(ProposalText)];

        public JsonObject Proposal(string id) => Proposals.SingleOrDefault(p => Txt(p, "id") == id) ?? throw new Xunit.Sdk.XunitException($"No proposal {id}: {string.Join(" | ", AllProposals)}");

        public JsonObject Row(string item, string? document) =>
            Rows.SingleOrDefault(r => Txt(r, "itemNo") == item && (Opt(r, "document") ?? "") == (document ?? ""))
                ?? throw new Xunit.Sdk.XunitException($"No row {item} {document}: {string.Join(" | ", AllRows)}");

        /// <summary>The warnings as "code field {arg=value, …}" (args sorted by name).</summary>
        public string[] Warnings => [.. Arr(Header, "warnings").Select(WarningText)];

        /// <summary>The scope as "ITEM level", in the header's order.</summary>
        public string[] Scope => [.. Arr(Header, "scope").Select(s => $"{Txt(s, "itemNo")} {Num(s, "level")}")];
    }

    /// <summary>
    /// The plan of <paramref name="items"/> (comma-separated) at <paramref name="location"/> on <paramref name="asOf"/>, through
    /// <see cref="PlanningReads.PlanAsync"/>; checks the conservation invariant on every row and proposal.
    /// </summary>
    public static async Task<Plan> PlanAsync(InMemoryKernel kernel, string items, DateOnly? asOf = null, string location = Plant, int? horizonDays = null, DateOnly? today = null, IStateStore? store = null, CompanyId? company = null, bool useToday = false)
    {
        var request = new PlanRequest(location, items.Split(','), useToday ? null : asOf ?? AsOf, horizonDays);
        var result = await PlanningReads.PlanAsync(ScopeOf(kernel, today ?? AsOf, store, company), request, Ct);
        var json = WireJson(result);
        var plan = new Plan(json["header"]!.AsObject(), Arr(json, "requirements"), Arr(json, "proposals"));
        AssertConsistent(plan);
        return plan;
    }

    /// <summary>The plan of <paramref name="request"/> on any read scope (the PostgreSQL kernel's too), checked as <see cref="PlanAsync"/>.</summary>
    public static async Task<Plan> PlanInAsync(ReadScope scope, PlanRequest request)
    {
        var result = await PlanningReads.PlanAsync(scope, request, Ct);
        var json = WireJson(result);
        var plan = new Plan(json["header"]!.AsObject(), Arr(json, "requirements"), Arr(json, "proposals"));
        AssertConsistent(plan);
        return plan;
    }

    /// <summary>The refusal of a plan read.</summary>
    public static async Task<TypedError> PlanRefusedAsync(InMemoryKernel kernel, PlanRequest request, IStateStore? store = null)
    {
        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => PlanningReads.PlanAsync(ScopeOf(kernel, AsOf, store), request, Ct));
        return refused.Error;
    }

    public static JsonObject WireJson(object value) => JsonSerializer.SerializeToNode(value, value.GetType(), RowJson)!.AsObject();

    /// <summary>
    /// The conservation invariant (spec "Invariants"; MRP42): per row, reserved + stock + incoming + proposed + uncovered =
    /// quantity and each source's parts add up to its column; per proposal, quantity = Σ pegging + excess, and the proposed
    /// parts that name it add up to its pegging.
    /// </summary>
    public static void AssertConsistent(Plan plan)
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

            Assert.All(parts, p => Assert.True(Num(p, "quantity") > 0m, $"A part of 0: {text}"));
        }

        foreach (var proposal in plan.Proposals)
        {
            var id = Txt(proposal, "id");
            var pegged = Arr(proposal, "pegging").Sum(p => Num(p, "quantity"));
            Assert.True(Num(proposal, "quantity") == pegged + Num(proposal, "excess"), $"Quantity ≠ served + excess: {ProposalText(proposal)}");
            Assert.True(Num(proposal, "excess") >= 0m, $"Negative excess: {ProposalText(proposal)}");
            var drawn = plan.Rows.SelectMany(r => Arr(r, "coverage")).Where(p => Txt(p, "source") == "proposed" && Opt(p, "proposalId") == id).Sum(p => Num(p, "quantity"));
            Assert.True(drawn == pegged, $"{id}: the rows draw {N(drawn)} but its pegging is {N(pegged)}.");
        }
    }

    // ---- the two queries -------------------------------------------------------------------------------------------------

    public static QueryDefinition QueryOf(InMemoryKernel kernel, string name) =>
        kernel.Catalog.Queries.SingleOrDefault(q => q.Name == name)
            ?? throw new Xunit.Sdk.XunitException($"The Planning module must register the query '{name}'.");

    public static Dictionary<string, string> Filters(string items, DateOnly? asOf = null, string location = Plant, int? horizonDays = null)
    {
        var filters = new Dictionary<string, string>(StringComparer.Ordinal) { ["itemNo"] = items, ["locationCode"] = location };
        if (asOf is { } a)
        {
            filters["asOf"] = Iso(a);
        }

        if (horizonDays is { } h)
        {
            filters["horizonDays"] = h.ToString(CultureInfo.InvariantCulture);
        }

        return filters;
    }

    public static Task<QueryPage> PageAsync(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string> filters, string? after = null, int limit = 100, DateOnly? today = null, IStateStore? store = null, CompanyId? company = null) =>
        QueryOf(kernel, query).Read(ScopeOf(kernel, today ?? AsOf, store, company), new QueryRequest(filters, after, limit), Ct);

    /// <summary>Every row of a plan query through its cursors, as wire JSON, with the cursors.</summary>
    public static async Task<(List<JsonObject> Rows, List<string> Cursors)> QueryAllAsync(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string> filters, int limit = 100, DateOnly? today = null)
    {
        var rows = new List<JsonObject>();
        var cursors = new List<string>();
        string? after = null;
        for (var guard = 0; guard < 10_000; guard++)
        {
            var page = await PageAsync(kernel, query, filters, after, limit, today);
            Assert.True(page.Rows.Count <= limit, $"{query}: a page of {limit} has {page.Rows.Count} rows.");
            rows.AddRange(page.Rows.Select(WireJson));
            if (page.Next is null)
            {
                return (rows, cursors);
            }

            Assert.True(page.Rows.Count == limit, $"{query}: a page of {page.Rows.Count} < {limit} rows has a cursor.");
            cursors.Add(page.Next);
            after = page.Next;
        }

        throw new Xunit.Sdk.XunitException(query + " did not end.");
    }

    public static async Task<TypedError> QueryRefusedAsync(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string> filters, string? after = null, IStateStore? store = null)
    {
        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => PageAsync(kernel, query, filters, after, store: store));
        return refused.Error;
    }

    // ---- texts --------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// A requirement row as "ITEM kind DOCUMENT yyyy-MM-dd QTY[ past-due]: parts => status", the parts as
    /// "reserved LOT q", "stock LOT q", "incoming ORDER/LINE yyyy-MM-dd q[ late]", "proposed P-n q[ late]" and "uncovered q",
    /// in the order taken. Consecutive stock (or reserved) parts of serials are shown as one part with the serials joined by
    /// '+' (whether a part names one serial or several is not the spec's concern). Consecutive parts from the same proposal
    /// (its excess, then the quantity that joined it) are shown as one part (the spec's rows give one quantity per proposal).
    /// </summary>
    public static string RowText(JsonObject row)
    {
        var parts = new List<string>();
        (string Source, List<string> Serials, decimal Quantity)? run = null;
        (string? Id, string Late, decimal Quantity, int Index)? proposedRun = null;
        void Flush()
        {
            if (run is { } r)
            {
                parts.Add($"{r.Source} {string.Join('+', r.Serials)} {N(r.Quantity)}");
                run = null;
            }
        }

        foreach (var p in Arr(row, "coverage"))
        {
            var source = Txt(p, "source");
            var q = Num(p, "quantity");
            var late = Bool(p, "late") ? " late" : "";
            var serials = p["serials"] is JsonArray s && s.Count > 0 ? s.Select(x => x!.GetValue<string>()).ToList() : null;
            if (serials is not null && source is "stock" or "reserved")
            {
                if (run is { } r && r.Source == source)
                {
                    run = (source, [.. r.Serials, .. serials], r.Quantity + q);
                }
                else
                {
                    Flush();
                    run = (source, serials, q);
                }

                continue;
            }

            Flush();
            if (source == "proposed" && proposedRun is { } pr && pr.Id == Opt(p, "proposalId") && pr.Late == late && pr.Index == parts.Count - 1)
            {
                proposedRun = pr with { Quantity = pr.Quantity + q };
                parts[pr.Index] = $"proposed {pr.Id} {N(pr.Quantity + q)}{late}";
                continue;
            }

            if (source == "proposed")
            {
                proposedRun = (Opt(p, "proposalId"), late, q, parts.Count);
            }

            parts.Add(source switch
            {
                "reserved" or "stock" => $"{source} {Opt(p, "lot")} {N(q)}",
                "incoming" => $"incoming {Opt(p, "orderNo")}/{NumOpt(p, "lineNo")} {Opt(p, "date")} {N(q)}{late}",
                "proposed" => $"proposed {Opt(p, "proposalId")} {N(q)}{late}",
                _ => $"{source}? {N(q)}",
            });
        }

        Flush();
        if (Num(row, "uncovered") > 0m)
        {
            parts.Add($"uncovered {N(Num(row, "uncovered"))}");
        }

        var document = Opt(row, "document") is { Length: > 0 } d ? d : "-";
        var pastDue = Bool(row, "pastDue") ? " past-due" : "";
        return $"{Txt(row, "itemNo")} {Txt(row, "kind")} {document} {Txt(row, "date")} {N(Num(row, "quantity"))}{pastDue}: {string.Join(", ", parts)} => {Txt(row, "status")}";
    }

    /// <summary>
    /// A proposal as "P-n production ITEM ALT q=Q[ batches=B] excess=X start yyyy-MM-dd due yyyy-MM-dd[ late] for [DOC q, …]"
    /// or "P-n purchase ITEM VENDOR PRICE CURRENCY q=Q excess=X order yyyy-MM-dd due yyyy-MM-dd[ late] for [DOC q, …]" (a
    /// purchase without a vendor: "no-vendor -").
    /// </summary>
    public static string ProposalText(JsonObject p)
    {
        var late = Bool(p, "late") ? " late" : "";
        var pegging = string.Join(", ", Arr(p, "pegging").Select(g => $"{(Opt(g, "document") is { Length: > 0 } d ? d : "safety-stock")} {N(Num(g, "quantity"))}"));
        if (Txt(p, "kind") == "production")
        {
            var batches = NumOpt(p, "batches") is { } b ? $" batches={N(b)}" : "";
            return $"{Txt(p, "id")} production {Txt(p, "itemNo")} {Opt(p, "alternative")} q={N(Num(p, "quantity"))}{batches} excess={N(Num(p, "excess"))} start {Opt(p, "startDate")} due {Txt(p, "dueDate")}{late} for [{pegging}]";
        }

        var vendor = Opt(p, "vendorName") is { Length: > 0 } name
            ? $"{name} {N(NumOpt(p, "unitPrice") ?? 0m)} {Opt(p, "currency")}"
            : "no-vendor -";
        return $"{Txt(p, "id")} purchase {Txt(p, "itemNo")} {vendor} q={N(Num(p, "quantity"))} excess={N(Num(p, "excess"))} order {Opt(p, "orderDate")} due {Txt(p, "dueDate")}{late} for [{pegging}]";
    }

    /// <summary>A warning as "code field {name=value, …}", args by name.</summary>
    public static string WarningText(JsonObject w)
    {
        var args = w["args"] is JsonObject a ? string.Join(", ", a.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value!.GetValue<string>()}")) : "";
        return $"{Txt(w, "code")} {Opt(w, "field")} {{{args}}}";
    }

    /// <summary>A typed error as "code field {name=value, …}".</summary>
    public static string ErrorText(TypedError e) =>
        $"{e.Code} {e.Field} {{{string.Join(", ", (e.Args ?? new Dictionary<string, string>()).OrderBy(x => x.Key, StringComparer.Ordinal).Select(x => $"{x.Key}={x.Value}"))}}}";

    // ---- wire values ---------------------------------------------------------------------------------------------------------

    public static string Txt(JsonObject row, string member) =>
        row[member] is JsonValue v && v.TryGetValue<string>(out var s) ? s : throw new Xunit.Sdk.XunitException($"No text member '{member}': {row.ToJsonString()}");

    public static string? Opt(JsonObject row, string member) =>
        row.TryGetPropertyValue(member, out var node)
            ? node is null ? null : node is JsonValue v && v.TryGetValue<string>(out var s) ? s : node.ToJsonString()
            : null;

    public static decimal Num(JsonObject row, string member) =>
        row[member] is JsonValue v ? v.GetValue<decimal>() : throw new Xunit.Sdk.XunitException($"No number '{member}': {row.ToJsonString()}");

    public static decimal? NumOpt(JsonObject row, string member) =>
        row.TryGetPropertyValue(member, out var node) && node is JsonValue v ? v.GetValue<decimal>() : null;

    public static bool Bool(JsonObject row, string member) =>
        row[member] is JsonValue v && v.GetValue<bool>();

    public static JsonObject[] Arr(JsonObject row, string member) =>
        row[member] is JsonArray a ? [.. a.Select(n => n!.AsObject())] : [];
}
