using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Planning;

/// <summary>A lot (or serial, or the untracked stock) of an item at the location: on hand, summed over bins.</summary>
internal sealed record LotSupply(string? Lot, string? Serial, DateOnly? Expiry, decimal Quantity)
{
    /// <summary>The lot or the serial; null for untracked stock.</summary>
    public string? Key => Lot ?? Serial;
}

/// <summary>A firm demand line: a production component line or a released sales order line.</summary>
internal sealed record FirmDemand(RequirementKind Kind, string OrderNo, int LineNo, DateOnly Date, decimal Quantity)
{
    /// <summary>P3: a draft production order's planned lots of this component line (MRP75), in their order.</summary>
    public IReadOnlyList<(string Lot, decimal Quantity)> PlannedLots { get; init; } = [];
}

/// <summary>A scheduled receipt: an open purchase item line or an open production output line.</summary>
internal sealed record ReceiptSupply(string OrderNo, int LineNo, DateOnly Date, decimal Quantity)
{
    /// <summary>A purchase line's currency (P2: the cost of an incoming virtual coil); null for a production output.</summary>
    public string? Currency { get; init; }

    /// <summary>A purchase line's unit price in <see cref="Currency"/>; null for a production output.</summary>
    public decimal? UnitPrice { get; init; }
}

/// <summary>
/// C1 (#610): a draft order (production) or draft order line (purchase) an acceptance created that the plan may change:
/// what planning.md C1-4 checks on the order alone. The chosen vendor and currency of a purchase are checked by the planner.
/// </summary>
/// <param name="OrderNo">The order.</param>
/// <param name="LineNo">The purchase order line; null for production.</param>
/// <param name="OrderVersion">The version read: the production order's stream version, or <c>PurchaseOrderState.Version</c>.</param>
/// <param name="StartOrOrderDate">The production start, or the purchase order date.</param>
/// <param name="DueDate">The production due date (else its start), or the line's expected date (else the order's, else its order date).</param>
/// <param name="Quantity">The order's (line's) quantity.</param>
internal sealed record DraftSupply(string OrderNo, int? LineNo, long OrderVersion, DateOnly StartOrOrderDate, DateOnly DueDate, decimal Quantity)
{
    /// <summary>Production: the order's BOM alternative.</summary>
    public string? Alternative { get; init; }

    /// <summary>Production: the order's own BOM version (its lines are unedited, so a change rescales exactly them).</summary>
    public BomVersionState? Version { get; init; }

    /// <summary>Purchase: the order's vendor.</summary>
    public Guid? VendorId { get; init; }

    /// <summary>Purchase: the order's currency.</summary>
    public string? Currency { get; init; }

    /// <summary>Purchase: the line's unit price.</summary>
    public decimal? UnitPrice { get; init; }
}

/// <summary>A lot's measured width and received length (P2, from its <c>stock-lot</c> record).</summary>
internal sealed record LotDimensions(decimal? Width, decimal? Length);

/// <summary>A sourcing of an item with its vendor.</summary>
internal sealed record SourcingInput(Guid VendorId, string VendorName, bool VendorBlocked, IReadOnlyList<SourcingVersion> Versions);

/// <summary>Everything the planner knows of one scope item.</summary>
internal sealed record ItemInput(
    string ItemNo,
    int Level,
    ItemState? Item,
    ItemPlanningParametersState? Parameters,
    PlanningReplenishment Replenishment,
    string Alternative,
    BomState? Bom,
    IReadOnlyList<LotSupply> Lots,
    IReadOnlyList<StockReservationEntry> Reservations,
    IReadOnlyList<FirmDemand> Demands,
    IReadOnlyList<ReceiptSupply> Receipts,
    IReadOnlyList<SourcingInput> Sourcings)
{
    /// <summary>P2: true for a cut item (an unblocked pattern, planned by production).</summary>
    public bool IsCut { get; init; }

    /// <summary>P2: the item's unblocked cut patterns, by alternative (ordinal).</summary>
    public IReadOnlyList<CutPatternState> Patterns { get; init; } = [];

    /// <summary>P2: the BOM of each alternative a cut item's patterns name.</summary>
    public IReadOnlyDictionary<string, BomState> Boms { get; init; } = new Dictionary<string, BomState>(StringComparer.Ordinal);

    /// <summary>P2: a cut item's routing (the run cost of a batch).</summary>
    public RoutingState? Routing { get; init; }

    /// <summary>P2: the item's stock stream at the location (the material cost of its lots).</summary>
    public StockState? Stock { get; init; }

    /// <summary>P2: the width and received length of each lot of a material item, by lot.</summary>
    public IReadOnlyDictionary<string, LotDimensions> LotDimensions { get; init; } = new Dictionary<string, LotDimensions>(StringComparer.Ordinal);

    /// <summary>C1: the draft orders (lines) of the item an acceptance created that qualify on their own (C1-4), in no order.</summary>
    public IReadOnlyList<DraftSupply> Drafts { get; init; } = [];
}

/// <summary>The planner's input: the read's parameters, the scope in planning order, the read's warnings and its basis.</summary>
internal sealed record PlanInput(
    CompanyId Company,
    string LocationCode,
    IReadOnlyList<string> ItemNos,
    DateOnly AsOf,
    int HorizonDays,
    DateOnly HorizonEnd,
    IReadOnlyList<ItemInput> Items,
    IReadOnlyList<TypedError> Warnings,
    string Basis,
    string? BaseCurrency,
    IReadOnlyDictionary<string, CurrencyState> Currencies,
    CompanyState? CompanyRecord)
{
    /// <summary>P2: the work centers of the cut items' routings, by code.</summary>
    public IReadOnlyDictionary<string, WorkCenterState> WorkCenters { get; init; } = new Dictionary<string, WorkCenterState>(StringComparer.Ordinal);

    /// <summary>The loader's reads, <c>category/key@version</c>, ordinal: what <see cref="Basis"/> hashes.</summary>
    public IReadOnlyList<string> Reads { get; init; } = [];
}

/// <summary>
/// Reads what a plan needs over committed state, O(scope) (decision 14): the location, the scope items (found by following
/// the default BOM alternative's inputs), their parameters, lots, reservations, open lines, sourcing, vendors and
/// currencies, and the where-used entries of the partial-scope check. Refuses as docs/specs/planning.md "The scope" says.
/// Every state read is part of the basis.
/// </summary>
internal sealed class PlanLoader
{
    /// <summary>
    /// The planner's version: part of every basis, so changing it changes every basis. Rule changes that leave every
    /// existing plan alone keep it; #600 (both minimums, planning.md decision 23) changes a few plans and kept it on purpose.
    /// </summary>
    public const string PlannerVersion = "planning-p3";

    public const int MaxItems = 20;
    public const int MaxScope = 200;
    public const int MaxItemRows = 2000;
    public const int MaxRows = 20000;
    public const int DefaultHorizon = 90;
    public const int MaxHorizon = 366;
    private const int WhereUsedParents = 6;
    private const int UsedByShown = 5;
    private const int Page = 200;

    private readonly ReadScope scope;
    private readonly string company;
    private readonly SortedSet<string> reads = new(StringComparer.Ordinal);
    private readonly CancellationToken ct;
    private bool? joinBound;

    private PlanLoader(ReadScope scope, CancellationToken ct)
    {
        this.scope = scope;
        this.ct = ct;
        company = ListKeys.Company(scope.Company);
    }

    /// <summary>Checks the request, then reads the plan's input.</summary>
    public static async Task<PlanInput> LoadAsync(ReadScope scope, PlanRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        var items = (request.ItemNos ?? []).Select(i => i?.Trim() ?? "").Where(i => i.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        if (items.Length == 0)
        {
            throw Refused(PlanRefusals.Required("itemNo"));
        }

        if (string.IsNullOrWhiteSpace(request.LocationCode))
        {
            throw Refused(PlanRefusals.Required("locationCode"));
        }

        if (items.Length > MaxItems)
        {
            throw Refused(new TypedError(
                "query.parameter-invalid",
                $"Plan at most {MaxItems} items at once.",
                "itemNo",
                "plan-items-max",
                args: ErrorArgs.Of(("max", MaxItems.ToString(CultureInfo.InvariantCulture)))));
        }

        var horizon = request.HorizonDays ?? DefaultHorizon;
        if (horizon < 1 || horizon > MaxHorizon)
        {
            throw Refused(new TypedError(
                "query.parameter-invalid",
                $"horizonDays is 1 to {MaxHorizon}.",
                "horizonDays",
                "plan-horizon-range",
                args: ErrorArgs.Of(("min", "1"), ("max", MaxHorizon.ToString(CultureInfo.InvariantCulture)))));
        }

        var asOf = request.AsOf ?? scope.Today;
        var loader = new PlanLoader(scope, ct);
        return await loader.LoadAsync(request.LocationCode.Trim(), items, asOf, horizon).ConfigureAwait(false);
    }

    private static QueryRefusedException Refused(TypedError error) => new(error);

    private async Task<PlanInput> LoadAsync(string location, string[] tops, DateOnly asOf, int horizon)
    {
        var horizonEnd = asOf.AddDays(horizon);
        if (!PlanningHandlers.IsCode(location) || await GetAsync<LocationState>(InventoryStreams.Location(scope.Company, location)).ConfigureAwait(false) is null)
        {
            throw Refused(new TypedError(
                InventoryErrors.LocationNotFound,
                $"There is no location '{location}'.",
                "locationCode",
                "location-exists",
                new SuggestedCommand("location.list", "Pick an existing location."),
                ErrorArgs.Of(("location", location))));
        }

        // The top items, then the scope: every item reachable down the default alternative's certified versions that
        // overlap asOf … horizon end, from items planned by production.
        var nodes = new Dictionary<string, Node>(StringComparer.Ordinal);
        foreach (var top in tops)
        {
            var item = PlanningHandlers.IsCode(top) ? await GetAsync<ItemState>(InventoryStreams.Item(scope.Company, top)).ConfigureAwait(false) : null;
            if (item is null)
            {
                throw Refused(new TypedError(
                    InventoryErrors.ItemNotFound,
                    $"There is no item '{top}'.",
                    "itemNo",
                    "item-exists",
                    new SuggestedCommand("item.list", "Pick an existing item."),
                    ErrorArgs.Of(("item", top))));
            }

            nodes[top] = new Node(top, item);
        }

        var queue = new Queue<string>(tops);
        while (queue.Count > 0)
        {
            var node = nodes[queue.Dequeue()];
            await DescribeAsync(node, location, asOf, horizonEnd).ConfigureAwait(false);
            foreach (var child in node.Children)
            {
                if (nodes.ContainsKey(child))
                {
                    continue;
                }

                var item = PlanningHandlers.IsCode(child) ? await GetAsync<ItemState>(InventoryStreams.Item(scope.Company, child)).ConfigureAwait(false) : null;
                nodes[child] = new Node(child, item);
                if (nodes.Count > MaxScope)
                {
                    throw Refused(TooLarge(
                        $"The plan's scope has more than {MaxScope} items.",
                        ("items", nodes.Count.ToString(CultureInfo.InvariantCulture)),
                        ("max", MaxScope.ToString(CultureInfo.InvariantCulture))));
                }

                queue.Enqueue(child);
            }
        }

        if (Cycle(nodes) is { } cycle)
        {
            throw Refused(new TypedError(
                PlanningErrors.CycleInScope,
                $"The items {string.Join(", ", cycle)} use each other in their bills of materials.",
                "itemNo",
                "no-cycle-in-scope",
                new SuggestedCommand(PlanningHandlers.Name<SaveBomVersion>(), "Save a BOM version that breaks the loop, or plan another item."),
                ErrorArgs.Of(("items", string.Join(',', cycle)))));
        }

        var levels = Levels(nodes, tops);

        // The planning order (Netting, phase 2): by level; within a level the cut items first, by their longest piece
        // length descending, then item number; then the other items by item number.
        var order = nodes.Values
            .OrderBy(n => levels[n.ItemNo])
            .ThenBy(n => n.IsCut ? 0 : 1)
            .ThenByDescending(n => n.IsCut ? n.Patterns.Where(p => !p.Blocked).Max(p => p.PieceLength) : 0m)
            .ThenBy(n => n.ItemNo, StringComparer.Ordinal)
            .ToArray();

        // The material items: the inputs of the cut items' unblocked patterns (their lots' dimensions and sourcing are read).
        var materials = new HashSet<string>(
            nodes.Values.Where(n => n.IsCut).SelectMany(n => n.Patterns.Where(p => !p.Blocked)).Select(p => p.InputItemNo),
            StringComparer.Ordinal);

        // The rows of each item: lots, reservations and open lines at the location (2,000 per item, 20,000 in all).
        var inputs = new List<ItemInput>();
        var total = 0;
        foreach (var node in order)
        {
            var (input, rows) = await ItemAsync(node, levels[node.ItemNo], location, asOf, horizonEnd, materials.Contains(node.ItemNo)).ConfigureAwait(false);
            if (rows > MaxItemRows)
            {
                throw Refused(TooLarge(
                    $"{node.ItemNo} has more than {MaxItemRows} open lines, lots and reservations at {location}.",
                    ("item", node.ItemNo),
                    ("rows", rows.ToString(CultureInfo.InvariantCulture)),
                    ("max", MaxItemRows.ToString(CultureInfo.InvariantCulture))));
            }

            total += rows;
            inputs.Add(input);
        }

        if (total > MaxRows)
        {
            throw Refused(TooLarge(
                $"The plan's scope has more than {MaxRows} open lines, lots and reservations.",
                ("rows", total.ToString(CultureInfo.InvariantCulture)),
                ("max", MaxRows.ToString(CultureInfo.InvariantCulture))));
        }

        // Partial scope: at most 6 parents outside the scope per item.
        var scopeItems = new HashSet<string>(nodes.Keys, StringComparer.Ordinal);
        var warnings = new List<TypedError>();
        foreach (var node in order)
        {
            if (await PartialScopeAsync(node.ItemNo, scopeItems).ConfigureAwait(false) is { } warning)
            {
                warnings.Add(warning);
            }
        }

        // Currencies of the sourcing and (P2) of the material's open purchase lines (their rate rows are part of the basis).
        var currencies = new Dictionary<string, CurrencyState>(StringComparer.Ordinal);
        var codes = inputs.SelectMany(i => i.Sourcings).SelectMany(s => s.Versions).Select(v => v.Currency)
            .Concat(inputs.Where(i => materials.Contains(i.ItemNo)).SelectMany(i => i.Receipts).Select(r => r.Currency).OfType<string>());
        foreach (var code in codes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (PlanningHandlers.IsCode(code) && await GetAsync<CurrencyState>(FinanceStreams.Currency(scope.Company, code)).ConfigureAwait(false) is { } currency)
            {
                currencies[code] = currency;
            }
        }

        // The company (its base currency) whenever there is a sourcing: the rate lookup reads only these loaded states.
        var company = inputs.Any(i => i.Sourcings.Count > 0 || i.IsCut) ? await GetAsync<CompanyState>(FinanceStreams.Company(scope.Company)).ConfigureAwait(false) : null;

        // P2: the work centers of the cut items' routings.
        var workCenters = new Dictionary<string, WorkCenterState>(StringComparer.Ordinal);
        foreach (var code in inputs.Where(i => i.IsCut).SelectMany(i => i.Routing?.Versions ?? []).SelectMany(v => v.Operations).Select(o => o.WorkCenterCode)
                     .Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (await GetAsync<WorkCenterState>(ManufacturingStreams.WorkCenter(scope.Company, code)).ConfigureAwait(false) is { } center)
            {
                workCenters[code] = center;
            }
        }

        var basis = Basis(location, tops, asOf, horizon, reads);
        return new PlanInput(scope.Company, location, tops, asOf, horizon, horizonEnd, inputs, warnings, basis, company?.BaseCurrency, currencies, company)
        {
            WorkCenters = workCenters,
            Reads = [.. reads],
        };
    }

    private static TypedError TooLarge(string message, params (string Key, string? Value)[] args) => new(
        PlanningErrors.ScopeTooLarge,
        message,
        "itemNo",
        "plan-scope-bound",
        new SuggestedCommand(PlanningReadNames.Requirements, "Read the plan for fewer items."),
        ErrorArgs.Of(args));

    /// <summary>
    /// The basis of <paramref name="input"/> with <paramref name="more"/> reads (the rule session's: bindings and the
    /// streams the bound providers read; decision 7): the loader's and these together, sorted ordinal. With none, the
    /// loader's basis.
    /// </summary>
    internal static string BasisOf(PlanInput input, IEnumerable<string> more) =>
        Basis(input.LocationCode, input.ItemNos, input.AsOf, input.HorizonDays, new SortedSet<string>(input.Reads.Concat(more), StringComparer.Ordinal));

    private static string Basis(string location, IEnumerable<string> tops, DateOnly asOf, int horizon, IEnumerable<string> reads)
    {
        var text = new StringBuilder()
            .Append("location=").Append(location).Append('\n')
            .Append("items=").Append(string.Join(',', tops.Order(StringComparer.Ordinal))).Append('\n')
            .Append("asOf=").Append(PlanningHandlers.Day(asOf)).Append('\n')
            .Append("horizonDays=").Append(horizon.ToString(CultureInfo.InvariantCulture)).Append('\n')
            .Append("planner=").Append(PlannerVersion).Append('\n');
        foreach (var read in reads)
        {
            text.Append(read).Append('\n');
        }

        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private void Record(StateRow row) =>
        reads.Add(row.Stream.Category + "/" + row.Stream.Key + "@" + row.Version.ToString(CultureInfo.InvariantCulture));

    private async Task<T?> GetAsync<T>(StreamId stream)
        where T : class
    {
        var row = await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false);
        if (row is null)
        {
            return null;
        }

        Record(row);
        return row.State as T;
    }

    /// <summary>Reads a list index partition in key order, at most <paramref name="max"/> rows (all with null).</summary>
    private async Task<List<ListIndexRow>> IndexAsync(string index, string partition, string? prefix, int? max, Func<ListIndexRow, bool>? counts = null)
    {
        var rows = new List<ListIndexRow>();
        var counted = 0;
        ListIndexCursor? after = null;
        while (max is null || counted < max)
        {
            var want = max is { } m && counts is null ? Math.Min(Page, m - counted) : Page;
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(index, partition, want) { After = after, Prefix = prefix }, ct).ConfigureAwait(false);
            foreach (var row in page)
            {
                Record(row.Row);
                rows.Add(row);
                if (counts is null || counts(row))
                {
                    counted++;
                }

                if (max is { } limit && counted >= limit)
                {
                    break;
                }
            }

            if (page.Count < want)
            {
                break;
            }

            after = page[^1].Cursor;
        }

        return rows;
    }

    /// <summary>Reads an item's parameters and, when it is planned by production (or may be by default), its BOM; sets its children.</summary>
    private async Task DescribeAsync(Node node, string location, DateOnly asOf, DateOnly horizonEnd)
    {
        node.Parameters = await GetAsync<ItemPlanningParametersState>(PlanningStreams.Item(scope.Company, node.ItemNo, location)).ConfigureAwait(false);
        node.Alternative = node.Item?.DefaultBomAlternative ?? "1";
        var replenishment = node.Parameters?.Replenishment;
        if (replenishment is null or PlanningReplenishment.Production && node.Item is not null)
        {
            node.Bom = await GetAsync<BomState>(ManufacturingStreams.Bom(scope.Company, node.ItemNo, node.Alternative)).ConfigureAwait(false);
        }

        node.Replenishment = replenishment
            ?? (node.Bom?.Versions.Any(v => v.Status == VersionStatus.Certified) == true ? PlanningReplenishment.Production : PlanningReplenishment.Purchase);
        if (node.Replenishment != PlanningReplenishment.Production)
        {
            return;
        }

        // P2: the item's cut patterns. With one that is not blocked it is a cut item, and the scope follows the inputs of
        // every BOM alternative of the item (erratum PE31 (b): a blocked pattern adds no edge, a BOM input does).
        node.Patterns = await ListAsync<CutPatternState>(PlanningStreams.CutPatternCategory, PlanningStreams.CutPatternPrefix(scope.Company, node.ItemNo)).ConfigureAwait(false);
        node.Patterns = [.. node.Patterns.Where(p => p.ItemNo == node.ItemNo).OrderBy(p => p.Alternative, StringComparer.Ordinal)];
        IEnumerable<BomState> boms = node.Bom is null ? [] : [node.Bom];
        if (node.Patterns.Any(p => !p.Blocked))
        {
            node.IsCut = true;
            var all = await ListAsync<BomState>(ManufacturingStreams.BomCategory, ManufacturingStreams.BomAlternativesPrefix(scope.Company, node.ItemNo)).ConfigureAwait(false);
            node.Boms = all.Where(b => b.ItemNo == node.ItemNo).ToDictionary(b => b.Alternative, StringComparer.Ordinal);
            boms = node.Boms.Values;
            node.Routing = await GetAsync<RoutingState>(ManufacturingStreams.Routing(scope.Company, node.ItemNo)).ConfigureAwait(false);
        }

        node.Children = [.. boms.SelectMany(b => Overlapping(b, asOf, horizonEnd))
            .SelectMany(v => v.Lines)
            .Select(l => l.ComponentItemNo)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)];
    }

    /// <summary>Every state of <paramref name="category"/> whose key starts with <paramref name="prefix"/>, in key order (each read is part of the basis).</summary>
    private async Task<List<T>> ListAsync<T>(string category, string prefix)
        where T : class
    {
        var states = new List<T>();
        string? after = null;
        while (true)
        {
            var page = await scope.State.ListStatesAsync(scope.Tenant, category, prefix, after, Page, ct).ConfigureAwait(false);
            foreach (var row in page)
            {
                Record(row);
                if (row.State is T state)
                {
                    states.Add(state);
                }
            }

            if (page.Count < Page)
            {
                return states;
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>The certified, not closed versions whose validity overlaps <paramref name="asOf"/> … <paramref name="end"/>.</summary>
    internal static IEnumerable<BomVersionState> Overlapping(BomState bom, DateOnly asOf, DateOnly end)
    {
        var certified = bom.Versions.Where(v => v.Status == VersionStatus.Certified).OrderBy(v => v.ValidFrom).ToArray();
        for (var i = 0; i < certified.Length; i++)
        {
            var next = i + 1 < certified.Length ? certified[i + 1].ValidFrom : (DateOnly?)null;
            if (certified[i].ValidFrom <= end && (next is null || next > asOf))
            {
                yield return certified[i];
            }
        }
    }

    /// <summary>The version of <paramref name="bom"/> valid on <paramref name="date"/>: certified, not closed, the latest valid-from on or before it.</summary>
    internal static BomVersionState? ValidOn(BomState? bom, DateOnly date) =>
        bom?.Versions.Where(v => v.Status == VersionStatus.Certified && v.ValidFrom <= date).OrderByDescending(v => v.ValidFrom).FirstOrDefault();

    private async Task<(ItemInput Input, int Rows)> ItemAsync(Node node, int level, string location, DateOnly asOf, DateOnly horizonEnd, bool material)
    {
        var budget = MaxItemRows + 1;
        var rows = 0;

        // Lots on hand at the location (summed over bins).
        var onHand = await IndexAsync(
            "inventory.on-hand",
            ListKeys.Filter(company, "item", node.ItemNo),
            ListKeys.Join(node.ItemNo, location) + ListKeys.Separator,
            budget).ConfigureAwait(false);
        rows += onHand.Count;
        var lots = onHand
            .Select(r => (StockOnHandState)r.Row.State)
            .Where(s => s.LocationCode == location && s.Quantity > 0m)
            .GroupBy(s => (s.Lot, s.Serial))
            .Select(g => new LotSupply(g.Key.Lot, g.Key.Serial, g.Select(s => s.LotExpiry).FirstOrDefault(e => e is not null), g.Sum(s => s.Quantity)))
            .OrderBy(l => l.Expiry is null ? 1 : 0)
            .ThenBy(l => l.Expiry)
            .ThenBy(l => l.Key ?? "", StringComparer.Ordinal)
            .ThenBy(l => l.Serial, StringComparer.Ordinal)
            .ToArray();

        var stock = await GetAsync<StockState>(InventoryStreams.Stock(scope.Company, node.ItemNo, location)).ConfigureAwait(false);
        var reservations = stock?.Reservations ?? [];
        rows += reservations.Count;

        var demands = new List<FirmDemand>();
        var receipts = new List<ReceiptSupply>();
        var purchaseDrafts = new List<(PurchaseOrderState Order, PurchaseOrderLine Line)>();
        var productionDrafts = new List<(ProductionOrderState Order, long Version)>();

        // C1E3: acceptance drafts are looked for only when the item opts in or the draft-order rule is bound to a provider;
        // otherwise the plan and its basis are exactly as before C1.
        var joins = node.Parameters?.JoinDraftOrders == true || await JoinBoundAsync().ConfigureAwait(false);

        // Released sales lines of the item at the location.
        if (rows < budget)
        {
            var sales = await IndexAsync(OrderStreams.SalesOpenItemLineIndex, OrderStreams.OpenItemLinePartition(company, node.ItemNo, location), null, budget - rows).ConfigureAwait(false);
            foreach (var row in sales)
            {
                rows++;
                var order = (SalesOrderState)row.Row.State;
                var lineNo = LineOf(row.SortKey);
                var line = order.Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);
                if (line is null || order.Status != SalesOrderStatus.Released)
                {
                    continue;
                }

                var outstanding = order.Outstanding(line);
                if (outstanding > 0m)
                {
                    demands.Add(new FirmDemand(RequirementKind.SalesLine, order.No, lineNo, order.RequestedDate ?? order.OrderDate, outstanding));
                }
            }
        }

        // Open purchase item lines at the location.
        if (rows < budget)
        {
            var purchases = await IndexAsync(OrderStreams.OpenItemLineIndex, OrderStreams.OpenItemLinePartition(company, node.ItemNo, location), null, budget - rows).ConfigureAwait(false);
            foreach (var row in purchases)
            {
                rows++;
                var order = (PurchaseOrderState)row.Row.State;
                var lineNo = LineOf(row.SortKey);
                var line = order.Lines.FirstOrDefault(l => l.Line.LineNo == lineNo);
                if (line is null || order.Status is not (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Issued))
                {
                    continue;
                }

                var outstanding = order.Outstanding(line);
                if (outstanding > 0m)
                {
                    receipts.Add(new ReceiptSupply(order.No, lineNo, line.Line.ExpectedDate ?? order.ExpectedDate ?? order.OrderDate, outstanding)
                    {
                        Currency = order.Currency,
                        UnitPrice = line.Line.UnitPrice,
                    });
                }

                // C1-4: a draft's item line of the item at the location, for a purchased item.
                if (joins
                    && node.Replenishment == PlanningReplenishment.Purchase
                    && order.Status == PurchaseOrderStatus.Draft
                    && line.Line.Kind == PurchaseOrderLineKind.Item
                    && line.Line.ItemNo == node.ItemNo
                    && line.Line.LocationCode == location
                    && line.Line.Quantity > 0m)
                {
                    purchaseDrafts.Add((order, line.Line));
                }
            }
        }

        // Open production component lines (demand) and output lines (receipts) at the location.
        if (rows < budget)
        {
            var components = await IndexAsync(ProductionStreams.OpenComponentIndex, ProductionStreams.OpenLinePartition(company, node.ItemNo, location), null, budget - rows).ConfigureAwait(false);
            foreach (var row in components)
            {
                rows++;
                var order = (ProductionOrderState)row.Row.State;
                var lineNo = LineOf(row.SortKey);
                var line = order.Components.FirstOrDefault(c => c.LineNo == lineNo);
                var open = line is null ? 0m : line.ExpectedQuantity - line.ConsumedQuantity;
                if (open > 0m && order.Status is ProductionOrderStatus.Draft or ProductionOrderStatus.Released)
                {
                    demands.Add(new FirmDemand(RequirementKind.ProductionComponent, order.No, lineNo, order.StartDate, open)
                    {
                        PlannedLots = order.Status == ProductionOrderStatus.Draft
                            ? [.. order.PlannedLots.Where(l => l.ComponentLineNo == lineNo).Select(l => (l.Lot, l.Quantity))]
                            : [],
                    });
                }
            }
        }

        if (rows < budget)
        {
            var outputs = await IndexAsync(ProductionStreams.OpenOutputIndex, ProductionStreams.OpenLinePartition(company, node.ItemNo, location), null, budget - rows).ConfigureAwait(false);
            foreach (var row in outputs)
            {
                rows++;
                var order = (ProductionOrderState)row.Row.State;
                var lineNo = LineOf(row.SortKey);
                var line = order.Outputs.FirstOrDefault(o => o.LineNo == lineNo);
                var open = line is null ? 0m : line.PlannedQuantity - line.OutputQuantity;
                if (open > 0m && order.Status is ProductionOrderStatus.Draft or ProductionOrderStatus.Released)
                {
                    receipts.Add(new ReceiptSupply(order.No, lineNo, order.DueDate ?? order.StartDate, open));
                }

                // C1-4: a draft of the item itself, for an item planned by production that is not cut.
                if (joins
                    && node.Replenishment == PlanningReplenishment.Production && !node.IsCut
                    && order.Status == ProductionOrderStatus.Draft && order.ItemNo == node.ItemNo
                    && productionDrafts.All(d => d.Order.No != order.No))
                {
                    productionDrafts.Add((order, row.Row.Version));
                }
            }
        }

        var drafts = new List<DraftSupply>();
        foreach (var (order, version) in productionDrafts)
        {
            if (await DraftProductionAsync(node, location, order, version).ConfigureAwait(false) is { } draft)
            {
                drafts.Add(draft);
            }
        }

        foreach (var (order, line) in purchaseDrafts)
        {
            if (await CreatedByAcceptanceAsync(order.No, order.SourceRef).ConfigureAwait(false))
            {
                drafts.Add(new DraftSupply(order.No, line.LineNo, order.Version, order.OrderDate, line.ExpectedDate ?? order.ExpectedDate ?? order.OrderDate, line.Quantity)
                {
                    VendorId = order.VendorId,
                    Currency = order.Currency,
                    UnitPrice = line.UnitPrice,
                });
            }
        }

        // Sourcing (purchased items) with their vendors.
        var sourcings = new List<SourcingInput>();
        if (node.Replenishment == PlanningReplenishment.Purchase || material)
        {
            var prefix = scope.Company.Value.ToString("D") + ":" + node.ItemNo + ":";
            string? after = null;
            while (true)
            {
                var page = await scope.State.ListStatesAsync(scope.Tenant, PlanningStreams.SourcingCategory, prefix, after, Page, ct).ConfigureAwait(false);
                foreach (var row in page)
                {
                    Record(row);
                    if (row.State is not SourcingState sourcing || sourcing.ItemNo != node.ItemNo)
                    {
                        continue;
                    }

                    var vendor = await GetAsync<VendorState>(PurchaseStreams.Vendor(scope.Company, sourcing.VendorId)).ConfigureAwait(false);
                    if (vendor is not null)
                    {
                        sourcings.Add(new SourcingInput(sourcing.VendorId, vendor.Name, vendor.Blocked, [.. sourcing.Versions.OrderBy(v => v.ValidFrom)]));
                    }
                }

                if (page.Count < Page)
                {
                    break;
                }

                after = page[^1].Stream.Key;
            }
        }

        // P2: a material item's lot dimensions (width, received length).
        var dimensions = new Dictionary<string, LotDimensions>(StringComparer.Ordinal);
        if (material)
        {
            foreach (var lot in lots.Where(l => l.Lot is not null))
            {
                var state = await GetAsync<StockLotState>(InventoryStreams.Lot(scope.Company, node.ItemNo, lot.Lot!)).ConfigureAwait(false);
                dimensions[lot.Lot!] = new LotDimensions(state?.Attributes?.Width, state?.Attributes?.Length);
            }
        }

        var input = new ItemInput(
            node.ItemNo,
            level,
            node.Item,
            node.Parameters,
            node.Replenishment,
            node.Alternative,
            node.Bom,
            lots,
            reservations,
            demands,
            receipts,
            [.. sourcings.OrderBy(s => s.VendorId)])
        {
            IsCut = node.IsCut,
            Patterns = [.. node.Patterns.Where(p => !p.Blocked)],
            Boms = node.Boms,
            Routing = node.Routing,
            Stock = stock,
            LotDimensions = dimensions,
            Drafts = drafts,
        };
        return (input, rows);
    }

    /// <summary>
    /// C1-4 and C1-6: <paramref name="order"/> as a draft the plan may change, or null: at the location, on the item's
    /// default alternative, without batches, quantity &gt; 0, created by an acceptance, and its BOM lines exactly what its
    /// own BOM version gives for its quantity (a person did not edit them).
    /// </summary>
    private async Task<DraftSupply?> DraftProductionAsync(Node node, string location, ProductionOrderState order, long version)
    {
        if (order.LocationCode != location
            || (order.BomAlternative ?? "1") != node.Alternative
            || order.Batches is not null
            || order.Quantity <= 0m
            || node.Bom?.Versions.FirstOrDefault(v => v.VersionCode == order.BomVersion) is not { Kind: not BomKind.CoProduct } bomVersion
            || !Planner.Unedited(order, bomVersion))
        {
            return null;
        }

        if (!await CreatedByAcceptanceAsync(order.No, order.SourceRef).ConfigureAwait(false))
        {
            return null;
        }

        // C1E2: the orderVersion is the order's stream version (as in the basis), as the save and the acceptance compare it.
        return new DraftSupply(order.No, null, version, order.StartDate, order.DueDate ?? order.StartDate, order.Quantity)
        {
            Alternative = order.BomAlternative ?? "1",
            Version = bomVersion,
        };
    }

    /// <summary>
    /// C1E3: true when the read has rules and the company binds <c>planning.draft-order-join</c> to a provider other than
    /// built-in. The rule session records the binding in the basis; without rules every rule is built-in.
    /// </summary>
    private async Task<bool> JoinBoundAsync()
    {
        if (scope.Rules is null)
        {
            return false;
        }

        joinBound ??= (await scope.State.GetStateAsync(scope.Tenant, RuleBindings.RecordOf(scope.Company, PlanningRules.DraftOrderJoinSlot), ct).ConfigureAwait(false))?.State
            is RuleBindingState { Provider: var provider } && provider != RuleBindings.BuiltIn;
        return joinBound.Value;
    }

    /// <summary>C1-3: true when the acceptance of the set the order's source names created it (<see cref="AcceptanceOrders"/>; the row is part of the basis).</summary>
    private async Task<bool> CreatedByAcceptanceAsync(string orderNo, string? sourceRef) =>
        AcceptanceOrders.Split(sourceRef) is { } source
        && await GetAsync<AcceptanceOrdersState>(PlanningStreams.AcceptanceOrders(scope.Company, source.SetNo)).ConfigureAwait(false) is { } row
        && row.OrderNos.Contains(orderNo, StringComparer.Ordinal);

    /// <summary>The line number of an index key ending with the line (<c>…{sep}{line}</c>).</summary>
    private static int LineOf(string sortKey)
    {
        var at = sortKey.LastIndexOf(ListKeys.Separator);
        var text = at < 0 ? sortKey : sortKey[(at + 1)..];
        return int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var line) ? line : -1;
    }

    private async Task<TypedError?> PartialScopeAsync(string itemNo, HashSet<string> scopeItems)
    {
        var outside = new List<string>();
        ListIndexCursor? after = null;
        while (outside.Count < WhereUsedParents)
        {
            var want = WhereUsedParents - outside.Count;
            var page = await scope.State.ListIndexAsync(
                scope.Tenant,
                new ListIndexRead("manufacturing.bom-where-used", ListKeys.Filter(company, "component", itemNo), want) { After = after },
                ct).ConfigureAwait(false);
            foreach (var row in page)
            {
                Record(row.Row);
                if (row.Row.State is BomWhereUsedState used && !scopeItems.Contains(used.ItemNo) && !outside.Contains(used.ItemNo))
                {
                    outside.Add(used.ItemNo);
                }
            }

            if (page.Count < want)
            {
                break;
            }

            after = page[^1].Cursor;
        }

        if (outside.Count == 0)
        {
            return null;
        }

        var shown = outside.Order(StringComparer.Ordinal).Take(UsedByShown).ToArray();
        return new TypedError(
            PlanningErrors.PartialScope,
            $"{itemNo} is also used by {string.Join(", ", shown)}{(outside.Count > UsedByShown ? " and more" : "")}, outside this plan.",
            "itemNo",
            "plan-scope-complete",
            new SuggestedCommand(PlanningReadNames.Requirements, "Add those items to the plan."),
            ErrorArgs.Of(("item", itemNo), ("usedBy", string.Join(',', shown)), ("more", outside.Count > UsedByShown ? "true" : null)));
    }

    /// <summary>The first cycle of the scope's graph (Tarjan; nodes and edges by item number), items sorted; null for none.</summary>
    private static string[]? Cycle(Dictionary<string, Node> nodes)
    {
        var index = 0;
        var indexes = new Dictionary<string, int>(StringComparer.Ordinal);
        var low = new Dictionary<string, int>(StringComparer.Ordinal);
        var stack = new Stack<string>();
        var onStack = new HashSet<string>(StringComparer.Ordinal);
        string[]? found = null;

        void Connect(string v)
        {
            indexes[v] = low[v] = index++;
            stack.Push(v);
            onStack.Add(v);
            foreach (var w in nodes[v].Children.Where(nodes.ContainsKey).Order(StringComparer.Ordinal))
            {
                if (!indexes.TryGetValue(w, out var seen))
                {
                    Connect(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack.Contains(w))
                {
                    low[v] = Math.Min(low[v], seen);
                }
            }

            if (low[v] == indexes[v])
            {
                var component = new List<string>();
                string w;
                do
                {
                    w = stack.Pop();
                    onStack.Remove(w);
                    component.Add(w);
                }
                while (w != v);

                if (found is null && (component.Count > 1 || nodes[v].Children.Contains(v, StringComparer.Ordinal)))
                {
                    found = [.. component.Order(StringComparer.Ordinal)];
                }
            }
        }

        foreach (var v in nodes.Keys.Order(StringComparer.Ordinal))
        {
            if (!indexes.ContainsKey(v))
            {
                Connect(v);
            }
        }

        return found;
    }

    /// <summary>Each item's level: the longest path to it from a top item (the graph has no cycle).</summary>
    private static Dictionary<string, int> Levels(Dictionary<string, Node> nodes, IEnumerable<string> tops)
    {
        var levels = new Dictionary<string, int>(StringComparer.Ordinal);
        var order = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string v)
        {
            if (!seen.Add(v))
            {
                return;
            }

            foreach (var w in nodes[v].Children.Where(nodes.ContainsKey).Order(StringComparer.Ordinal))
            {
                Visit(w);
            }

            order.Add(v);
        }

        foreach (var top in tops.Order(StringComparer.Ordinal))
        {
            Visit(top);
        }

        foreach (var v in nodes.Keys)
        {
            levels[v] = 0;
        }

        // Reverse post-order is a topological order: parents before children.
        for (var i = order.Count - 1; i >= 0; i--)
        {
            var v = order[i];
            foreach (var w in nodes[v].Children.Where(nodes.ContainsKey))
            {
                levels[w] = Math.Max(levels[w], levels[v] + 1);
            }
        }

        return levels;
    }

    private sealed class Node(string itemNo, ItemState? item)
    {
        public string ItemNo { get; } = itemNo;

        public ItemState? Item { get; } = item;

        public ItemPlanningParametersState? Parameters { get; set; }

        public PlanningReplenishment Replenishment { get; set; }

        public string Alternative { get; set; } = "1";

        public BomState? Bom { get; set; }

        public IReadOnlyList<string> Children { get; set; } = [];

        public IReadOnlyList<CutPatternState> Patterns { get; set; } = [];

        public bool IsCut { get; set; }

        public IReadOnlyDictionary<string, BomState> Boms { get; set; } = new Dictionary<string, BomState>(StringComparer.Ordinal);

        public RoutingState? Routing { get; set; }
    }
}

/// <summary>The refusals of the plan reads' arguments.</summary>
internal static class PlanRefusals
{
    public static TypedError Required(string field) => new(
        "query.parameter-required",
        $"The plan needs {field}.",
        field,
        "plan-parameter-required");

    public static TypedError Invalid(string field, string message) => new(
        "query.parameter-invalid",
        message,
        field,
        "plan-parameter-format");
}
