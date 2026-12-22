using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The production order and production posting reads of docs/specs/production-web.md (#517): the <c>production-order</c>
/// record with its hidden action flags and prefill lines, <c>production.order-list</c>, the <c>production-posting</c>
/// record and <c>production.posting-list</c>, and the production lookups. The record reads the order, its cost stream and
/// its movement rows: O(lines of the order). The lists are list indexes: O(page).
/// </summary>
internal static class ProductionOrderReads
{
    private const string OrderIndex = "manufacturing.production-order-list";
    private const string OrderLookupIndex = "manufacturing.production-order-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int OrderLookupVersion = 2;
    private const string PostingIndex = "manufacturing.production-posting-list";
    private const string PostingLookupIndex = "manufacturing.production-posting-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int PostingLookupVersion = 2;

    private static Dictionary<string, string> Labels(string en, string et) => ManufacturingListReads.Labels(en, et);

    private static Dictionary<string, string> Map(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>The fourteen actions of the production-order record, in the order the record shows them (production-web.md).</summary>
    private static RecordAction[] OrderActions() =>
    [
        new(ManufacturingRules.Name<ChangeProductionOrder>(), Map(("orderNo", "$self"), ("postingDate", "$today"), ("startDate", "startDate"), ("dueDate", "dueDate")), Labels("Change", "Muuda"), WhenField: "canChange", WhenEquals: "true"),
        new(ManufacturingRules.Name<ChangeProductionOrder>(), Map(("orderNo", "$self"), ("postingDate", "$today"), ("components", "components"), ("operations", "operations")), Labels("Change lines", "Muuda ridu"), WhenField: "canChange", WhenEquals: "true"),
        new(ManufacturingRules.Name<ReleaseProductionOrder>(), Map(("orderNo", "$self"), ("postingDate", "$today")), Labels("Release", "Vabasta"), WhenField: "status", WhenEquals: "draft"),
        new(ManufacturingRules.Name<CancelProductionOrder>(), Map(("orderNo", "$self")), Labels("Cancel order", "Tühista tellimus"), WhenField: "canCancel", WhenEquals: "true"),
        new(ManufacturingRules.Name<PostProductionConsumption>(), Map(("orderNo", "$self"), ("postingDate", "$today"), ("lines", "consumptionLines")), Labels("Post consumption", "Konteeri materjalikulu"), WhenField: "status", WhenEquals: "released"),
        new(ManufacturingRules.Name<PostProductionTime>(), Map(("orderNo", "$self"), ("postingDate", "$today"), ("lines", "timeLines")), Labels("Post time", "Konteeri tööaeg"), WhenField: "status", WhenEquals: "released"),
        new(ManufacturingRules.Name<ReportProductionProgress>(), Map(("orderNo", "$self"), ("postingDate", "$today"), ("progress", "progressPrefill")), Labels("Report progress", "Teata valmidusastmest"), WhenField: "canReportProgress", WhenEquals: "true"),
        new(ManufacturingRules.Name<PostProductionOutput>(), Map(("orderNo", "$self"), ("postingDate", "$today"), ("lines", "outputLines")), Labels("Post output", "Konteeri toodang"), WhenField: "status", WhenEquals: "released"),
        new(ManufacturingRules.Name<ReserveProductionMaterial>(), Map(("orderNo", "$self")), Labels("Reserve material", "Reserveeri materjal"), WhenField: "status", WhenEquals: "released"),
        new(ManufacturingRules.Name<ReleaseProductionReservation>(), Map(("orderNo", "$self")), Labels("Release reservation", "Vabasta reserveering"), WhenField: "hasReservations", WhenEquals: "true"),
        new(ManufacturingRules.Name<CloseProductionOrder>(), Map(("orderNo", "$self"), ("postingDate", "$today")), Labels("Close", "Sulge"), WhenField: "status", WhenEquals: "released"),
        new(ManufacturingRules.Name<ReopenProductionOrder>(), Map(("orderNo", "$self"), ("postingDate", "$today")), Labels("Reopen", "Ava uuesti"), WhenField: "status", WhenEquals: "closed"),
        new(ManufacturingRules.Name<AdjustProductionCost>(), Map(("orderNo", "$self"), ("fromVersion", "nextFromVersion"), ("sources", "nextSources")), Labels("Update cost", "Uuenda kulu"), WhenField: "canUpdateCost", WhenEquals: "true"),
        new(ManufacturingRules.Name<SettleProductionVariances>(), Map(("orderNo", "$self"), ("period", "variancesUnsettledFrom")), Labels("Settle variances", "Arvelda hälbed"), WhenPresentField: "variancesUnsettledFrom"),
    ];

    private static bool IsOpen(ProductionOrderState o) => o.Status is ProductionOrderStatus.Draft or ProductionOrderStatus.Released;

    private static string LineKey(DateOnly date, string orderNo, int lineNo) =>
        ListKeys.Join(ListKeys.Date(date), ListKeys.Number(orderNo), lineNo.ToString("D6", System.Globalization.CultureInfo.InvariantCulture));

    /// <summary>The entries of <see cref="ProductionStreams.OpenComponentIndex"/>: the open component lines, by start date.</summary>
    private static IReadOnlyList<ListIndexEntry> OpenComponentEntries(StreamId stream, ProductionOrderState o)
    {
        if (!IsOpen(o))
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Components
                .Where(c => c.ExpectedQuantity - c.ConsumedQuantity > 0m)
                .Select(c => new ListIndexEntry(ProductionStreams.OpenLinePartition(company, c.ItemNo, c.LocationCode), LineKey(o.StartDate, o.No, c.LineNo))),
        ];
    }

    /// <summary>The entries of <see cref="ProductionStreams.OpenOutputIndex"/>: the open output lines, by due date.</summary>
    private static IReadOnlyList<ListIndexEntry> OpenOutputEntries(StreamId stream, ProductionOrderState o)
    {
        if (!IsOpen(o))
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            .. o.Outputs
                .Where(x => x.PlannedQuantity - x.OutputQuantity > 0m)
                .Select(x => new ListIndexEntry(ProductionStreams.OpenLinePartition(company, x.ItemNo, o.LocationCode), LineKey(o.DueDate ?? o.StartDate, o.No, x.LineNo))),
        ];
    }

    public static void Register(IModuleBuilder builder) => builder
        .ListIndex<ProductionOrderState>(OrderIndex, ProductionStreams.OrderCategory, OrderEntries)
        .ListIndex<ProductionOrderState>(OrderLookupIndex, OrderLookupVersion, ProductionStreams.OrderCategory, (s, o) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(o.No), OrderOption(o)))
        .ListIndex<ProductionPostingState>(PostingIndex, ProductionStreams.PostingCategory, PostingEntries)
        .ListIndex<ProductionOrderState>(ProductionStreams.OpenComponentIndex, ProductionStreams.OrderCategory, OpenComponentEntries)
        .ListIndex<ProductionOrderState>(ProductionStreams.OpenOutputIndex, ProductionStreams.OrderCategory, OpenOutputEntries)
        .ListIndex<ProductionPostingState>(PostingLookupIndex, PostingLookupVersion, ProductionStreams.PostingCategory, (s, p) => ListKeys.Lookup(ListKeys.Company(s), ListKeys.Number(p.DocumentNo), PostingOption(p)))
        .RecordRead(RecordReadDefinition.For<ProductionOrderView>(ProductionReadNames.Order, ProductionStreams.OrderCategory, ReadOrderAsync) with
        {
            // The read finds the order by the raw route id, then unescaped (#535); its probe the same way (#745).
            Locate = async (scope, id, ct) => await GetByRouteIdAsync(scope, id, ProductionStreams.Order, ct).ConfigureAwait(false) is { State: ProductionOrderState } row ? row.Stream : null,
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Related =
            [
                new RelatedList("unit-costs", ProductionReadNames.UnitCosts, "orderNo", Labels("Unit costs", "Ühikute omahind")),
                new RelatedList("postings", ProductionReadNames.PostingList, "orderNo", Labels("Postings", "Kanded")),
                new RelatedList("reservations", InventoryM2ReadNames.Reservations, "orderNo", Labels("Reservations", "Reserveeringud")),
            ],
            Actions = OrderActions(),
        })
        .RecordRead(RecordReadDefinition.For<ProductionPostingView>(ProductionReadNames.Posting, ProductionStreams.PostingCategory, ReadPostingAsync) with
        {
            Locate = async (scope, id, ct) => await GetByRouteIdAsync(scope, id, ProductionStreams.Posting, ct).ConfigureAwait(false) is { State: ProductionPostingState } row ? row.Stream : null,
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Journal = true,
            Actions =
            [
                new RecordAction(
                    ManufacturingRules.Name<ReverseProductionPosting>(),
                    Map(("documentNo", "$self"), ("postingDate", "$today")),
                    Labels("Reverse", "Tühista"),
                    WhenField: "orderOpen",
                    WhenEquals: "true",
                    UnlessField: "reversedOn"),
            ],
        })
        .Query(QueryDefinition.For<ProductionOrderListRow>(ProductionReadNames.OrderList, ProductionReadNames.Order, OrderListAsync))
        .Query(QueryDefinition.For<ProductionPostingListRow>(ProductionReadNames.PostingList, ProductionReadNames.Posting, PostingListAsync))
        .Lookup(new LookupDefinition(
            ProductionReadNames.Order,
            (scope, text, limit, ct) => scope.LookupAsync(OrderLookupIndex, text, limit, r => OrderOption((ProductionOrderState)r.State), r => ListKeys.Number(((ProductionOrderState)r.State).No), ct)))
        .Lookup(new LookupDefinition(
            ProductionReadNames.Posting,
            (scope, text, limit, ct) => scope.LookupAsync(PostingLookupIndex, text, limit, r => PostingOption((ProductionPostingState)r.State), r => ListKeys.Number(((ProductionPostingState)r.State).DocumentNo), ct)))
        .Lookup(new LookupDefinition(ProductionLookupNames.ComponentLine, Empty) { Filters = ["orderNo"], FilteredSearch = ComponentLinesAsync })
        .Lookup(new LookupDefinition(ProductionLookupNames.Operation, Empty) { Filters = ["orderNo"], FilteredSearch = OperationsAsync })
        .Lookup(new LookupDefinition(ProductionLookupNames.OutputLine, Empty) { Filters = ["orderNo"], FilteredSearch = OutputLinesAsync })
        .Lookup(new LookupDefinition(ProductionLookupNames.ComponentLot, Empty) { Filters = ["orderNo", "componentLineNo"], FilteredSearch = ComponentLotsAsync });

    private static Task<IReadOnlyList<LookupOption>> Empty(ReadScope scope, string text, int limit, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<LookupOption>>([]);

    /// <summary>The wire value of a status (the list's <c>status</c> filter).</summary>
    public static string Wire(ProductionOrderStatus status) => ProductionOrders.Wire(status);

    private static string Wire<TEnum>(TEnum value)
        where TEnum : struct, Enum => JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    /// <summary>A quantity without trailing zeros (5.0 reads 5), as the person typed it.</summary>
    internal static decimal Normal(decimal value) => value / 1.000000000000000000000000000000000m;

    internal static string Plain(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    // Language-neutral lookup details (#535): no English-only prose in non-English UIs.
    private static LookupOption OrderOption(ProductionOrderState o) => new(o.No, o.No, $"{o.ItemNo} · {Plain(o.Quantity)} · {o.LocationCode}");

    private static LookupOption PostingOption(ProductionPostingState p) =>
        new(p.DocumentNo, p.DocumentNo, $"{p.OrderNo} · {p.PostingDate.ToString("d.M.yyyy", CultureInfo.InvariantCulture)}");

    // ---- the order list -------------------------------------------------------------------------------------------------

    private static IReadOnlyList<ListIndexEntry> OrderEntries(StreamId stream, ProductionOrderState order)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Number(order.No);
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "status", Wire(order.Status)), key),
            new(ListKeys.Filter(company, "item", order.ItemNo), key),
        ];
    }

    /// <summary>The item, read once per read (a per-read cache, OW39a).</summary>
    internal static async ValueTask<ItemState?> ItemAsync(ReadScope scope, Dictionary<string, ItemState?> items, string no, CancellationToken ct)
    {
        if (!items.TryGetValue(no, out var item))
        {
            item = (await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Item(scope.Company, no), ct).ConfigureAwait(false))?.State as ItemState;
            items[no] = item;
        }

        return item;
    }

    /// <summary>
    /// <c>production.order-list</c>: newest first in number order; <c>status</c> and <c>itemNo</c> are partitions (with both,
    /// the item's partition is read and the status checked); <c>locationCode</c>, the <c>startDate</c> range and the search
    /// (order no., item, the item's description read with the page) are checks.
    /// </summary>
    private static async Task<QueryPage> OrderListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var status = request.Filters.GetValueOrDefault("status");
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var range = request.Ranges.GetValueOrDefault("startDate");
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        var partition = item is not null ? ListKeys.Filter(company, "item", item)
            : status is not null ? ListKeys.Filter(company, "status", status)
            : company;
        var checks = (item is not null && status is not null) || location is not null || range is not null;
        var scan = new ListIndexScan(partition, request.Sort?.Descending ?? true)
        {
            Keep = checks
                ? r => r.State is ProductionOrderState o
                    && (status is null || Wire(o.Status) == status)
                    && (location is null || o.LocationCode == location)
                    && (range?.From is not { } from || o.StartDate >= from)
                    && (range?.To is not { } to || o.StartDate <= to)
                : null,
            KeepAsync = searching
                ? async (r, token) => r.State is ProductionOrderState o
                    && ListKeys.SearchMatches(request.Search, o.No, o.ItemNo, (await ItemAsync(scope, items, o.ItemNo, token).ConfigureAwait(false))?.Description)
                : null,
        };
        var page = await scope.PageAsync(request, OrderIndex, scan, ct).ConfigureAwait(false);
        foreach (var row in page.Rows)
        {
            await ItemAsync(scope, items, ((ProductionOrderState)row.State).ItemNo, ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var o = (ProductionOrderState)r.State;
            return new ProductionOrderListRow(
                o.No, o.No, o.ItemNo, items.GetValueOrDefault(o.ItemNo)?.Description, o.LocationCode, o.Status, o.StartDate, o.DueDate, o.Quantity, o.Outputs.Count > 0 ? o.Outputs[0].OutputQuantity : 0m);
        });
    }

    // ---- the posting list -----------------------------------------------------------------------------------------------

    private static IReadOnlyList<ListIndexEntry> PostingEntries(StreamId stream, ProductionPostingState p) =>
        ListKeys.DocumentEntries(
            ListKeys.Company(stream),
            p.PostingDate,
            p.DocumentNo,
            [
                ("kind", Wire(p.Kind)),
                ("order", p.OrderNo),
                .. p.Lines.Select(l => l.ItemNo).OfType<string>().Distinct(StringComparer.Ordinal).Select(i => ("item", (string?)i)),
            ],
            []);

    /// <summary>The value of a posted line as posted: a consumption's material, else its total.</summary>
    private static decimal LineValue(ProductionPostingKind kind, ProductionPostedLine line) =>
        kind == ProductionPostingKind.Consumption ? line.Value.Material : line.Value.Total;

    /// <summary>
    /// <c>production.posting-list</c>: newest date first, then number; <c>orderNo</c>, <c>itemNo</c> and <c>kind</c> are
    /// partitions and the <c>postingDate</c> range a key range; <c>reversed</c> and the search are checks.
    /// </summary>
    private static async Task<QueryPage> PostingListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var kind = request.Filters.GetValueOrDefault("kind");
        var order = request.Filters.GetValueOrDefault("orderNo");
        var item = request.Filters.GetValueOrDefault("itemNo");
        var reversed = request.Filters.GetValueOrDefault("reversed");
        var checks = ListKeys.SearchText(request.Search).Length > 0 || reversed is not null;
        var scan = ListIndexReads.ListScan(
            ListKeys.Company(scope.Company),
            request.Sort ?? new QuerySort("postingDate", true),
            "postingDate",
            request.Ranges.GetValueOrDefault("postingDate"),
            checks,
            r => r.State is ProductionPostingState p
                && ListKeys.SearchMatches(request.Search, p.DocumentNo, p.OrderNo)
                && (kind is null || Wire(p.Kind) == kind)
                && (order is null || p.OrderNo == order)
                && (item is null || p.Lines.Any(l => l.ItemNo == item))
                && (reversed is null || ListPaging.FilterText(p.ReversedOn is not null) == reversed),
            ("order", order),
            ("item", item),
            ("kind", kind));
        return (await scope.PageAsync(request, PostingIndex, scan, ct).ConfigureAwait(false))
            .ToQueryPage(r =>
            {
                var p = (ProductionPostingState)r.State;
                return new ProductionPostingListRow(p.DocumentNo, p.DocumentNo, p.PostingDate, p.Kind, p.OrderNo, p.Lines.Sum(l => LineValue(p.Kind, l)), p.ReversedOn is not null, item);
            });
    }

    // ---- the posting record ---------------------------------------------------------------------------------------------

    private static async Task<StateRow?> GetByRouteIdAsync(ReadScope scope, string id, Func<CompanyId, string, StreamId> streamOf, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id))
        {
            return null;
        }

        // Try the raw route id first so a literal '%' (e.g. A%20B) is not double-unescaped (#535); fall back to
        // unescaping only when the host left an encoded character such as %2F in the segment.
        if (await scope.State.GetStateAsync(scope.Tenant, streamOf(scope.Company, id), ct).ConfigureAwait(false) is { } direct)
        {
            return direct;
        }

        var unescaped = Uri.UnescapeDataString(id);
        return string.Equals(unescaped, id, StringComparison.Ordinal)
            ? null
            : await scope.State.GetStateAsync(scope.Tenant, streamOf(scope.Company, unescaped), ct).ConfigureAwait(false);
    }

    private static async Task<RecordSnapshot?> ReadPostingAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (await GetByRouteIdAsync(scope, id ?? "", ProductionStreams.Posting, ct).ConfigureAwait(false) is not { State: ProductionPostingState p } row)
        {
            return null;
        }

        var order = (await scope.State.GetStateAsync(scope.Tenant, ProductionStreams.Order(scope.Company, p.OrderNo), ct).ConfigureAwait(false))?.State as ProductionOrderState;
        var lines = p.Lines.Select(l => new ProductionPostingLineView(
            l.Line,
            l.ItemNo,
            l.ComponentLineNo ?? l.OperationNo ?? l.OutputLineNo,
            l.Quantity,
            l.Hours,
            l.LabourHours,
            l.Lot,
            l.Serials ?? [],
            l.ForUnit is { } u ? u.Serial ?? u.Lot ?? u.ItemNo : null,
            LineValue(p.Kind, l))).ToArray();
        return new RecordSnapshot(row.Stream, row.Version, new ProductionPostingView(
            p.DocumentNo,
            p.ReversedOn is null ? "posted" : "reversed",
            p.OrderNo,
            p.Kind,
            p.PostingDate,
            p.ReversedOn,
            lines,
            Flag(order is not null && ProductionPostings.OrderOpen(order) && order.Status != ProductionOrderStatus.Cancelled)));
    }

    private static string Flag(bool value) => value ? "true" : "false";

    // ---- the order record -----------------------------------------------------------------------------------------------

    private static readonly VarianceType[] VarianceTypes = Enum.GetValues<VarianceType>();

    private static readonly CostElement[] CostElements = Enum.GetValues<CostElement>();

    private static async Task<RecordSnapshot?> ReadOrderAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (await GetByRouteIdAsync(scope, id ?? "", ProductionStreams.Order, ct).ConfigureAwait(false) is not { State: ProductionOrderState order } row)
        {
            return null;
        }

        async Task<T?> Get<T>(StreamId stream)
            where T : class =>
            (await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false))?.State as T;

        var cost = await ProductionCostRows.GetAsync(scope, order.No, ct).ConfigureAwait(false);
        var settlements = await Get<ProductionVarianceState>(ProductionStreamsM2.Variance(scope.Company, order.No)).ConfigureAwait(false);
        var item = await Get<ItemState>(InventoryStreams.Item(scope.Company, order.ItemNo)).ConfigureAwait(false);

        // The movement rows: the genealogy, net of reversals.
        var movements = new List<ProductionMovementRow>();
        for (var version = 1L; version <= order.Movements; version++)
        {
            if (await Get<ProductionMovementRow>(ProductionStreams.Movement(scope.Company, order.No, version)).ConfigureAwait(false) is { } movement)
            {
                movements.Add(movement);
            }
        }

        var reversedRows = movements.Where(m => m.Reverses > 0).Select(m => m.Reverses).ToHashSet();
        var live = movements.Where(m => m.Reverses == 0 && !reversedRows.Contains(m.Version)).ToArray();

        // Components: the value of the material consumed (the material element of the cost lines, actual; else as posted);
        // reserved from the stock streams; a released planned line short of its open quantity is a reservation.short notice.
        var components = new List<ProductionOrderComponentView>();
        var warnings = new List<TypedError>();
        var reservations = new Dictionary<int, LotReservation[]>();
        var stocks = new Dictionary<(string, string), StockState?>();
        foreach (var component in order.Components)
        {
            var value = cost is not null
                ? cost.Lines.Where(l => l.Kind == ProductionPostingKind.Consumption && l.ComponentLineNo == component.LineNo).Sum(l => l.Actual.Material)
                : live.Where(m => m.Kind == ProductionMovementKind.Consumption).SelectMany(m => m.Lines).Where(l => l.ComponentLineNo == component.LineNo).Sum(l => l.Value.Material);
            if (!stocks.TryGetValue((component.ItemNo, component.LocationCode), out var stock))
            {
                stock = await Get<StockState>(InventoryStreams.Stock(scope.Company, component.ItemNo, component.LocationCode)).ConfigureAwait(false);
                stocks[(component.ItemNo, component.LocationCode)] = stock;
            }

            LotReservation[] lots = [.. stock?.Reservations.Where(r => r.OrderNo == order.No && r.ComponentLineNo == component.LineNo).SelectMany(r => r.Lots) ?? []];
            reservations[component.LineNo] = lots;
            var reserved = lots.Sum(l => l.Quantity);
            var open = Reservations.Open(component);
            var shortage = order.Status == ProductionOrderStatus.Released && !component.Unplanned ? Math.Max(0m, open - reserved) : 0m;
            components.Add(new ProductionOrderComponentView(
                component.LineNo, component.ItemNo, component.LocationCode, Normal(component.ExpectedQuantity), Normal(component.ConsumedQuantity), Normal(open), reserved, shortage, value, component.Unplanned,
                order.Reservations.FirstOrDefault(r => r.ComponentLineNo == component.LineNo)?.Rule));
            if (shortage > 0m)
            {
                warnings.Add(new TypedError(
                    ProductionErrors.ReservationShort,
                    $"Line {component.LineNo} is short of {Plain(shortage)} {component.ItemNo}.",
                    "components",
                    "reservation-covers-open",
                    // The record offers Reserve material with the order filled in (its action's prefill).
                    suggestion: new SuggestedCommand(ManufacturingRules.Name<ReserveProductionMaterial>(), $"Reserve {Plain(shortage)} {component.ItemNo} for line {component.LineNo}."),
                    args: ErrorArgs.Of(
                        ("line", component.LineNo.ToString(CultureInfo.InvariantCulture)),
                        ("item", component.ItemNo),
                        ("shortage", Plain(shortage)))));
            }
        }

        // MF133: the by-products' fixed value is above the joint material, so the co-products carry a negative share.
        if (cost is not null && cost.SharedPool.Material < 0m)
        {
            var byProducts = cost.Outputs.Where(o => !o.Frozen && order.Outputs.Any(p => p.ItemNo == o.ItemNo && p.Role != BomOutputRole.CoProduct)).Sum(o => o.Posted);
            if (byProducts > 0m)
            {
                var joint = cost.SharedPool.Material + byProducts;
                warnings.Add(new TypedError(
                    ProductionErrors.ByproductExceedsJoint,
                    string.Create(CultureInfo.InvariantCulture, $"The by-products of {order.No} are worth {byProducts:0.00}, more than the joint material cost {joint:0.00}."),
                    "outputs",
                    "byproducts-within-joint",
                    args: ErrorArgs.Of(
                        ("order", order.No),
                        ("byproducts", byProducts.ToString("0.00", CultureInfo.InvariantCulture)),
                        ("joint", joint.ToString("0.00", CultureInfo.InvariantCulture)))));
            }
        }

        var operations = order.Operations
            .Select(o => new ProductionOrderOperationView(o.OperationNo, o.WorkCenterCode, o.ExpectedHours, o.ActualHours, o.CrewSize, o.SubcontractPrice))
            .ToArray();
        var single = order.Outputs.Count == 1;
        var outputs = order.Outputs
            .Select(o => new ProductionOrderOutputView(o.LineNo, o.ItemNo, single ? "main" : Wire(o.Role), o.PlannedQuantity, o.OutputQuantity))
            .ToArray();

        // Cost by element: what the cost lines charged (a reversed output's line less the value it was posted at, as in the
        // order's total), what the outputs carry at actual cost, and the rest.
        var charged = Elements.Subtract(
            Elements.Sum((cost?.Lines ?? []).Select(l => l.Actual)),
            Elements.Sum((cost?.Outputs ?? []).Where(o => o.Frozen).Select(o => o.Attributed)));
        var carried = Elements.Sum((cost?.Outputs ?? []).Where(o => !o.Frozen).Select(o => o.Attributed));
        var byElement = CostElements
            .Select(e => new ProductionCostElementView(e, Elements.Get(charged, e), Elements.Get(carried, e), Elements.Get(charged, e) - Elements.Get(carried, e)))
            .ToArray();

        // Variances (a standard order): cumulative as of the later of today's month end and the close month's end, the
        // settled part and the rest (production-web.md "Variances by type").
        ProductionVarianceView[] variances = [];
        decimal? unsettledVariance = null;
        DateOnly? unsettledFrom = null;
        if (cost is not null && cost.Detail?.Standard == true)
        {
            var end = ProductionVariances.End(FixedOverhead.Month(scope.Today));
            if (cost.ClosedOn is { } closedOn && ProductionVariances.End(FixedOverhead.Month(closedOn)) > end)
            {
                end = ProductionVariances.End(FixedOverhead.Month(closedOn));
            }

            var decimals = (await Get<CompanyState>(FinanceStreams.Company(scope.Company)).ConfigureAwait(false))?.BaseCurrencyDecimals ?? 2;
            var (cumulative, _, _) = ProductionVariances.Cumulative(cost, end, decimals);
            var settled = (settlements?.Settlements ?? []).SelectMany(s => s.Posted).GroupBy(v => v.Type).ToDictionary(g => g.Key, g => g.Sum(v => v.Amount));
            variances = [.. VarianceTypes.Select(t => new ProductionVarianceView(t, cumulative[t], settled.GetValueOrDefault(t), cumulative[t] - settled.GetValueOrDefault(t)))];
            unsettledVariance = variances.Sum(v => v.Unsettled);
            unsettledFrom = ProductionVariances.FirstUnsettled(cost, settlements, scope.Today);
        }

        var chargedTotal = cost?.Charged ?? 0m;
        var attributed = cost is null ? 0m : ProductionReads.Attributed(cost, settlements);

        // Cost pending: an unprocessed movement row or notice (also while the cost stream does not exist yet).
        var costPending = await ProductionReads.PendingAsync(scope, order.No, cost?.Position ?? 0, ct).ConfigureAwait(false);
        var next = costPending && scope.Committed is { } committed
            ? await committed.ReadCommittedAsync(
                new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System)),
                reads => ProductionCostingWorker.NextBatch(scope.Tenant, scope.Company, order.No, reads),
                ct).ConfigureAwait(false)
            : null;

        // The posting forms' lines (production-web.md "The posting forms").
        ProductionConsumptionPrefill[] consumption = [.. order.Components
            .Where(c => !c.Unplanned && Reservations.Open(c) > 0m)
            .Select(c => new ProductionConsumptionPrefill(c.LineNo, Reservations.Open(c), c.LocationCode, OnlyLot(reservations.GetValueOrDefault(c.LineNo))))];
        ProductionTimePrefill[] time = [.. order.Operations
            .Where(o => o.SubcontractPrice is null && o.ExpectedHours > o.ActualHours)
            .Select(o => new ProductionTimePrefill(o.OperationNo, o.ExpectedHours - o.ActualHours))];
        ProductionOutputPrefill[] outputLines = [.. order.Outputs
            .Where(o => o.PlannedQuantity > o.OutputQuantity)
            .Select(o => new ProductionOutputPrefill(o.LineNo, o.PlannedQuantity - o.OutputQuantity))];

        decimal? standardCost = null;
        if (order.CostVersion is { } costVersion
            && await Get<StandardCostState>(StandardCostStreams.StandardCost(scope.Company, order.ItemNo)).ConfigureAwait(false) is { } standardState
            && standardState.Entries.FirstOrDefault(e => e.VersionCode == costVersion) is { } entry)
        {
            standardCost = entry.Elements.Total;
        }

        var coProduct = order.Batches is not null;
        return new RecordSnapshot(row.Stream, row.Version, new ProductionOrderView(
            order.No,
            order.Status,
            order.ItemNo,
            item?.Description,
            order.LocationCode,
            coProduct ? null : order.Quantity,
            coProduct ? null : order.Outputs.Count > 0 ? order.Outputs[0].OutputQuantity : 0m,
            order.StartDate,
            order.DueDate,
            order.SourceRef,
            order.Sharing,
            order.Progress,
            order.BomVersion,
            order.RoutingVersion,
            order.CostVersion,
            standardCost,
            chargedTotal,
            attributed,
            chargedTotal - attributed,
            cost?.AbnormalLoss ?? 0m,
            ProductionReads.ReversalDifference(cost),
            unsettledVariance,
            costPending,
            unsettledFrom,
            order.Dimensions ?? [],
            components,
            order.PlannedLots,
            operations,
            outputs,
            byElement,
            variances,
            Genealogy(live.Where(m => m.Kind == ProductionMovementKind.Consumption)),
            Genealogy(live.Where(m => m.Kind == ProductionMovementKind.Output)),
            warnings,
            Flag(ProductionOrders.CanChange(order)),
            Flag(ProductionOrders.CanCancel(order)),
            Flag(ProductionOrders.CanReportProgress(order)),
            Flag(costPending && order.Status != ProductionOrderStatus.Cancelled),
            Flag(order.Status == ProductionOrderStatus.Released && reservations.Values.Any(l => l.Any(x => x.Quantity != 0m))),
            consumption,
            time,
            outputLines,
            ProductionOrders.UsesProgress(order) ? order.Progress ?? 1m : null,
            next is { } batch && batch.Command.Sources is null ? batch.Command.FromVersion : null,
            next?.Command.Sources));
    }

    /// <summary>The lot a line's reservation names when it names exactly one lot, else null.</summary>
    private static string? OnlyLot(LotReservation[]? lots) =>
        lots?.Where(l => l.Quantity != 0m).Select(l => l.Lot).Distinct().ToArray() is [{ } lot] ? lot : null;

    private static ProductionGenealogyEntry[] Genealogy(IEnumerable<ProductionMovementRow> rows) =>
    [
        .. rows.SelectMany(m => m.Lines)
            .Where(l => l.ItemNo is not null)
            .SelectMany(l => l.Serials is { Count: > 0 } serials
                ? serials.Select(s => (Item: l.ItemNo!, Lot: l.Lot, Serial: (string?)s, Quantity: l.Quantity / serials.Count))
                : [(Item: l.ItemNo!, Lot: l.Lot, Serial: (string?)null, Quantity: l.Quantity)])
            .GroupBy(x => (x.Item, x.Lot, x.Serial))
            .Select(g => new ProductionGenealogyEntry(g.Key.Item, g.Key.Lot, g.Key.Serial, g.Sum(x => x.Quantity)))
            .Where(e => e.Quantity != 0m),
    ];

    // ---- the line lookups ------------------------------------------------------------------------------------------------

    private static async Task<ProductionOrderState?> OrderOfAsync(ReadScope scope, LookupRequest request, CancellationToken ct) =>
        request.Filters.GetValueOrDefault("orderNo") is { Length: > 0 } no
            ? (await scope.State.GetStateAsync(scope.Tenant, ProductionStreams.Order(scope.Company, no), ct).ConfigureAwait(false))?.State as ProductionOrderState
            : null;

    /// <summary>A line lookup's match: the line number exactly, or (text that is not a number) a word start of what it names.</summary>
    private static bool LineMatches(string? text, int line, string? words)
    {
        var trimmed = (text ?? "").Trim();
        if (trimmed.Length == 0)
        {
            return true;
        }

        return int.TryParse(trimmed, NumberStyles.None, CultureInfo.InvariantCulture, out var number)
            ? number == line
            : words is not null && ListKeys.SearchMatches(trimmed, words);
    }

    private static async Task<IReadOnlyList<LookupOption>> ComponentLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct) =>
        await OrderOfAsync(scope, request, ct).ConfigureAwait(false) is { } order
            ? [.. order.Components
                .Where(c => LineMatches(request.Text, c.LineNo, c.ItemNo))
                .Take(request.Limit)
                .Select(c => new LookupOption(
                    c.LineNo.ToString(CultureInfo.InvariantCulture),
                    $"{c.LineNo} · {c.ItemNo}",
                    $"{Plain(Reservations.Open(c))} · {c.LocationCode}"))]
            : [];

    private static async Task<IReadOnlyList<LookupOption>> OperationsAsync(ReadScope scope, LookupRequest request, CancellationToken ct) =>
        await OrderOfAsync(scope, request, ct).ConfigureAwait(false) is { } order
            ? [.. order.Operations
                .Where(o => LineMatches(request.Text, o.OperationNo, o.WorkCenterCode))
                .Take(request.Limit)
                .Select(o => new LookupOption(
                    o.OperationNo.ToString(CultureInfo.InvariantCulture),
                    $"{o.OperationNo} · {o.WorkCenterCode}",
                    $"{o.ExpectedHours.ToString("0.0#####", CultureInfo.InvariantCulture)} h"))]
            : [];

    private static async Task<IReadOnlyList<LookupOption>> OutputLinesAsync(ReadScope scope, LookupRequest request, CancellationToken ct) =>
        await OrderOfAsync(scope, request, ct).ConfigureAwait(false) is { } order
            ? [.. order.Outputs
                .Where(o => LineMatches(request.Text, o.LineNo, o.ItemNo))
                .Take(request.Limit)
                .Select(o => new LookupOption(
                    o.LineNo.ToString(CultureInfo.InvariantCulture),
                    $"{o.LineNo} · {o.ItemNo}",
                    $"{Plain(o.OutputQuantity)} / {Plain(o.PlannedQuantity)}"))]
            : [];

    /// <summary>
    /// The lots a component line may reserve (PW86, erratum PW-E13): the item's lots on hand at the line's location, each
    /// with its quantity less the reservations that name the lot, plus what the line itself holds of it. A reservation
    /// without a lot reduces no lot. Detail "{available} · {width} mm".
    /// </summary>
    private static async Task<IReadOnlyList<LookupOption>> ComponentLotsAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        if (await OrderOfAsync(scope, request, ct).ConfigureAwait(false) is not { } order
            || !int.TryParse(request.Filters.GetValueOrDefault("componentLineNo"), NumberStyles.None, CultureInfo.InvariantCulture, out var lineNo)
            || order.Components.FirstOrDefault(c => c.LineNo == lineNo) is not { } component
            || (await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Stock(scope.Company, component.ItemNo, component.LocationCode), ct).ConfigureAwait(false))?.State is not StockState stock)
        {
            return [];
        }

        var own = stock.Reservations.Where(r => r.OrderNo == order.No && r.ComponentLineNo == lineNo).SelectMany(r => r.Lots).ToArray();
        var options = new List<LookupOption>();
        foreach (var group in stock.Buckets.Where(b => b.Lot is not null).GroupBy(b => b.Lot!, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var onLot = group.Sum(b => b.Quantity);
            if (onLot <= 0m || !ListKeys.SearchMatches(request.Text, group.Key))
            {
                continue;
            }

            var available = onLot - stock.ReservedByLot.Where(r => r.Lot == group.Key).Sum(r => r.Quantity) + own.Where(r => r.Lot == group.Key).Sum(r => r.Quantity);
            if (available <= 0m)
            {
                continue;
            }

            var lot = (await scope.State.GetStateAsync(scope.Tenant, InventoryStreams.Lot(scope.Company, component.ItemNo, group.Key), ct).ConfigureAwait(false))?.State as StockLotState;
            var detail = lot?.Attributes?.Width is { } width ? $"{Plain(available)} · {Plain(width)} mm" : Plain(available);
            options.Add(new LookupOption(group.Key, group.Key, detail));
            if (options.Count >= request.Limit)
            {
                break;
            }
        }

        return options;
    }
}
