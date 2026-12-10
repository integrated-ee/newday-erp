using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Planning;
using NewDay.Modules.Reporting;

namespace NewDay.DemoData;

/// <summary>
/// The manufacturing company's checks (docs/specs/demo-data.md 7, D3): V16 WIP equals open production, V17 variances
/// settled, V18 planning acceptances complete, V19 production dates, and D3's additions to the smoke list. Each reads the
/// product's own lists and records in process and the kernel's log; nothing is written (V17 simulates).
/// </summary>
internal static partial class DemoVerifier
{
    private static IEnumerable<T> EventsOf<T>(Facts f)
        where T : Event => f.Log.Select(e => e.Event).OfType<T>();

    /// <summary>
    /// The main-ledger lines of a production account, whatever their date: a settlement is dated at the end of its month
    /// (<c>production.settle-variances</c>), so an order closed in Today's month has its variances posted after Today, and
    /// <c>production.wip</c> (no <c>asOf</c>) already counts them.
    /// </summary>
    private static IEnumerable<JournalLine> ProductionLines(Facts f, string account) =>
        f.Journal.SelectMany(p => p.Entry.Lines).Where(l => l.Ledger is null && l.Account == account);

    /// <summary>The order's lines of a production account (its <c>costObject</c>), whatever their date.</summary>
    private static ILookup<string, JournalLine> OrderLines(Facts f, string account) =>
        ProductionLines(f, account).Where(l => l.CostObject is { Kind: CostObjectKinds.ProductionOrder })
            .ToLookup(l => l.CostObject!.Id, StringComparer.Ordinal);

    /// <summary>The live (not reversed) production postings per order, from the log.</summary>
    private static Dictionary<string, List<ProductionPosted>> LivePostings(Facts f)
    {
        var reversed = EventsOf<ProductionPostingReversed>(f).Select(r => r.DocumentNo).ToHashSet(StringComparer.Ordinal);
        return EventsOf<ProductionPosted>(f).Where(p => !reversed.Contains(p.DocumentNo))
            .GroupBy(p => p.OrderNo, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
    }

    /// <summary>
    /// V16 (DD103): 1520 equals the sum of <c>production.wip</c>'s WIP in total and per order (its lines by
    /// <c>costObject</c>); <c>production.wip-reconciliation</c> shows no difference; every closed order has WIP 0 on 1520; at
    /// each month end of the run before Today some order has a live consumption dated on or before it and no output by then.
    /// </summary>
    private static async Task<List<string>> V16(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var rows = await ReadAllAsync<ProductionWipRow>(f, ProductionReadNames.Wip, cancellationToken).ConfigureAwait(false);
        var balance = ProductionLines(f, EstonianAccounts.WorkInProgress).Sum(l => l.Amount.Amount);
        var wip = rows.Sum(r => r.Wip);
        if (balance != wip)
        {
            findings.Add($"{EstonianAccounts.WorkInProgress} is {Money(balance)}, production.wip's WIP {Money(wip)}.");
        }

        var byOrder = OrderLines(f, EstonianAccounts.WorkInProgress);
        foreach (var row in rows.OrderBy(r => r.OrderNo, StringComparer.Ordinal))
        {
            var onAccount = byOrder[row.OrderNo].Sum(l => l.Amount.Amount);
            if (onAccount != row.Wip)
            {
                findings.Add($"{row.OrderNo}: {EstonianAccounts.WorkInProgress} is {Money(onAccount)}, its WIP {Money(row.Wip)}.");
            }

            if (row.CostPending)
            {
                findings.Add($"{row.OrderNo} is cost-pending in production.wip.");
            }
        }

        var unreferenced = ProductionLines(f, EstonianAccounts.WorkInProgress).Where(l => l.CostObject is null).Sum(l => l.Amount.Amount);
        if (unreferenced != 0m)
        {
            findings.Add($"{EstonianAccounts.WorkInProgress} has a balance of {Money(unreferenced)} with no production order.");
        }

        var reconciliation = await ReadAllAsync<WipReconciliationRow>(f, ProductionReadNames.WipReconciliation, cancellationToken).ConfigureAwait(false);
        findings.AddRange(reconciliation.Where(r => r.Difference != 0m).Select(r => $"production.wip-reconciliation: {r.OrderNo} differs by {Money(r.Difference)}."));

        var closed = EventsOf<ProductionOrderClosed>(f).Select(c => c.OrderNo).ToHashSet(StringComparer.Ordinal);
        foreach (var order in closed.Order(StringComparer.Ordinal))
        {
            var left = byOrder[order].Sum(l => l.Amount.Amount);
            if (left != 0m)
            {
                findings.Add($"{order} is closed but has {Money(left)} on {EstonianAccounts.WorkInProgress}.");
            }
        }

        // The WIP story (4b.10): every month end of the run before Today.
        var live = LivePostings(f);
        for (var end = MonthEnd(f.Run.Start); end < f.Run.Today; end = MonthEnd(end.AddDays(1)))
        {
            var carried = live.Values.Any(p => p.Any(x => x.Kind == ProductionPostingKind.Consumption && x.PostingDate <= end)
                && !p.Any(x => x.Kind == ProductionPostingKind.Output && x.PostingDate <= end));
            if (!carried)
            {
                findings.Add($"No order carries WIP over {Iso(end)}: none consumed by then without an output by then.");
            }
        }

        return findings;
    }

    /// <summary>
    /// V17 (DD104): simulating <c>production.settle-variances</c> for every closed order and its close's month is refused
    /// <c>production.cost-up-to-date</c>, and (#602) for every order still released at Today with an output, for every
    /// month from its first output's month that ended before the last working day on or before Today (the period-end
    /// pass settled them; an order that is not standard has nothing to settle and is refused the same); per order, 4050
    /// equals the variances its settlements posted and 4070 the abnormal loss its costing applied. The run stops on a
    /// refused <c>period.close</c>, so a completed run has none.
    /// </summary>
    private static async Task<List<string>> V17(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var context = new CommandContext(f.Run.Tenant, f.Run.Company, ProductionCostingWorker.Actor);
        var closes = EventsOf<ProductionOrderClosed>(f).GroupBy(c => c.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().PostingDate, StringComparer.Ordinal);
        // The released orders' ended months: every month from the first output's that ended before the last working day on
        // or before Today (DME35: that day's month has not ended for the run's work).
        var workingDay = f.Run.Today;
        while (!f.IsWorkingDay(workingDay))
        {
            workingDay = workingDay.AddDays(-1);
        }

        var released = EventsOf<ProductionOrderReleased>(f).Select(r => r.OrderNo).Where(o => !closes.ContainsKey(o)).ToHashSet(StringComparer.Ordinal);
        var ended = new List<(string Order, DateOnly Month)>();
        foreach (var (order, postings) in LivePostings(f).Where(p => released.Contains(p.Key)).OrderBy(p => p.Key, StringComparer.Ordinal))
        {
            if (postings.Where(p => p.Kind == ProductionPostingKind.Output).Select(p => (DateOnly?)p.PostingDate).Min() is not { } first)
            {
                continue;
            }

            for (var month = MonthStart(first); MonthEnd(month) < workingDay; month = month.AddMonths(1))
            {
                ended.Add((order, month));
            }
        }

        using (f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18)))
        {
            foreach (var (order, month) in closes.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => (c.Key, MonthStart(c.Value))).Concat(ended))
            {
                var simulated = await f.Target.Kernel.SimulateAsync(context, new SettleProductionVariances(Guid.Empty, order, month), cancellationToken).ConfigureAwait(false);
                if (simulated.Succeeded || !simulated.Errors.Any(e => e.Code == ProductionErrors.CostUpToDate))
                {
                    var outcome = simulated.Succeeded ? "would commit" : string.Join("; ", simulated.Errors.Select(e => e.Code));
                    findings.Add($"{order}: production.settle-variances for {Iso(month)} is not up to date ({outcome}).");
                }
            }
        }

        var settled = EventsOf<ProductionVariancesSettled>(f).GroupBy(s => s.OrderNo, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.SelectMany(s => s.Posted).Sum(p => p.Amount), StringComparer.Ordinal);
        var variances = OrderLines(f, EstonianAccounts.ProductionVariances);
        foreach (var order in settled.Keys.Union(variances.Select(g => g.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var posted = settled.GetValueOrDefault(order);
            var onAccount = variances[order].Sum(l => l.Amount.Amount);
            if (posted != onAccount)
            {
                findings.Add($"{order}: {EstonianAccounts.ProductionVariances} is {Money(onAccount)}, its settled variances {Money(posted)}.");
            }
        }

        var abnormal = EventsOf<ProductionCostApplied>(f).GroupBy(c => c.OrderNo, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Sum(c => c.AbnormalLoss), StringComparer.Ordinal);
        var losses = OrderLines(f, EstonianAccounts.AbnormalLoss);
        foreach (var order in abnormal.Keys.Union(losses.Select(g => g.Key), StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            var applied = abnormal.GetValueOrDefault(order);
            var onAccount = losses[order].Sum(l => l.Amount.Amount);
            if (applied != onAccount)
            {
                findings.Add($"{order}: {EstonianAccounts.AbnormalLoss} is {Money(onAccount)}, its abnormal loss {Money(applied)}.");
            }
        }

        return findings;
    }

    /// <summary>
    /// V18 (DD117): every saved set is accepted in full; its record's created orders name, for every accepted proposal,
    /// the order its follow-up created, and that order exists with the proposal's item, quantity and due date and a
    /// <c>sourceRef</c> naming the set (its id or number, DME16).
    /// </summary>
    private static async Task<List<string>> V18(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        var sets = await ReadAllAsync<ProposalSetListRow>(f, PlanningReadNames.ProposalSetList, cancellationToken).ConfigureAwait(false);
        var record = f.Target.Catalog.RecordReads.Single(r => r.Entity == PlanningReadNames.ProposalSet);
        var production = EventsOf<ProductionOrderCreated>(f).ToDictionary(o => o.OrderNo, StringComparer.Ordinal);
        var purchase = EventsOf<PurchaseOrderCreated>(f).ToDictionary(o => o.No, StringComparer.Ordinal);
        var scope = Scope(f);
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        foreach (var row in sets.OrderBy(s => s.SetId, StringComparer.Ordinal))
        {
            if (row.Status != ProposalSetStatus.Accepted)
            {
                findings.Add($"Set {row.SetId} is {row.Status}, not accepted.");
            }

            if (await record.Read(scope, row.Id, cancellationToken).ConfigureAwait(false) is not { Values: ProposalSetView set })
            {
                findings.Add($"Set {row.SetId} has no record.");
                continue;
            }

            bool Names(string? sourceRef) => sourceRef is { } s && (s.Contains(set.SetId, StringComparison.Ordinal) || s.Contains(set.No, StringComparison.Ordinal));
            foreach (var proposal in set.Proposals)
            {
                if (proposal.Status != "accepted")
                {
                    findings.Add($"Set {set.SetId}: proposal {proposal.Id} is {proposal.Status}.");
                    continue;
                }

                var created = set.CreatedOrders.FirstOrDefault(o => o.ProposalIds.Contains(proposal.Id, StringComparer.Ordinal));
                if (created?.OrderNo is not { } orderNo)
                {
                    findings.Add($"Set {set.SetId}: proposal {proposal.Id} has no created order.");
                    continue;
                }

                if (proposal.Kind == ProposalKind.Production)
                {
                    if (!production.TryGetValue(orderNo, out var order))
                    {
                        findings.Add($"Set {set.SetId}: production order {orderNo} of {proposal.Id} does not exist.");
                    }
                    else if (order.ItemNo != proposal.ItemNo || order.Quantity != proposal.Quantity || order.DueDate != proposal.DueDate || !Names(order.SourceRef))
                    {
                        findings.Add($"Set {set.SetId}: production order {orderNo} does not match proposal {proposal.Id}.");
                    }
                }
                else if (!purchase.TryGetValue(orderNo, out var order))
                {
                    findings.Add($"Set {set.SetId}: purchase order {orderNo} of {proposal.Id} does not exist.");
                }
                else if (!order.Lines.Any(l => l.ItemNo == proposal.ItemNo && l.Quantity == proposal.Quantity && l.ExpectedDate == proposal.DueDate) || !Names(order.SourceRef))
                {
                    findings.Add($"Set {set.SetId}: purchase order {orderNo} has no line matching proposal {proposal.Id}.");
                }
            }
        }

        return findings;
    }

    /// <summary>
    /// V19 (DD117): every production posting is dated on or after its order's release and on or before its close; per
    /// order, in commit order, the posting dates never go backwards and no time or output is dated before its last live
    /// consumption; no posting is reversed except the reversal story's consumptions (4b.10).
    /// </summary>
    private static Task<List<string>> V19(Facts f, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var findings = new List<string>();
        var released = EventsOf<ProductionOrderReleased>(f).GroupBy(r => r.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().PostingDate, StringComparer.Ordinal);
        var closed = EventsOf<ProductionOrderClosed>(f).GroupBy(c => c.OrderNo, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Last().PostingDate, StringComparer.Ordinal);
        var postings = EventsOf<ProductionPosted>(f).ToArray();
        var kinds = postings.ToDictionary(p => p.DocumentNo, p => p.Kind, StringComparer.Ordinal);
        foreach (var group in postings.GroupBy(p => p.OrderNo, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var order = group.Key;
            if (!released.TryGetValue(order, out var release))
            {
                findings.Add($"{order} has postings but was never released.");
                continue;
            }

            var last = DateOnly.MinValue;
            foreach (var p in group)
            {
                if (p.PostingDate < release || (closed.TryGetValue(order, out var close) && p.PostingDate > close))
                {
                    findings.Add($"{p.DocumentNo} of {order} is dated {Iso(p.PostingDate)}, outside its release and close.");
                }

                if (p.PostingDate < last)
                {
                    findings.Add($"{p.DocumentNo} of {order} is dated {Iso(p.PostingDate)}, before an earlier posting ({Iso(last)}).");
                }

                last = p.PostingDate > last ? p.PostingDate : last;
            }
        }

        var live = LivePostings(f);
        foreach (var (order, list) in live.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            var consumed = list.Where(p => p.Kind == ProductionPostingKind.Consumption).Select(p => p.PostingDate).DefaultIfEmpty(DateOnly.MinValue).Max();
            findings.AddRange(list.Where(p => p.Kind != ProductionPostingKind.Consumption && p.PostingDate < consumed)
                .Select(p => $"{p.DocumentNo} of {order} is dated before its last consumption ({Iso(consumed)})."));
        }

        foreach (var reversal in EventsOf<ProductionPostingReversed>(f))
        {
            if (kinds.GetValueOrDefault(reversal.DocumentNo) != ProductionPostingKind.Consumption)
            {
                findings.Add($"{reversal.DocumentNo} of {reversal.OrderNo} was reversed, and it is not a consumption of the reversal story.");
            }
        }

        return Task.FromResult(findings);
    }

    /// <summary>
    /// D3's additions to the smoke list (7): the manufacturing lists have rows: released and closed orders (no draft order
    /// is required at Today, erratum DME23), every posting kind and a reversed one, an open order with WIP, a closed order
    /// with variances and a reservation; <c>BS</c> shows WIP and products, <c>IS</c> the variances.
    /// </summary>
    private static async Task<List<string>> ManufacturingSmoke(Facts f, CancellationToken cancellationToken)
    {
        var findings = new List<string>();
        foreach (var name in new[]
        {
            ManufacturingListNames.WorkCenterList, ManufacturingListNames.BomList, ManufacturingListNames.RoutingList,
            InventoryListNames.StandardCostList, PlanningReadNames.ItemParameterList, PlanningReadNames.SourcingList,
            ProductionReadNames.Absorption,
        })
        {
            if ((await ReadAllAsync<object>(f, name, cancellationToken).ConfigureAwait(false)).Count == 0)
            {
                findings.Add($"{name} is empty.");
            }
        }

        // An order's reservation: the first released order not closed.
        var closedOrders = EventsOf<ProductionOrderClosed>(f).Select(c => c.OrderNo).ToHashSet(StringComparer.Ordinal);
        var open = EventsOf<ProductionOrderReleased>(f).Select(r => r.OrderNo).FirstOrDefault(o => !closedOrders.Contains(o));
        if (open is null
            || (await ReadAllAsync<object>(f, InventoryM2ReadNames.Reservations, cancellationToken, new Dictionary<string, string>(StringComparer.Ordinal) { ["orderNo"] = open }).ConfigureAwait(false)).Count == 0)
        {
            findings.Add($"{InventoryM2ReadNames.Reservations} shows no order's reservation.");
        }

        var frame = EventsOf<ProductionOrderCreated>(f).Select(o => o.ItemNo).FirstOrDefault(i => i.StartsWith("FRAME-", StringComparison.Ordinal));
        if (frame is null
            || (await ReadAllAsync<object>(f, ManufacturingReadNames.BomWhereUsed, cancellationToken, new Dictionary<string, string>(StringComparer.Ordinal) { ["itemNo"] = frame }).ConfigureAwait(false)).Count == 0)
        {
            findings.Add($"{ManufacturingReadNames.BomWhereUsed} of a frame is empty.");
        }

        var sets = await ReadAllAsync<ProposalSetListRow>(f, PlanningReadNames.ProposalSetList, cancellationToken).ConfigureAwait(false);
        if (!sets.Any(s => s.Status == ProposalSetStatus.Accepted))
        {
            findings.Add($"{PlanningReadNames.ProposalSetList} has no accepted set.");
        }

        var orders = await ReadAllAsync<ProductionOrderListRow>(f, ProductionReadNames.OrderList, cancellationToken).ConfigureAwait(false);
        foreach (var status in new[] { ProductionOrderStatus.Released, ProductionOrderStatus.Closed })
        {
            if (!orders.Any(o => o.Status == status))
            {
                findings.Add($"{ProductionReadNames.OrderList} has no {status.ToString().ToLowerInvariant()} order.");
            }
        }

        var postings = await ReadAllAsync<ProductionPostingListRow>(f, ProductionReadNames.PostingList, cancellationToken).ConfigureAwait(false);
        foreach (var kind in new[] { ProductionPostingKind.Consumption, ProductionPostingKind.Time, ProductionPostingKind.Output })
        {
            if (!postings.Any(p => p.Kind == kind))
            {
                findings.Add($"{ProductionReadNames.PostingList} has no {kind.ToString().ToLowerInvariant()} posting.");
            }
        }

        if (!postings.Any(p => p.Reversed))
        {
            findings.Add($"{ProductionReadNames.PostingList} has no reversed posting.");
        }

        var wip = await ReadAllAsync<ProductionWipRow>(f, ProductionReadNames.Wip, cancellationToken).ConfigureAwait(false);
        if (!wip.Any(w => w.Wip != 0m))
        {
            findings.Add($"{ProductionReadNames.Wip} has no open order with WIP.");
        }

        if ((await ReadAllAsync<object>(f, ProductionReadNames.WipReconciliation, cancellationToken).ConfigureAwait(false)).Count == 0)
        {
            findings.Add($"{ProductionReadNames.WipReconciliation} is empty.");
        }

        var settled = EventsOf<ProductionVariancesSettled>(f).FirstOrDefault(s => s.Posted.Any(p => p.Amount != 0m));
        if (settled is null
            || !(await ReadAllAsync<ProductionUnitCostRow>(f, ProductionReadNames.UnitCosts, cancellationToken, new Dictionary<string, string>(StringComparer.Ordinal) { ["orderNo"] = settled.OrderNo }).ConfigureAwait(false))
                .Any(r => r.Variance is { } v && v != 0m))
        {
            findings.Add($"{ProductionReadNames.UnitCosts} shows no closed order with variances.");
        }

        var scope = Scope(f);
        using var at = f.Target.Clock.Set(DemoRun.Tallinn(f.Run.Today, 18));
        var reports = new ReportService(scope, f.Target.Clock);
        var bs = await reports.RunAsync(StandardReports.BalanceSheet, new ReportParameters(null, f.Run.Today), cancellationToken).ConfigureAwait(false);
        var income = await reports.RunAsync(StandardReports.IncomeStatement, new ReportParameters(new DateOnly(f.Run.Today.Year, 1, 1), f.Run.Today), cancellationToken).ConfigureAwait(false);
        foreach (var (report, account, name) in new[]
        {
            (bs, EstonianAccounts.WorkInProgress, "work in progress"),
            (bs, EstonianAccounts.FinishedGoods, "products"),
            (income, EstonianAccounts.ProductionVariances, "production variances"),
        })
        {
            if (!report.Rows.Any(r => r.Account == account && r.Cells.Any(c => c.Amount is { } amount && amount != 0m)))
            {
                findings.Add($"{report.Code} shows no {name} ({account}).");
            }
        }

        return findings;
    }
}
