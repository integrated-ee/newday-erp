using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The cycle reads (docs/specs/manufacturing.md, "Cyclic production (M3b)", "Read models"): <c>cost.cycles</c>
/// (<c>?period</c>), each current cycle with activity in the month and its settlement status, and <c>cost.cycle</c>
/// (<c>?key&amp;period</c>), a cycle's system: its member streams' equations and solutions, its orders' cycle output values,
/// or, for a loop cut by standard items, their information-only actual unit cost (decision 40). Read over committed state
/// through the same pure code as the settlement and the close blocker.
/// </summary>
internal static class CycleReads
{
    /// <summary>The entity the rows describe.</summary>
    private const string Entity = "production-cycle";

    public static void Register(IModuleBuilder builder, CycleSettlementOptions options) => builder
        .Query(QueryDefinition.For<CostCycleRow>(InventoryM3bReadNames.Cycles, Entity, (scope, request, ct) => CyclesAsync(scope, request, options.ReadAllLineValues, ct)))
        .Query(QueryDefinition.For<CostCycleSystemRow>(InventoryM3bReadNames.Cycle, Entity, (scope, request, ct) => CycleAsync(scope, request, options.ReadAllLineValues, ct)))
        .Query(QueryDefinition.For<CycleChangedMemberRow>(InventoryM3bReadNames.CycleChangedMembers, InventoryReadNames.Item, ChangedMembersAsync));

    /// <summary>
    /// The members whose costing method was changed before that was refused (#979), with what the account and the layers say (#983). An item
    /// stays listed when the two agree: goods taken since the change can have been charged too much.
    /// </summary>
    private static async Task<QueryPage> ChangedMembersAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = scope.Company;
        var rows = await ReadAsync(scope, InventoryM3bReadNames.CycleChangedMembers, reads =>
        {
            var list = new List<CycleChangedMemberRow>();
            foreach (var (cycle, item) in Cycles.Of(company, reads).SelectMany(c => c.Members.Select(m => (c.Key, m))).OrderBy(x => x.m, StringComparer.Ordinal))
            {
                if (ManufacturingRules.Method(company, item, reads) != CostingMethod.Fifo
                    || reads.Get<MethodChangeState>(InventoryStreams.MethodChange(company, item))?.Change is not { } change)
                {
                    continue;
                }

                var locations = reads.Get<StockDirectoryRow>(InventoryStreams.Directory(company))?.Entries.Where(e => e.ItemNo == item).Select(e => e.LocationCode) ?? [];
                foreach (var location in locations.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
                {
                    var cost = reads.Get<CostState>(InventoryStreams.Cost(company, item, location));
                    var stock = reads.Get<StockState>(InventoryStreams.Stock(company, item, location));
                    var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, InventoryM2Streams.StockTarget(item, location)));
                    var pending = (cost?.Position ?? 0) < (stock?.Version ?? 0) || cost?.Forwarding is { Count: > 0 } || inbox?.Applied < inbox?.Counter;
                    var account = (stock?.Value ?? 0m) + (cost?.AdjustmentTotal ?? 0m);
                    var layers = (cost?.Layers ?? []).Sum(l => l.ValueLeft + (reads.Get<CostLayerState>(InventoryM2Streams.CostLayer(company, item, location, l.Version, l.Line))?.RevaluationLeft ?? 0m));
                    list.Add(new CycleChangedMemberRow(ListKeys.Join(item, location), item, location, cycle, change.PostingDate, account, layers, pending ? null : account - layers, pending));
                }
            }

            return list;
        }, ct).ConfigureAwait(false);
        return QueryPaging.Page(rows, r => r.Id, request);
    }

    private static async Task<QueryPage> CyclesAsync(ReadScope scope, QueryRequest request, bool readAll, CancellationToken ct)
    {
        var start = Month(scope, request);
        var company = scope.Company;
        var rows = await ReadAsync(scope, InventoryM3bReadNames.Cycles, reads =>
        {
            var list = new List<CostCycleRow>();
            foreach (var cycle in Cycles.Of(company, reads))
            {
                if (start < CycleMembers.MonthStart(cycle.FormedOn))
                {
                    continue;
                }

                var status = CycleSettlement.StatusOf(company, cycle, start, reads, checkPrevious: true, readAll: readAll);
                if (!status.System.Activity && status.Settlement is null)
                {
                    continue;
                }

                list.Add(new CostCycleRow(
                    cycle.Key + ":" + status.Period,
                    cycle.Key,
                    string.Join(", ", cycle.Members),
                    status.Value,
                    status.Settlement?.Basis,
                    status.Period));
            }

            return list;
        }, ct).ConfigureAwait(false);
        return QueryPaging.Page(rows, r => r.Id, request);
    }

    private static async Task<QueryPage> CycleAsync(ReadScope scope, QueryRequest request, bool readAll, CancellationToken ct)
    {
        var start = Month(scope, request);
        var key = request.Filters.TryGetValue("key", out var k) ? k : "";
        var company = scope.Company;
        var rows = await ReadAsync(scope, InventoryM3bReadNames.Cycle, reads =>
        {
            if (Cycles.Of(company, reads).FirstOrDefault(c => c.Key == key) is { } cycle)
            {
                return System(company, cycle, start, reads, readAll);
            }

            return Loop(company, key, start, reads);
        }, ct).ConfigureAwait(false);
        return QueryPaging.Page(rows, r => r.Id, request);
    }

    /// <summary>A cycle's rows: each member stream's equation and solution, then each order's cycle output values.</summary>
    private static List<CostCycleSystemRow> System(CompanyId company, ProductionCycle cycle, DateOnly start, IReadContext reads, bool readAll)
    {
        var status = CycleSettlement.StatusOf(company, cycle, start, reads, readAll: readAll);
        var system = status.System;
        var period = status.Period;
        var c = Solution(system, status.Settlement);
        var rows = new List<CostCycleSystemRow>();
        foreach (var stream in system.Streams)
        {
            var settled = reads.Get<CostCycleStreamState>(InventoryM3bStreams.CostCycleStream(company, stream.ItemNo, stream.LocationCode, period));
            var value = stream.Dropped ? null : c?[stream.Index];
            rows.Add(Row(
                "stream:" + stream.ItemNo + ":" + stream.LocationCode,
                "stream",
                cycle.Key,
                period,
                stream.ItemNo,
                stream.LocationCode) with
            {
                Quantity = stream.Quantity,
                KnownValue = stream.Known.Round(system.Decimals),
                Terms = string.Join("; ", stream.TermTexts),
                UnitCostFraction = value?.ToString(),
                UnitCost = value?.Round(6),
                StartValue = settled?.StartValue ?? stream.StartValue,
                ClosingValue = settled?.ClosingValue,
                DroppedOut = stream.Dropped,
            });
        }

        foreach (var order in system.Orders)
        {
            var outputs = order.Sharing.Concat(order.Returned).Where(o => o.IsCycle && o.Stream is not null)
                .GroupBy(o => o.Stream!.Value)
                .OrderBy(g => g.Key);
            foreach (var group in outputs)
            {
                var stream = system.Streams[group.Key];
                var value = c is null ? (decimal?)null : group.Aggregate(Rational.Zero, (a, o) => a + o.Value.Evaluate(c)).Round(system.Decimals);
                rows.Add(Row("order:" + order.OrderNo + ":" + stream.ItemNo + ":" + stream.LocationCode, "order", cycle.Key, period, stream.ItemNo, stream.LocationCode) with
                {
                    OrderNo = order.OrderNo,
                    Quantity = group.Sum(o => o.Cost.Quantity),
                    Terms = string.Join("; ", group.Select(o => o.Value.Text(system.Streams, system.Decimals))),
                    Value = value,
                });
            }
        }

        return rows;
    }

    /// <summary>The settlement's stored fractions, else the current solution (information); null when there is none.</summary>
    private static Rational?[]? Solution(CycleSystem system, CostCycleState? settlement)
    {
        if (settlement is not null)
        {
            return [.. system.Streams.Select(s => settlement.Solution.FirstOrDefault(x => x.ItemNo == s.ItemNo && x.LocationCode == s.LocationCode) is { } x ? (Rational?)Rational.Parse(x.UnitCostFraction) : null)];
        }

        return system.Pending is null ? CycleSettlement.Solve(system, null) : null;
    }

    /// <summary>
    /// A loop through <paramref name="key"/> cut by standard items (decision 40): the same system solved with the loop's
    /// items as unknowns and their actual inbound values (receipts at their stated values before PPV, outputs at their
    /// attributed actual); one row per standard item's stream with its actual unit cost, its standard and its variance
    /// in the period (PPV plus its outputs' variances). Nothing posts from it.
    /// </summary>
    private static List<CostCycleSystemRow> Loop(CompanyId company, string key, DateOnly start, IReadContext reads)
    {
        var items = LoopOf(company, key, reads);
        if (items.Count == 0 || !items.Any(i => IsStandard(company, i, reads)))
        {
            return [];
        }

        var period = CycleMembers.Period(start);
        var end = start.AddMonths(1).AddDays(-1);
        var loop = new ProductionCycle(key, items, start);
        var system = CycleSystem.Build(company, loop, start, reads, (row, line) => StatedValue(company, row, line, reads));
        var c = CycleSettlement.Solve(system, null);
        var rows = new List<CostCycleSystemRow>();
        foreach (var stream in system.Streams.Where(s => !s.Dropped && IsStandard(company, s.ItemNo, reads)))
        {
            var value = c?[stream.Index];
            var variance = 0m;
            foreach (var line in stream.Lines.Where(l => l.Row.Kind == StockMovementKind.PurchaseReceipt))
            {
                variance += ReceiptLine(company, line.Row, line.LineNo, reads)?.PurchasePriceVariance ?? 0m;
            }

            foreach (var order in system.Orders)
            {
                variance += order.State.Outputs
                    .Where(o => !o.Reversed && o.ItemNo == stream.ItemNo && o.Stock is { } st && st.LocationCode == stream.LocationCode && o.Date >= start && o.Date <= end)
                    .Sum(o => o.Variances.Sum(v => v.Amount));
            }

            rows.Add(Row("loop:" + stream.ItemNo + ":" + stream.LocationCode, "loop", key, period, stream.ItemNo, stream.LocationCode) with
            {
                Quantity = stream.Quantity,
                KnownValue = stream.Known.Round(system.Decimals),
                Terms = string.Join("; ", stream.TermTexts),
                UnitCostFraction = value?.ToString(),
                UnitCost = value?.Round(6),
                StandardUnitCost = StandardCosts.Standard(company, stream.ItemNo, reads),
                Variance = variance,
            });
        }

        return rows;
    }

    /// <summary>The items of the loop through <paramref name="key"/> (its strongly connected part of the production graph, standard items included), ordinal order; empty when none.</summary>
    private static List<string> LoopOf(CompanyId company, string key, IReadContext reads)
    {
        var root = reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(company, key));
        if (root is null || root.Cycle is not null)
        {
            return [];
        }

        HashSet<string> Reach(Func<ProductionGraphItemRow, IReadOnlyList<string>> next)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var queue = new Queue<string>(next(root));
            while (queue.Count > 0 && seen.Count < 10_000)
            {
                var item = queue.Dequeue();
                if (!seen.Add(item))
                {
                    continue;
                }

                if (reads.Get<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(company, item)) is { } row)
                {
                    foreach (var n in next(row))
                    {
                        queue.Enqueue(n);
                    }
                }
            }

            return seen;
        }

        var forward = Reach(r => r.UsedIn);
        if (!forward.Contains(key))
        {
            return [];
        }

        var backward = Reach(r => r.MadeFrom);
        return [.. forward.Where(backward.Contains).Order(StringComparer.Ordinal)];
    }

    private static bool IsStandard(CompanyId company, string item, IReadContext reads) =>
        ManufacturingRules.Item(company, item, reads)?.CostingMethod == CostingMethod.Standard;

    /// <summary>A standard item's purchase receipt line at its stated value (before PPV); null for every other line.</summary>
    private static decimal? StatedValue(CompanyId company, StockMovementRow row, int line, IReadContext reads) =>
        row.Kind == StockMovementKind.PurchaseReceipt && IsStandard(company, row.ItemNo, reads) && ReceiptLine(company, row, line, reads) is { } posted
            ? Math.Abs(posted.Value)
            : null;

    private static PurchaseReceiptPostedLine? ReceiptLine(CompanyId company, StockMovementRow row, int line, IReadContext reads) =>
        reads.Get<PurchaseReceiptState>(OrderStreams.PurchaseReceipt(company, row.DocumentNo))?.Lines
            .Select(l => l.Line)
            .FirstOrDefault(l => l.ItemNo == row.ItemNo && l.LocationCode == row.LocationCode && l.StockVersion == row.Version && l.StockLine == line);

    private static CostCycleSystemRow Row(string id, string kind, string key, string period, string? item, string? location) =>
        new(id, kind, item, location, null, null, null, null, null, null, null, null, false, null, null, null, key, period);

    private static DateOnly Month(ReadScope scope, QueryRequest request)
    {
        if (request.Filters.TryGetValue("period", out var text)
            && DateOnly.TryParseExact(text + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
        {
            return month;
        }

        return CycleMembers.MonthStart(scope.Today);
    }

    private static async Task<T> ReadAsync<T>(ReadScope scope, string query, Func<IReadContext, T> read, CancellationToken ct)
    {
        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads
            ?? throw new InvalidOperationException($"Query {query} needs committed reads (ReadScope.Committed); the host did not provide them.");
        return await committed.ReadCommittedAsync(
            new CommandContext(scope.Tenant, scope.Company, new Actor("manufacturing.read", ActorKind.System)),
            read,
            ct).ConfigureAwait(false);
    }
}
