using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// An order's entry in the WIP list (docs/specs/production-web.md, "The lists", M7): written from the order's status,
/// from its cost stream (a <see cref="ProductionCostApplied"/> says the cost stream exists) and from its variance
/// settlements, so a close, a reopen or a cancellation moves the entry between the open and the closed partitions in the
/// commit that changes the status, and the WIP reads take the settled variances from the entry, not from a read of the
/// order's variance stream per row.
/// </summary>
/// <param name="OrderNo">The order.</param>
/// <param name="ItemNo">The order's item.</param>
/// <param name="Status">The order's status.</param>
/// <param name="HasCost">True once the production cost stream exists.</param>
/// <param name="Settled">The variances the order's settlements posted, summed over every settlement and type.</param>
/// <param name="CancelledAfterRelease">
/// True when the order was cancelled while released (#596, decision 92), so it stays listed under <c>closed=true</c>; an
/// order cancelled as a draft never is. Only this case needs a stored mark: a released or closed order is listed by its
/// status, so rows written before #596 rebuild to the same values, except an order cancelled while released, whose mark a
/// rebuild sets (a one-time difference, erratum E96).
/// </param>
public sealed record ProductionWipEntryRow(string OrderNo, string ItemNo, ProductionOrderStatus Status, bool HasCost, decimal Settled = 0m, bool CancelledAfterRelease = false)
{
    /// <summary>
    /// True when the order is listed by <c>production.wip</c> and <c>production.wip-reconciliation</c>: from its release on
    /// (#596), and while it has a cost stream.
    /// </summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Listed => HasCost || CancelledAfterRelease || Status is ProductionOrderStatus.Released or ProductionOrderStatus.Closed;
}

/// <summary>
/// The production reads of docs/specs/manufacturing.md "Read models" as docs/specs/production-web.md (#517) amends them:
/// <c>production.wip</c>, <c>production.wip-reconciliation</c>, <c>production.unit-costs</c>,
/// <c>production.absorption</c>, <c>production.fixed-overhead-actual</c> and <c>stock.reservations</c>.
/// </summary>
internal static class ProductionReads
{
    /// <summary>The WIP entries (a synchronous projection): one row per order, <c>{company}:{order}</c>.</summary>
    public const string WipEntryCategory = "manufacturing.production-wip-entry";

    private const string WipIndex = "manufacturing.production-wip-entries";
    private const string ReservationIndex = "manufacturing.stock-reservations";

    /// <summary>The longest period range <c>production.absorption</c> reads, in months.</summary>
    private const int MaxMonths = 120;

    private static readonly Type[] WipEntryEvents =
    [
        typeof(ProductionOrderCreated), typeof(ProductionOrderReleased), typeof(ProductionOrderCancelled), typeof(ProductionOrderClosed),
        typeof(ProductionOrderReopened), typeof(ProductionCostApplied), typeof(ProductionVariancesSettled),
    ];

    public static void Register(IModuleBuilder builder, ProductionReadOptions options) => builder
        .SyncProjection<ProductionWipEntryRow>(WipEntryCategory, WipEntryEvents, WipEntryKey, WipEntry)
        .ListIndex<ProductionWipEntryRow>(WipIndex, WipEntryCategory, WipEntries)
        .ListIndex<ReservationState>(ReservationIndex, InventoryM2Streams.ReservationCategory, ReservationEntries)
        .Query(QueryDefinition.For<FixedOverheadActualRow>(ProductionReadNames.FixedOverheadActual, ManufacturingReadNames.WorkCenter, FixedOverheadActualAsync))
        .Query(QueryDefinition.For<ProductionAbsorptionRow>(ProductionReadNames.Absorption, ManufacturingListNames.OverheadRule, AbsorptionAsync).WithOpenField("ruleCode"))
        .Query(QueryDefinition.For<ProductionUnitCostRow>(ProductionReadNames.UnitCosts, ProductionReadNames.Posting, UnitCostsAsync).WithOpenField("documentNo"))
        .Query(QueryDefinition.For<ProductionWipRow>(ProductionReadNames.Wip, ProductionReadNames.Order, WipAsync))
        .Query(QueryDefinition.For<WipReconciliationRow>(ProductionReadNames.WipReconciliation, ProductionReadNames.Order, (scope, request, ct) => WipReconciliationAsync(scope, request, options, ct)))
        .Query(QueryDefinition.For<StockReservationRow>(InventoryM2ReadNames.Reservations, ProductionReadNames.Order, ReservationsAsync).WithOpenField("orderNo"))
        .ExtendRecord(
            InventoryReadNames.Item,
            related:
            [
                new RelatedList("production-orders", ProductionReadNames.OrderList, "itemNo", ManufacturingListReads.Labels("Production orders", "Tootmistellimused")),
                new RelatedList("reserved-for-production", InventoryM2ReadNames.Reservations, "itemNo", ManufacturingListReads.Labels("Reserved for production", "Tootmiseks reserveeritud")),
            ]);

    private static TypedError Refusal(string code, string message, string field, string rule) => new(code, message, field, rule);

    // ---- the WIP entries ------------------------------------------------------------------------------------------------

    private static string? WipEntryKey(StreamId stream, Event e) =>
        stream.Category == ProductionStreams.OrderCategory || stream.Category == ProductionStreamsM2.CostLogCategory
        || stream.Category == ProductionStreamsM2.VarianceCategory
            ? stream.Key
            : null;

    private static ProductionWipEntryRow? WipEntry(ProductionWipEntryRow? row, SyncFoldInput input) => input.Event switch
    {
        ProductionCostApplied applied => (row ?? new ProductionWipEntryRow(applied.OrderNo, "", ProductionOrderStatus.Released, false)) with { HasCost = true },
        ProductionVariancesSettled settled => (row ?? new ProductionWipEntryRow(settled.OrderNo, "", ProductionOrderStatus.Released, false)) with
        {
            Settled = (row?.Settled ?? 0m) + settled.Posted.Sum(v => v.Amount),
        },
        _ when input.After is ProductionOrderState order => new ProductionWipEntryRow(
            order.No,
            order.ItemNo,
            order.Status,
            row?.HasCost ?? false,
            row?.Settled ?? 0m,
            (row?.CancelledAfterRelease ?? false) || (input.Event is ProductionOrderCancelled && row?.Status == ProductionOrderStatus.Released)),
        _ => row,
    };

    private static string ClosedText(ProductionOrderStatus status) =>
        status is ProductionOrderStatus.Closed or ProductionOrderStatus.Cancelled ? "true" : "false";

    private static IReadOnlyList<ListIndexEntry> WipEntries(StreamId stream, ProductionWipEntryRow row)
    {
        if (!row.Listed)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var key = ListKeys.Number(row.OrderNo);
        return [new(company, key), new(ListKeys.Filter(company, "closed", ClosedText(row.Status)), key)];
    }

    // ---- shared figures -------------------------------------------------------------------------------------------------

    /// <summary>
    /// What an order's outputs took out of WIP (choice C14): the recognised value of actual-cost outputs, the standard
    /// credit of standard outputs, the variances settled, the abnormal loss and the reversal difference that is booked.
    /// </summary>
    internal static decimal Attributed(ProductionCostState state, ProductionVarianceState? settlements) =>
        Attributed(state, settlements?.Settlements.SelectMany(s => s.Posted).Sum(v => v.Amount) ?? 0m);

    /// <summary>As <see cref="Attributed(ProductionCostState, ProductionVarianceState?)"/>, with the settled total given.</summary>
    internal static decimal Attributed(ProductionCostState state, decimal settled) =>
        state.Outputs.Where(o => !o.Frozen).Sum(o => o.StandardCredit is null ? o.Recognised : o.Posted)
        + state.AbnormalLoss
        + state.ReversalDifferencePosted
        + settled;

    /// <summary>
    /// What the units taken by the order's output reversals cost beyond the values those outputs were posted at (#910), as of
    /// its last batch: in WIP while the order is open, booked once it is closed.
    /// </summary>
    internal static decimal ReversalDifference(ProductionCostState? state) => state?.Outputs.Sum(o => o.ReversalDifference) ?? 0m;

    private static async Task<T?> GetAsync<T>(ReadScope scope, StreamId stream, CancellationToken ct)
        where T : class =>
        (await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false))?.State as T;

    /// <summary>
    /// True while the order has cost to apply: the movement row after the cost stream's position exists, or a cost
    /// notice is unapplied (also while the cost stream does not exist yet and a movement row does).
    /// </summary>
    internal static async Task<bool> PendingAsync(ReadScope scope, string orderNo, long position, CancellationToken ct)
    {
        if (await scope.State.GetStateAsync(scope.Tenant, ProductionStreams.Movement(scope.Company, orderNo, position + 1), ct).ConfigureAwait(false) is not null)
        {
            return true;
        }

        return await GetAsync<CostInboxState>(scope, InventoryM2Streams.CostInbox(scope.Company, InventoryM2Streams.ProductionTarget(orderNo)), ct).ConfigureAwait(false)
            is { } inbox && inbox.Applied < inbox.Counter;
    }

    // ---- production.wip -------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>production.wip</c>: the open orders (or with <c>closed=true</c> the closed and cancelled ones) that have a cost
    /// stream, by order no. descending; per row its cost stream and pending reads (the settled variances are on the entry) and the
    /// item's description (once per distinct item): O(page) (MF181, PW57).
    /// </summary>
    private static async Task<QueryPage> WipAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        if (request.Filters.GetValueOrDefault("orderNo") is { } order)
        {
            var rows = new List<ProductionWipRow>();
            if (await GetAsync<ProductionWipEntryRow>(scope, StreamId.For(WipEntryCategory, scope.CompanyPrefix + order), ct).ConfigureAwait(false) is { Listed: true } entry
                && await WipRowAsync(scope, entry, items, ct).ConfigureAwait(false) is { } one)
            {
                rows.Add(one);
            }

            return QueryPaging.Page(rows, r => r.Id, request);
        }

        var closed = request.Filters.GetValueOrDefault("closed") == "true" ? "true" : "false";
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var scan = new ListIndexScan(ListKeys.Filter(ListKeys.Company(scope.Company), "closed", closed), request.Sort?.Descending ?? true)
        {
            Keep = searching ? r => r.State is ProductionWipEntryRow e && ListKeys.SearchMatches(request.Search, e.OrderNo, e.ItemNo) : null,
        };
        var page = await scope.PageAsync(request, WipIndex, scan, ct).ConfigureAwait(false);
        var built = new Dictionary<string, ProductionWipRow?>(StringComparer.Ordinal);
        foreach (var entry in page.Rows.Select(r => (ProductionWipEntryRow)r.State))
        {
            built[entry.OrderNo] = await WipRowAsync(scope, entry, items, ct).ConfigureAwait(false);
        }

        return new QueryPage([.. page.Rows.Select(r => built[((ProductionWipEntryRow)r.State).OrderNo]).OfType<object>()], page.Next);
    }

    private static async Task<ProductionWipRow?> WipRowAsync(ReadScope scope, ProductionWipEntryRow entry, Dictionary<string, ItemState?> items, CancellationToken ct)
    {
        // An order released but not yet costed has no cost stream: it is listed at 0.00 (#596, decision 92).
        var state = await ProductionCostRows.GetAsync(scope, entry.OrderNo, ct).ConfigureAwait(false);
        var charged = state?.Charged ?? 0m;
        var attributed = state is null ? 0m : Attributed(state, entry.Settled);
        var pending = await PendingAsync(scope, entry.OrderNo, state?.Position ?? 0, ct).ConfigureAwait(false);
        var item = entry.ItemNo.Length > 0 ? await ProductionOrderReads.ItemAsync(scope, items, entry.ItemNo, ct).ConfigureAwait(false) : null;
        return new ProductionWipRow(entry.OrderNo, entry.OrderNo, entry.ItemNo, item?.Description, entry.Status, charged, attributed, charged - attributed, ReversalDifference(state), pending);
    }

    // ---- production.wip-reconciliation ----------------------------------------------------------------------------------

    /// <summary>
    /// An order's WIP on the company's WIP accounts: the sum of the lines that carry its production reference, read by that
    /// reference (manufacturing.md E89, ADR 0039), so a page reads only its orders' entries. Refused
    /// <c>production.wip-reconciliation-too-large</c> when the order has more such entries on an account than
    /// <see cref="ProductionReadOptions.MaxLedgerPages"/> pages of explain read (E90).
    /// </summary>
    private static async Task<decimal> LedgerWipAsync(ReadScope scope, IReadOnlyList<string> accounts, string order, int maxPages, CancellationToken ct)
    {
        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System));
        var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order);
        var total = 0m;
        foreach (var account in accounts)
        {
            var target = new BalanceTarget(Account: account, CostObject: reference);
            var explanation = await scope.Explain.ExplainAsync(context, new ExplainRequest(target, 1) { NameAccounts = false }, ct).ConfigureAwait(false);
            if (explanation is null)
            {
                continue;
            }

            if (explanation.EntryCount > (long)maxPages * ExplainRequest.MaxEntriesLimit)
            {
                // More entries than the reconciliation reads for one order: refuse rather than show a total it did not check.
                throw new QueryRefusedException(new TypedError(
                    ProductionErrors.WipReconciliationTooLarge,
                    $"Production order {order} has more entries on WIP account {account} than the reconciliation reads.",
                    null,
                    "wip-reconciliation-complete",
                    args: ErrorArgs.Of(("order", order), ("account", account))));
            }

            total += explanation.Amount;
        }

        return total;
    }

    /// <summary>
    /// Builds the O(1) reconciliation summary across the company's WIP accounts (#538): WIP account balance,
    /// Σ referenced ledger WIP, and unreferenced difference, with a warning and explain target when any WIP account has
    /// lines without a cost object.
    /// </summary>
    private static async Task<WipReconciliationSummary> WipSummaryAsync(ReadScope scope, IReadOnlyList<string> accounts, CancellationToken ct)
    {
        if (accounts.Count == 0)
        {
            return new WipReconciliationSummary(0m, 0m, 0m, [], []);
        }

        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System));
        var byAccount = await scope.Explain.AccountCostObjectBalancesAsync(context, accounts, ct).ConfigureAwait(false);
        var ordered = accounts.OrderBy(a => a, StringComparer.Ordinal).ToArray();
        var accountRows = new List<WipReconciliationAccountSummary>(ordered.Length);
        var warnings = new List<TypedError>();
        var totalBalance = 0m;
        var totalReferenced = 0m;
        foreach (var account in ordered)
        {
            var bal = byAccount.GetValueOrDefault(account) ?? new AccountCostObjectBalance(account, 0m, 0m);
            totalBalance += bal.Total;
            totalReferenced += bal.Referenced;
            accountRows.Add(new WipReconciliationAccountSummary(
                account,
                bal.Total,
                bal.Referenced,
                bal.Unreferenced,
                new BalanceTarget(Account: account, WithoutCostObject: true)));
            if (bal.Unreferenced != 0m)
            {
                var amount = bal.Unreferenced.ToString("0.00", CultureInfo.InvariantCulture);
                warnings.Add(new TypedError(
                    ProductionErrors.WipUnreferencedBalance,
                    $"WIP account {account} has {amount} on lines without a production reference.",
                    null,
                    "wip-unreferenced-balance",
                    null,
                    ErrorArgs.Of(("account", account), ("balance", amount))));
            }
        }

        return new WipReconciliationSummary(totalBalance, totalReferenced, totalBalance - totalReferenced, accountRows, warnings);
    }

    /// <summary>
    /// <c>production.wip-reconciliation</c>: every order of the WIP index (open and closed) by order no. descending, the
    /// ledger side read per order by its production reference (PW54–PW57, E89, E90); <c>differenceOnly=true</c> is a
    /// filtering scan. Returns <see cref="WipReconciliationSummary"/> alongside the page (#538).
    /// </summary>
    private static async Task<QueryPage> WipReconciliationAsync(ReadScope scope, QueryRequest request, ProductionReadOptions options, CancellationToken ct)
    {
        var uses = await GetAsync<ManufacturingAccountUsesRow>(scope, ManufacturingStreams.AccountUses(scope.Company), ct).ConfigureAwait(false);
        IReadOnlyList<string> accounts = [.. (uses?.WipAccounts ?? []).Distinct(StringComparer.Ordinal)];
        var summary = await WipSummaryAsync(scope, accounts, ct).ConfigureAwait(false);

        async Task<WipReconciliationRow?> RowAsync(ProductionWipEntryRow entry, CancellationToken token)
        {
            // An order without a cost stream yet: charged and attributed 0.00, the ledger as for any order (#596).
            var state = await ProductionCostRows.GetAsync(scope, entry.OrderNo, token).ConfigureAwait(false);
            var charged = state?.Charged ?? 0m;
            var attributed = state is null ? 0m : Attributed(state, entry.Settled);
            var wip = await LedgerWipAsync(scope, accounts, entry.OrderNo, options.MaxLedgerPages, token).ConfigureAwait(false);
            return new WipReconciliationRow(entry.OrderNo, entry.OrderNo, wip, charged, attributed, wip - (charged - attributed));
        }

        if (request.Filters.GetValueOrDefault("orderNo") is { } one)
        {
            var row = await GetAsync<ProductionWipEntryRow>(scope, StreamId.For(WipEntryCategory, scope.CompanyPrefix + one), ct).ConfigureAwait(false) is { Listed: true } entry
                ? await RowAsync(entry, ct).ConfigureAwait(false)
                : null;
            var singlePage = QueryPaging.Page(row is null || (request.Filters.GetValueOrDefault("differenceOnly") == "true" && row.Difference == 0m) ? [] : new[] { row }, r => r.Id, request);
            return singlePage with { Summary = summary };
        }

        var differenceOnly = request.Filters.GetValueOrDefault("differenceOnly") == "true";
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var built = new Dictionary<string, WipReconciliationRow?>(StringComparer.Ordinal);
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? true)
        {
            Keep = searching ? r => r.State is ProductionWipEntryRow e && ListKeys.SearchMatches(request.Search, e.OrderNo) : null,
            KeepAsync = differenceOnly
                ? async (r, token) =>
                {
                    var entry = (ProductionWipEntryRow)r.State;
                    var row = await RowAsync(entry, token).ConfigureAwait(false);
                    built[entry.OrderNo] = row;
                    return row is { Difference: not 0m };
                }
                : null,
        };
        var page = await scope.PageAsync(request, WipIndex, scan, ct).ConfigureAwait(false);
        foreach (var entry in page.Rows.Select(r => (ProductionWipEntryRow)r.State))
        {
            if (!built.ContainsKey(entry.OrderNo))
            {
                built[entry.OrderNo] = await RowAsync(entry, ct).ConfigureAwait(false);
            }
        }

        return new QueryPage([.. page.Rows.Select(r => built[((ProductionWipEntryRow)r.State).OrderNo]).OfType<object>()], page.Next, summary);
    }

    // ---- production.unit-costs ------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>production.unit-costs</c>: the output units of one order (<c>orderNo</c> required), with the output posting's
    /// number and date, where each unit is now and the customer's name: O(outputs of the order). A reversed output costs
    /// nothing any more; the row of one that leaves a reversal difference says when it was reversed and how much (#910).
    /// </summary>
    private static async Task<QueryPage> UnitCostsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        if (request.Filters.GetValueOrDefault("orderNo") is not { Length: > 0 } order)
        {
            throw new QueryRefusedException(Refusal("query.parameter-required", "production.unit-costs names its order: give orderNo.", "orderNo", "unit-costs-name-order"));
        }

        var rows = new List<ProductionUnitCostRow>();
        if (await ProductionCostRows.GetAsync(scope, order, ct).ConfigureAwait(false) is not { } state)
        {
            return QueryPaging.Page(rows, r => r.Id, request);
        }

        var documents = new Dictionary<long, ProductionMovementRow?>();
        var customers = new Dictionary<Guid, string?>();
        foreach (var o in state.Outputs.Where(o => !o.Reversed || OutputReversals.HasDifference(o)))
        {
            if (!documents.TryGetValue(o.Version, out var movement))
            {
                movement = await GetAsync<ProductionMovementRow>(scope, ProductionStreams.Movement(scope.Company, state.OrderNo, o.Version), ct).ConfigureAwait(false);
                documents[o.Version] = movement;
            }

            var standard = o.StandardCredit?.Total;
            var where = o.Reversed ? default : await WhereAsync(scope, o, ct).ConfigureAwait(false);
            string? customerName = null;
            if (where.CustomerId is { } customer)
            {
                if (!customers.TryGetValue(customer, out customerName))
                {
                    customerName = (await GetAsync<CustomerState>(scope, SalesStreams.Customer(scope.Company, customer), ct).ConfigureAwait(false))?.Name;
                    customers[customer] = customerName;
                }
            }

            rows.Add(new ProductionUnitCostRow(
                string.Create(CultureInfo.InvariantCulture, $"{state.OrderNo}:{o.Version:D10}:{o.Line:D4}"),
                state.OrderNo,
                o.Version,
                o.Line,
                movement?.DocumentNo ?? "",
                o.Date ?? movement?.PostingDate,
                o.ItemNo,
                o.Lot,
                o.Serial,
                o.Quantity,
                o.Reversed ? 0m : o.Direct.Total,
                o.Reversed ? 0m : o.Shared.Total,
                o.Reversed ? 0m : o.Attributed.Total,
                standard,
                standard is { } s ? o.Attributed.Total - s : null,
                standard is null ? null : o.Variances,
                o.Reversed ? 0m : o.Recognised,
                o.Reversed ? o.ReversalDifference : null,
                o.ReversedOn,
                where.OnHand,
                where.ShipmentNo,
                where.ShipmentNo is null ? null : OrderReadNames.SalesShipment,
                customerName,
                where.CustomerId));
        }

        return QueryPaging.Page(rows, r => r.Id, request);
    }

    /// <summary>
    /// Where an output unit is now (MF177): a serial out of stock was sold by the last outbound take of its layer that
    /// names a party (the shipment and its customer); a serial in stock, or an output without a serial, is on hand.
    /// </summary>
    private static async Task<(bool OnHand, string? ShipmentNo, Guid? CustomerId)> WhereAsync(ReadScope scope, ProductionOutputCost output, CancellationToken ct)
    {
        if (output.Serial is not { } serial || output.Stock is not { } stock)
        {
            return (true, null, null);
        }

        if (await GetAsync<StockSerialState>(scope, InventoryStreams.Serial(scope.Company, stock.ItemNo, serial), ct).ConfigureAwait(false) is not { InStock: false })
        {
            return (true, null, null);
        }

        var layer = await GetAsync<CostLayerState>(scope, InventoryM2Streams.CostLayer(scope.Company, stock.ItemNo, stock.LocationCode, stock.Version, stock.Line), ct).ConfigureAwait(false);
        for (var n = layer?.Takes ?? 0; n >= 1; n--)
        {
            if (await GetAsync<CostTakeState>(scope, InventoryM2Streams.CostTake(scope.Company, stock.ItemNo, stock.LocationCode, stock.Version, stock.Line, n), ct).ConfigureAwait(false) is not { } take
                || await GetAsync<StockMovementRow>(scope, InventoryStreams.Movement(scope.Company, take.Take.ItemNo, take.Take.LocationCode, take.Take.Version), ct).ConfigureAwait(false) is not { } movement
                || take.Take.Line < 1 || take.Take.Line > movement.Lines.Count)
            {
                continue;
            }

            if (movement.Lines[take.Take.Line - 1].Party is { } party)
            {
                return (false, movement.DocumentNo, Guid.TryParse(party.Id, out var id) ? id : null);
            }
        }

        return (false, null, null);
    }

    // ---- production.fixed-overhead-actual -------------------------------------------------------------------------------

    /// <summary>The net movement of a fixed rule's expense accounts in a month, per account, with its dimension filter.</summary>
    internal static Task<IReadOnlyList<(string Account, decimal Amount)>> ActualAsync(ReadScope scope, OverheadRuleVersion version, DateOnly period, CancellationToken ct) =>
        ActualAsync(
            scope.Explain,
            new CommandContext(scope.Tenant, scope.Company, new Actor("read", ActorKind.System)),
            async (id, token) => (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.DimensionSet(scope.Company, id), token).ConfigureAwait(false))?.State as DimensionSetState,
            version,
            period,
            ct);

    /// <summary>The same, over an explain service and a dimension set lookup (the worker's).</summary>
    internal static async Task<IReadOnlyList<(string Account, decimal Amount)>> ActualAsync(
        IExplainService explain,
        CommandContext context,
        Func<long, CancellationToken, Task<DimensionSetState?>> dimensionSet,
        OverheadRuleVersion version,
        DateOnly period,
        CancellationToken ct)
    {
        var end = period.AddMonths(1).AddDays(-1);
        var sets = new Dictionary<long, bool>();
        var result = new List<(string, decimal)>();
        foreach (var account in version.ExpenseAccounts ?? [])
        {
            var amount = 0m;
            long? after = null;
            for (var page = 0; page < 1000; page++)
            {
                var request = new ExplainRequest(new BalanceTarget(Account: account, From: period, To: end, ClosingEntries: ClosingEntries.Exclude), ExplainRequest.MaxEntriesLimit, after) { NameAccounts = false };
                var explanation = await explain.ExplainAsync(context, request, ct).ConfigureAwait(false);
                if (explanation is null)
                {
                    break;
                }

                if (version.ExpenseFilter is not { } filter)
                {
                    amount = explanation.Amount;
                    break;
                }

                foreach (var entry in explanation.Entries)
                {
                    foreach (var line in entry.Lines.Select(l => l.Line).Where(l => l.Account == account && l.Ledger is null))
                    {
                        var id = line.Dimensions.DimensionSetId;
                        if (!sets.TryGetValue(id, out var matches))
                        {
                            var set = id == 0 ? null : await dimensionSet(id, ct).ConfigureAwait(false);
                            matches = set is not null && set.Values.Contains(filter);
                            sets[id] = matches;
                        }

                        if (matches)
                        {
                            amount += line.Amount.Amount;
                        }
                    }
                }

                if (!explanation.Truncated || explanation.Entries.Count == 0)
                {
                    break;
                }

                after = explanation.Entries[^1].Sequence;
            }

            result.Add((account, amount));
        }

        return result;
    }

    private static async Task<QueryPage> FixedOverheadActualAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var code = request.Filters.GetValueOrDefault("ruleCode");
        if (code is null || !ManufacturingRules.IsCode(code) || Period(request.Filters.GetValueOrDefault("period")) is not { } period)
        {
            return QueryPaging.Page(Array.Empty<FixedOverheadActualRow>(), r => r.Id, request);
        }

        var rule = await GetAsync<OverheadRuleState>(scope, ManufacturingStreams.OverheadRule(scope.Company, code), ct).ConfigureAwait(false);
        if (FixedOverhead.Version(rule, period) is not { Behaviour: OverheadBehaviour.Fixed } version)
        {
            return QueryPaging.Page(Array.Empty<FixedOverheadActualRow>(), r => r.Id, request);
        }

        var settled = await GetAsync<FixedOverheadSettlementState>(scope, ProductionStreamsM2.FixedOverhead(scope.Company, code, period), ct).ConfigureAwait(false);
        var rows = (await ActualAsync(scope, version, period, ct).ConfigureAwait(false))
            .Select(a => new FixedOverheadActualRow($"{code}:{FixedOverhead.Text(period)}:{a.Account}", code, period, a.Account, a.Amount, settled?.ActualFixedOverhead))
            .ToArray();
        return QueryPaging.Page(rows, r => r.Id, request);
    }

    /// <summary>A month given as <c>yyyy-MM</c> (as shipped) or as any day <c>yyyy-MM-dd</c> of it (decision 13).</summary>
    private static DateOnly? Period(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day) ? FixedOverhead.Month(day)
        : DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month) ? month
        : null;

    // ---- production.absorption ------------------------------------------------------------------------------------------

    private static readonly string[] AbsorptionFilters = ["workCenterCode", "ruleCode"];

    private sealed record KeyedAbsorption(string Key, ProductionAbsorptionRow Row);

    private static int MonthIndex(DateOnly month) => (month.Year * 12) + month.Month - 1;

    /// <summary>
    /// <c>production.absorption</c> (PW60–PW64): one row per month and work center, and per month and fixed overhead rule
    /// with hours or a settlement, over the <c>period</c> range (default the month of today and the eleven before it, at
    /// most 120 months), period descending; in a month the work center rows by code, then the fixed rule rows by code.
    /// With <c>ruleCode</c> only that rule's fixed rows.
    /// </summary>
    private static async Task<QueryPage> AbsorptionAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        foreach (var name in request.Filters.Keys)
        {
            if (!AbsorptionFilters.Contains(name, StringComparer.Ordinal))
            {
                throw new QueryRefusedException(Refusal("query.unknown-filter", $"production.absorption has no filter {name}; give the period as periodFrom and periodTo.", name, "absorption-filters"));
            }
        }

        var range = request.Ranges.GetValueOrDefault("period");
        var first = FixedOverhead.Month(range?.From ?? FixedOverhead.Month(scope.Today).AddMonths(-11));
        var last = FixedOverhead.Month(range?.To ?? scope.Today);
        if (MonthIndex(last) - MonthIndex(first) + 1 > MaxMonths)
        {
            throw new QueryRefusedException(new TypedError(
                "query.invalid-filter",
                $"production.absorption reads at most {MaxMonths} months; give a shorter period.",
                "periodFrom",
                "absorption-period-limit",
                args: ErrorArgs.Of(("max", MaxMonths.ToString(CultureInfo.InvariantCulture)))));
        }

        var rows = new List<KeyedAbsorption>();
        if (last < first)
        {
            return QueryPaging.Page(rows, r => r.Key, request);
        }

        string Key(DateOnly month, int kind, string code) =>
            ListKeys.Join((999_999 - MonthIndex(month)).ToString("D6", CultureInfo.InvariantCulture), kind.ToString(CultureInfo.InvariantCulture), code);

        var workCenter = request.Filters.GetValueOrDefault("workCenterCode");
        var ruleCode = request.Filters.GetValueOrDefault("ruleCode");
        if (ruleCode is null)
        {
            // The work center rows: the absorption rows of the months in key order ({company}:{yyyy-MM}:{work center}).
            string? after = $"{scope.Company.Value:D}:{first:yyyy-MM}";
            var done = false;
            while (!done)
            {
                var page = await scope.State.ListStatesAsync(scope.Tenant, ProductionStreamsM2.AbsorptionCategory, scope.CompanyPrefix, after, 500, ct).ConfigureAwait(false);
                foreach (var state in page)
                {
                    var row = (WorkCenterAbsorptionRow)state.State;
                    if (FixedOverhead.Month(row.Period) > last)
                    {
                        done = true;
                        break;
                    }

                    if (workCenter is null || row.WorkCenterCode == workCenter)
                    {
                        var month = FixedOverhead.Month(row.Period);
                        rows.Add(new KeyedAbsorption(Key(month, 0, row.WorkCenterCode), new ProductionAbsorptionRow(
                            $"{FixedOverhead.Text(month)}:{row.WorkCenterCode}", month, row.WorkCenterCode, null, row.Hours, row.Labour, row.Machine, row.Overhead, null, null, null, null, null)));
                    }
                }

                done |= page.Count < 500;
                after = page.Count > 0 ? page[^1].Stream.Key : after;
            }
        }

        // The fixed rule rows: per fixed rule and month with hours or a settlement.
        IEnumerable<string> keys = ruleCode is not null
            ? [ManufacturingStreams.OverheadRule(scope.Company, ruleCode).Key]
            : (await GetAsync<RecordKeys>(scope, ManufacturingStreams.OverheadRuleDirectory(scope.Company), ct).ConfigureAwait(false))?.Keys ?? [];
        foreach (var key in keys)
        {
            if (await GetAsync<OverheadRuleState>(scope, StreamId.For(ManufacturingStreams.OverheadRuleCategory, key), ct).ConfigureAwait(false) is not { } rule
                || !rule.Versions.Any(v => v.Behaviour == OverheadBehaviour.Fixed))
            {
                continue;
            }

            for (var month = first; month <= last; month = month.AddMonths(1))
            {
                var version = FixedOverhead.Version(rule, month);
                var fixedMonth = version is { Behaviour: OverheadBehaviour.Fixed };
                if (workCenter is not null && version?.WorkCenterCode != workCenter)
                {
                    continue;
                }

                var hoursRow = await GetAsync<FixedOverheadHoursRow>(scope, ProductionStreamsM2.FixedOverheadHours(scope.Company, rule.Code, month), ct).ConfigureAwait(false);
                var settled = await GetAsync<FixedOverheadSettlementState>(scope, ProductionStreamsM2.FixedOverhead(scope.Company, rule.Code, month), ct).ConfigureAwait(false);
                if (hoursRow is null && settled is null)
                {
                    continue;
                }

                var hasCorrectionsOrReturns = (hoursRow?.Corrections is { Count: > 0 }) || (settled?.Returns is { Count: > 0 });
                if (!fixedMonth && !hasCorrectionsOrReturns && settled?.Reductions.Any(r => r.Amount != 0m) != true)
                {
                    continue;
                }

                var (hours, atRate, orders) = fixedMonth ? FixedOverhead.Hours(hoursRow) : (0m, 0m, Array.Empty<FixedOverheadReduction>());
                decimal? actual = fixedMonth ? (await ActualAsync(scope, version!, month, ct).ConfigureAwait(false)).Sum(a => a.Amount) : null;
                var carried = atRate - (settled?.Reductions.Sum(r => r.Amount) ?? 0m);
                var warnings = new List<TypedError>();
                if (fixedMonth && settled is not null && actual is { } actualVal && settled.ActualFixedOverhead != actualVal)
                {
                    warnings.Add(new TypedError(
                        ProductionErrors.OverheadActualChanged,
                        string.Create(CultureInfo.InvariantCulture, $"The fixed overhead of {rule.Code} for {FixedOverhead.Text(month)} is {actualVal} now; the settlement used {settled.ActualFixedOverhead}."),
                        "actualFixedOverhead",
                        "settlement-on-current-actual",
                        new SuggestedCommand(ManufacturingRules.Name<SettleFixedOverhead>(), $"Settle {rule.Code} for {FixedOverhead.Text(month)} again."),
                        ErrorArgs.Of(("rule", rule.Code), ("period", FixedOverhead.Text(month)))));
                }

                var returns = await ReturnsAsync(scope, rule.Code, hoursRow, ct).ConfigureAwait(false);
                var settlement = settled is null
                    ? (fixedMonth || returns.Count > 0 ? "not-settled" : null)
                    : (fixedMonth && (settled.Hours != hours || !FixedOverhead.SameOrderHours(settled, orders)))
                        || (!fixedMonth && settled.Reductions.Any(r => r.Amount != 0m))
                        || !FixedOverhead.SameReturns(settled.Returns, returns) ? "stale"
                    : fixedMonth && actual is { } act && settled.ActualFixedOverhead != act ? "actual-changed"
                    : "settled";
                var correctedHours = hoursRow?.Corrections?.Sum(c => c.Hours) ?? 0m;
                var correctedOverhead = hoursRow?.Corrections?.Sum(c => c.Amount) ?? 0m;
                var settledReturns = settled?.Returns ?? [];
                var returnedReduction = settledReturns.Sum(r => r.Amount);
                IReadOnlyList<FixedOverheadAbsorptionReturn>? returnsByMonth = settledReturns.Count == 0
                    ? null
                    : [.. settledReturns
                        .GroupBy(r => r.OriginalPeriod)
                        .OrderBy(g => g.Key)
                        .Select(g => new FixedOverheadAbsorptionReturn(g.Key, g.Sum(x => x.CorrectedHours), g.Sum(x => x.Amount)))];
                rows.Add(new KeyedAbsorption(Key(month, 1, rule.Code), new ProductionAbsorptionRow(
                    $"{rule.Code}:{FixedOverhead.Text(month)}",
                    month,
                    version?.WorkCenterCode,
                    rule.Code,
                    hours,
                    0m,
                    0m,
                    carried,
                    fixedMonth ? version!.NormalCapacityHours : null,
                    actual,
                    actual is { } aVal ? aVal - carried : null,
                    settlement,
                    warnings.Count == 0 ? null : warnings,
                    correctedHours,
                    correctedOverhead,
                    returnedReduction,
                    returnsByMonth)));
            }
        }

        var paged = QueryPaging.Page(rows, r => r.Key, request);
        return new QueryPage([.. paged.Rows.Select(r => (object)((KeyedAbsorption)r).Row)], paged.Next);
    }

    /// <summary>
    /// The returns a month's settlement would make now (#623, decision 97), as <see cref="FixedOverhead.Returns(FixedOverheadHoursRow?, Func{DateOnly, FixedOverheadHoursRow?}, Func{DateOnly, FixedOverheadSettlementState?}, int)"/>
    /// over the rows and settlements of the months from the earliest original month on, read first.
    /// </summary>
    private static async Task<IReadOnlyList<FixedOverheadReturn>> ReturnsAsync(ReadScope scope, string rule, FixedOverheadHoursRow? row, CancellationToken ct)
    {
        if (row?.Corrections is not { Count: > 0 } corrections)
        {
            return [];
        }

        var rows = new Dictionary<DateOnly, FixedOverheadHoursRow?>();
        var settlements = new Dictionary<DateOnly, FixedOverheadSettlementState?>();
        for (var month = corrections.Min(c => c.OriginalPeriod); month < row.Period; month = month.AddMonths(1))
        {
            rows[month] = await GetAsync<FixedOverheadHoursRow>(scope, ProductionStreamsM2.FixedOverheadHours(scope.Company, rule, month), ct).ConfigureAwait(false);
            settlements[month] = await GetAsync<FixedOverheadSettlementState>(scope, ProductionStreamsM2.FixedOverhead(scope.Company, rule, month), ct).ConfigureAwait(false);
        }

        var decimals = (await GetAsync<CompanyState>(scope, FinanceStreams.Company(scope.Company), ct).ConfigureAwait(false))?.BaseCurrencyDecimals ?? 2;
        return FixedOverhead.Returns(row, m => rows.GetValueOrDefault(m), m => settlements.GetValueOrDefault(m), decimals);
    }

    // ---- stock.reservations ---------------------------------------------------------------------------------------------

    private static string LotKey(string? lot) => lot ?? "";

    /// <summary>
    /// The entries of a reservation row: one per lot with a quantity, under its order (in component line order, then lot)
    /// and under its item (location, creation sequence, lot).
    /// </summary>
    private static IReadOnlyList<ListIndexEntry> ReservationEntries(StreamId stream, ReservationState r)
    {
        var company = ListKeys.Company(stream);
        var entries = new List<ListIndexEntry>();
        foreach (var lot in ReservedLots(r))
        {
            entries.Add(new(ListKeys.Filter(company, "order", r.OrderNo), OrderReservationKey(r, lot)));
            entries.Add(new(ListKeys.Filter(company, "item", r.ItemNo), ItemReservationKey(r, lot)));
        }

        return entries;
    }

    /// <summary>The lots of a reservation row that hold a quantity (null: no lot), each once.</summary>
    private static IEnumerable<string?> ReservedLots(ReservationState r) =>
        r.Lots.Where(l => l.Quantity != 0m).Select(l => l.Lot).Distinct(StringComparer.Ordinal);

    /// <summary>
    /// A reservation lot's key under its order: line, location (a line reserved at two locations has two rows) and lot.
    /// </summary>
    private static string OrderReservationKey(ReservationState r, string? lot) =>
        ListKeys.Join(r.ComponentLineNo.ToString("D6", CultureInfo.InvariantCulture), r.LocationCode, LotKey(lot));

    /// <summary>A reservation lot's key under its item: location, creation sequence and lot.</summary>
    private static string ItemReservationKey(ReservationState r, string? lot) =>
        ListKeys.Join(r.LocationCode, r.CreationSequence.ToString("D19", CultureInfo.InvariantCulture), LotKey(lot));

    /// <summary>
    /// <c>stock.reservations</c> (registered by Manufacturing over Inventory's reservation rows): one row per lot of a
    /// reservation, by <c>orderNo</c> (in line order) or by <c>itemNo</c> (location, creation sequence, lot): O(page).
    /// </summary>
    private static async Task<QueryPage> ReservationsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var order = request.Filters.GetValueOrDefault("orderNo");
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        if (order is null && item is null)
        {
            throw new QueryRefusedException(Refusal("query.parameter-required", "stock.reservations names its order or item: give orderNo or itemNo.", "orderNo", "reservations-name-order"));
        }

        var partition = order is not null ? ListKeys.Filter(company, "order", order) : ListKeys.Filter(company, "item", item!);
        var checks = (order is not null && item is not null) || location is not null;
        var scan = new ListIndexScan(partition, request.Sort?.Descending ?? false)
        {
            Keep = checks ? r => r.State is ReservationState s && (item is null || s.ItemNo == item) && (location is null || s.LocationCode == location) : null,
        };
        var page = await scope.PageAsync(request, ReservationIndex, scan, ct).ConfigureAwait(false);
        var rows = new List<object>();
        for (var i = 0; i < page.Rows.Count; i++)
        {
            // The row's lot is the one of the state's lots whose entry this is: the state's own lot, matched on the key it
            // was listed at (never parsed back out of the key).
            var s = (ReservationState)page.Rows[i].State;
            var sortKey = i < page.SortKeys.Count ? page.SortKeys[i] : null;
            Func<ReservationState, string?, string> keyOf = order is not null ? OrderReservationKey : ItemReservationKey;
            var lots = ReservedLots(s).ToList();
            var lot = lots.FirstOrDefault(l => keyOf(s, l) == sortKey, lots.FirstOrDefault());
            var quantity = s.Lots.Where(l => l.Lot == lot).Sum(l => l.Quantity);
            rows.Add(new StockReservationRow($"{s.OrderNo}:{s.ComponentLineNo}:{s.LocationCode}:{LotKey(lot)}", s.ItemNo, s.LocationCode, s.OrderNo, s.ComponentLineNo, lot, quantity, s.CreationSequence));
        }

        return new QueryPage(rows, page.Next);
    }
}
