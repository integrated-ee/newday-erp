using System.Data.Common;
using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>One production.adjust-cost (or settlement) the worker sent, and how it ended.</summary>
/// <param name="Company">The company.</param>
/// <param name="OrderNo">The order (or the fixed rule's code for a fixed overhead settlement).</param>
/// <param name="FromVersion">The first movement version of the batch.</param>
/// <param name="ToVersion">The last movement version of the batch.</param>
/// <param name="FromNotice">The first notice applied, or null.</param>
/// <param name="ToNotice">The last notice applied, or null.</param>
/// <param name="CommandId">The derived command id.</param>
/// <param name="Outcome">How it ended.</param>
/// <param name="Error">The refusal, when refused.</param>
public sealed record ProductionCostBatchAttempt(CompanyId Company, string OrderNo, long FromVersion, long ToVersion, long? FromNotice, long? ToNotice, Guid CommandId, CostBatchOutcome Outcome, TypedError? Error = null);

/// <summary>
/// The production costing worker (actor <c>manufacturing.costing</c>, docs/specs/manufacturing.md section 7): on every
/// production movement or cost notice of an order it sends <c>production.adjust-cost</c> for what is unprocessed, and on a
/// close it settles the order's variances at once. Its commands derive their ids from what they cover, so a redelivered
/// event or a second worker sends the same command and the kernel's idempotency makes it a no-op.
/// </summary>
public sealed partial class ProductionCostingWorker
{
    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel the commands go to.</param>
    /// <param name="reads">Committed reads.</param>
    /// <param name="tenant">The tenant.</param>
    public ProductionCostingWorker(IKernel kernel, ICommittedReads reads, TenantId tenant)
    {
        Kernel = kernel;
        Reads = reads;
        Tenant = tenant;
    }

    /// <summary>The worker's actor.</summary>
    public static Actor Actor { get; } = new("manufacturing.costing", ActorKind.System);

    /// <summary>The kernel.</summary>
    public IKernel Kernel { get; }

    /// <summary>Committed reads.</summary>
    public ICommittedReads Reads { get; }

    /// <summary>The tenant.</summary>
    public TenantId Tenant { get; }

    /// <summary>
    /// The explain service, when the host has one: the worker then re-reads <c>production.fixed-overhead-actual</c> after
    /// every command outside manufacturing and settles a settled month again when its actual fixed overhead changed
    /// (decision 83). Without it a changed actual shows only as <c>production.overhead-actual-changed</c>.
    /// </summary>
    public IExplainService? Explain { get; init; }

    /// <summary>
    /// Asked before every command, once what the command needs was read; what it throws ends the work as it is, also in the
    /// middle of an event that reaches several orders. A host that runs the worker under a lease asks here whether it still
    /// has the lease (#906), and cancels the work's token when it does not. Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>
    /// The committed state store the period-end pass lists a company's <c>production-variance-pending</c> rows from, in
    /// pages of <see cref="PendingPage"/> (one query each) instead of one read per standard order ever costed (#602). When
    /// null, <see cref="Reads"/> is used if it is also a state store (both kernels are); else the pass reads the kernel's
    /// rows of pending orders (<see cref="ProductionCloseRows.UnsettledCategory"/>). Either way it reads committed state only,
    /// and the result is the same. It must be the same store as <see cref="Reads"/> (the same database, or a wrapper of it):
    /// the pass lists from one and settles from the other.
    /// Internal: hosts get the store through <see cref="Reads"/>; tests set it to count what the pass reads.
    /// </summary>
    internal IStateStore? State { get; init; }

    /// <summary>The page size of the period-end pass's list of pending rows.</summary>
    internal const int PendingPage = 500;

    private Guid _lastChecked;

    /// <summary>The fixed rules' expense accounts per company as the current pass read them; null outside a pass.</summary>
    private Dictionary<Guid, string[]>? _passAccounts;

    /// <summary>The companies the worker has handled an event of, for the period-end pass.</summary>
    private readonly SortedSet<Guid> _companies = [];

    /// <summary>
    /// Starts a pass over events that are all committed already: until the returned scope is disposed the worker reads the
    /// fixed overhead rules' expense accounts once per company instead of once per command handled. A host that hands on a
    /// batch opens one around each batch; outside a pass they are read for every command and nothing is remembered. A second
    /// pass started before the first is disposed takes its place.
    /// </summary>
    /// <remarks>
    /// <para>What is remembered is only which accounts' lines to look for, over every version of the rules. Which months a
    /// line touches is decided with the rules as they are then, in a pass or not. So an account a new version leaves out
    /// makes no difference at all: a line on it settles nothing, with or without a pass.</para>
    /// <para>An account a new version adds after the read is looked for from the next read of the rules. For the pass's
    /// events, all committed before it began, that is what a worker without passes does when it handles them just before
    /// the rule is set. Neither worker settles a month again because a rule changed: the month keeps its settlement until
    /// the next command that posts in it to an account the rules then name, a period event while it is open, or a change of
    /// its hours, and that settlement reads the whole actual overhead, every earlier line included (decision 83). The next
    /// pass alone does not. An event committed during the pass is outside this contract: a line on the added account
    /// handled in the same pass waits for one of those three, where a worker without passes settles it at once.</para>
    /// </remarks>
    /// <returns>The pass; disposing it ends it, and disposing it again, or after a later pass started, does nothing.</returns>
    public IDisposable BeginPass()
    {
        var accounts = new Dictionary<Guid, string[]>();
        _passAccounts = accounts;
        return new Pass(this, accounts);
    }

    private sealed class Pass(ProductionCostingWorker worker, Dictionary<Guid, string[]> accounts) : IDisposable
    {
        public void Dispose()
        {
            if (ReferenceEquals(worker._passAccounts, accounts))
            {
                worker._passAccounts = null;
            }
        }
    }

    /// <summary>
    /// Handles one committed event: sends production.adjust-cost for what it leaves unprocessed. When the event reaches
    /// several orders, one that fails does not leave the others uncosted: its failure is thrown when all have had their turn
    /// (<see cref="Failures"/>).
    /// </summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    /// <returns>The commands sent and how they ended.</returns>
    public async Task<IReadOnlyList<ProductionCostBatchAttempt>> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        var attempts = new List<ProductionCostBatchAttempt>();
        await HandleAsync(recorded, attempts, cancellationToken).ConfigureAwait(false);
        return attempts;
    }

    /// <summary>As <see cref="HandleAsync(RecordedEvent, CancellationToken)"/>, for a host that logs what was sent.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="attempts">Gets every command sent and how it ended, in order, also when the call ends in a failure.</param>
    /// <param name="cancellationToken">Cancellation.</param>
    internal async Task HandleAsync(RecordedEvent recorded, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (ProductionStreamsM2.CompanyOf(recorded.Stream) is not { } company)
        {
            return;
        }

        lock (_companies)
        {
            _companies.Add(company.Value);
        }

        var failures = new Failures(DatabaseAnswersAsync, cancellationToken);
        switch (recorded.Event)
        {
            case ProductionSubcontractInvoiced invoiced when recorded.Stream.Category == ProductionStreams.OrderCategory:
                // A subcontract invoice difference reaches the order open or closed (MF143); on a closed order the loop's
                // closed-order check settles it at once, as any other late cost (#598, decision 93).
                await LoopAsync(company, invoiced.OrderNo, attempts, cancellationToken).ConfigureAwait(false);
                break;

            case ProductionOrderReleased or ProductionOrderChanged or ProductionOrderReopened or ProductionPosted
                or ProductionPostingReversed or ProductionProgressReported or ProductionSubcontractReceived or ProductionSubcontractReceiptReversed
                when recorded.Stream.Category == ProductionStreams.OrderCategory && ProductionStreamsM2.OrderOf(recorded.Stream) is { } order:
                await LoopAsync(company, order, attempts, cancellationToken).ConfigureAwait(false);
                break;

            case ProductionOrderClosed closed when recorded.Stream.Category == ProductionStreams.OrderCategory:
                // Closing the order settles the remainder at once (section 9), oldest period first, also while it is
                // still cost-pending (the close path has no caught-up guard). An old close, of an order that was reopened
                // since, settles nothing: a released order waits for the period-end pass or its next close (#912).
                await BatchLoopAsync(company, closed.OrderNo, attempts, cancellationToken).ConfigureAwait(false);
                await SettleVariancesAsync(company, closed.OrderNo, FixedOverhead.Month(closed.PostingDate), attempts, cancellationToken, closing: true).ConfigureAwait(false);
                break;

            case CostApplied applied:
                foreach (var target in applied.Notified.Where(t => t.StartsWith("production:", StringComparison.Ordinal)))
                {
                    var notified = target["production:".Length..];
                    await failures.KeepAsync(notified, () => LoopAsync(company, notified, attempts, cancellationToken)).ConfigureAwait(false);
                }

                break;

            case FixedOverheadSettled settled:
                var orders = await Reads.ReadCommittedAsync(
                    new CommandContext(Tenant, company, Actor),
                    reads => FixedOverhead.AffectedOrders(reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, settled.RuleCode, settled.Period))),
                    cancellationToken).ConfigureAwait(false);
                foreach (var order in orders.Concat(settled.Reductions.Select(r => r.OrderNo)).Concat(settled.Returns?.Select(r => r.OrderNo) ?? []).Distinct(StringComparer.Ordinal))
                {
                    await failures.KeepAsync(order, () => LoopAsync(company, order, attempts, cancellationToken)).ConfigureAwait(false);
                }

                break;

            case NewDay.Modules.Inventory.CostCycleSettled cycle:
                // The settlement's notices to its cycle orders (docs/specs/manufacturing.md, M3b): adjust each order.
                var period = CycleMembers.Period(cycle.Period);
                var cycleOrders = await Reads.ReadCommittedAsync(
                    new CommandContext(Tenant, company, Actor),
                    reads => cycle.Members
                        .SelectMany(m => reads.Get<RecordKeys>(CycleSettlementStreams.OrderDirectory(company, m, period))?.Keys ?? [])
                        .Select(k => k[(k.LastIndexOf(':') + 1)..])
                        .Distinct(StringComparer.Ordinal)
                        .Order(StringComparer.Ordinal)
                        .ToArray(),
                    cancellationToken).ConfigureAwait(false);
                foreach (var order in cycleOrders)
                {
                    await failures.KeepAsync(order, () => LoopAsync(company, order, attempts, cancellationToken)).ConfigureAwait(false);
                }

                break;

            case ProductionCostApplied applied:
                await LoopAsync(company, applied.OrderNo, attempts, cancellationToken).ConfigureAwait(false);
                break;

            case PeriodOpened or PeriodSoftClosed or PeriodReopened:
                // A batch refused period.not-open may run now (review minor; as the inventory costing worker does).
                var pending = await Reads.ReadCommittedAsync(
                    new CommandContext(Tenant, company, Actor),
                    reads => ProductionCloseBlockers.Pending(company, null, reads).Select(p => p.Order).Distinct(StringComparer.Ordinal).ToArray(),
                    cancellationToken).ConfigureAwait(false);
                foreach (var order in pending)
                {
                    await failures.KeepAsync(order, () => LoopAsync(company, order, attempts, cancellationToken)).ConfigureAwait(false);
                }

                // A closed order's settlement refused period.not-open may run now too (#598, decision 93, MF297).
                var unsettled = await Reads.ReadCommittedAsync(
                    new CommandContext(Tenant, company, Actor),
                    reads => ProductionCloseRows.Unsettled(company, reads).Where(o => ClosedDue(company, o, reads)).ToArray(),
                    cancellationToken).ConfigureAwait(false);
                foreach (var order in unsettled.Except(pending, StringComparer.Ordinal))
                {
                    await failures.KeepAsync(order, () => SettleVariancesAsync(company, order, DateOnly.MaxValue, attempts, cancellationToken, closedOnly: true)).ConfigureAwait(false);
                }

                await failures.KeepAsync("fixed overhead", () => ResettleAfterAsync(recorded, company, attempts, cancellationToken)).ConfigureAwait(false);
                break;

            default:
                await ResettleAfterAsync(recorded, company, attempts, cancellationToken).ConfigureAwait(false);
                break;
        }

        failures.ThrowIfAny();
    }

    /// <summary>
    /// The failures of work that reaches several orders (#879): one order that throws, a bug or a conflict, does not leave the
    /// others uncosted, and none is lost: they are thrown together when the work is done, so the host logs them and delivers
    /// again what may pass. Only a database that cannot be reached ends the work at once, as a cancellation does: every other
    /// order would meet that too. A command or a lock that timed out is that order's own failure, but the database's client
    /// calls it transient all the same, as it calls a lost connection. So after a transient error the database is asked:
    /// while it answers, the work goes on.
    /// </summary>
    private sealed class Failures(Func<CancellationToken, Task<bool>> databaseAnswers, CancellationToken cancellationToken)
    {
        private readonly List<Exception> _failures = [];
        private bool _away;

        /// <summary>Does the work on one order (or rule, or company) and keeps its failure, naming it.</summary>
        public async Task KeepAsync(string subject, Func<Task> work)
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && !_away)
            {
                if (e is DbException { IsTransient: true } && !await databaseAnswers(cancellationToken).ConfigureAwait(false))
                {
                    _away = true;
                    throw;
                }

                _failures.Add(new InvalidOperationException($"Production costing of {subject} failed: {e.Message}", e));
            }
        }

        /// <summary>Throws what was kept.</summary>
        public void ThrowIfAny()
        {
            if (_failures.Count > 0)
            {
                throw _failures.Count == 1 ? _failures[0] : new AggregateException("Production costing failed for more than one order; the others had their turn.", _failures);
            }
        }
    }

    /// <summary>Whether the database can be reached: asked for nothing, it answers.</summary>
    private async Task<bool> DatabaseAnswersAsync(CancellationToken cancellationToken)
    {
        try
        {
            return await Reads.ReadCommittedAsync(new CommandContext(Tenant, default, Actor), _ => true, cancellationToken).ConfigureAwait(false);
        }
        catch (DbException)
        {
            return false;
        }
    }

    /// <summary>
    /// After a command outside manufacturing, re-reads the actual fixed overhead of the settled months it touched (decision 83,
    /// erratum E86): the months of the lines it posted to a fixed rule's expense account. Once per command, at its first event;
    /// a command counts as checked only when that succeeded, so an event delivered again after a failure checks it again.
    /// </summary>
    private async Task ResettleAfterAsync(RecordedEvent recorded, CompanyId company, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        if (Explain is not null && recorded.CommandId != _lastChecked && !recorded.Stream.Category.StartsWith("manufacturing.", StringComparison.Ordinal))
        {
            await ResettleTouchedAsync(company, Explain, recorded.CommandId, full: recorded.Event is PeriodOpened or PeriodSoftClosed or PeriodReopened, attempts, cancellationToken).ConfigureAwait(false);
            _lastChecked = recorded.CommandId;
        }
    }

    /// <summary>
    /// Sends one command, after <see cref="BeforeStep"/>. A refusal that is of the moment is thrown, as a conflict is
    /// (period-close decision 18).
    /// </summary>
    private async Task<ExecutionResult> SendAsync(CommandContext context, Command command, CancellationToken cancellationToken)
    {
        if (BeforeStep is { } before)
        {
            await before(cancellationToken).ConfigureAwait(false);
        }

        var result = await Kernel.ExecuteAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result);
        return result;
    }

    /// <summary>The derived id of a variance settlement: a hash of (order, period, fingerprint).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="period">The month.</param>
    /// <param name="fingerprint">The order's fingerprint up to the month.</param>
    /// <returns>The id.</returns>
    public static Guid VarianceCommandId(TenantId tenant, CompanyId company, string orderNo, DateOnly period, string fingerprint) =>
        DerivedIds.For(tenant, "manufacturing.variance-settlement", company.Value.ToString("D", CultureInfo.InvariantCulture), orderNo, FixedOverhead.Text(period), fingerprint);

    /// <summary>
    /// The period-end pass (docs/specs/manufacturing.md, "Amendment: month-end settlement and the WIP row", A1; #597): for
    /// every company the worker has handled an event of, every order listed in <c>production-variance-pending</c> (ordinal
    /// order no. order) and every month whose last day is before <paramref name="today"/> that the order has unsettled,
    /// oldest first, it sends <c>production.settle-variances</c>, released and closed orders alike, but only once the
    /// order is not cost-pending for that month (the <c>production.cost-pending</c> rule). The ids are the close path's,
    /// so a repeated pass is a duplicate or sends nothing. Workers have no clock: the host calls it on its schedule.
    /// An order that is refused or fails does not stop the pass; failures are thrown at its end (<see cref="Failures"/>).
    /// </summary>
    /// <param name="today">The host's day.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Every settlement sent, in order.</returns>
    public async Task<IReadOnlyList<ProductionCostBatchAttempt>> SettleEndedPeriodsAsync(DateOnly today, CancellationToken cancellationToken = default)
    {
        var attempts = new List<ProductionCostBatchAttempt>();
        await SettleEndedPeriodsAsync((_, _) => today, [], attempts, cancellationToken).ConfigureAwait(false);
        return attempts;
    }

    /// <summary>
    /// The hosted period-end pass: as <see cref="SettleEndedPeriodsAsync(DateOnly, CancellationToken)"/>, with each
    /// company's today worked out from <paramref name="now"/> in its time zone (<see cref="CompanyTime"/>), for the
    /// companies the worker has seen and <paramref name="companies"/> (read by the host from the store).
    /// </summary>
    /// <param name="now">The host's clock.</param>
    /// <param name="companies">More companies.</param>
    /// <param name="attempts">Gets every settlement sent, in order, also when the pass ends in a failure.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    internal Task SettleEndedPeriodsAsync(DateTimeOffset now, IReadOnlyCollection<CompanyId> companies, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken) =>
        SettleEndedPeriodsAsync(
            (company, reads) => CompanyTime.Today(now, reads.Provide(CompanyTime.Zone, new CompanyTimeZoneRequest(company))),
            companies,
            attempts,
            cancellationToken);

    private async Task SettleEndedPeriodsAsync(Func<CompanyId, IReadContext, DateOnly> todayOf, IReadOnlyCollection<CompanyId> more, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        SortedSet<Guid> companies;
        lock (_companies)
        {
            companies = [.. _companies];
        }

        companies.UnionWith(more.Select(c => c.Value));
        var failures = new Failures(DatabaseAnswersAsync, cancellationToken);
        foreach (var company in companies.Select(id => new CompanyId(id)))
        {
            await failures.KeepAsync(
                $"company {company.Value:D}",
                () => SettleEndedPeriodsAsync(company, todayOf, attempts, failures, cancellationToken)).ConfigureAwait(false);
        }

        failures.ThrowIfAny();
    }

    /// <summary>The period-end pass of one company.</summary>
    private async Task SettleEndedPeriodsAsync(CompanyId company, Func<CompanyId, IReadContext, DateOnly> todayOf, List<ProductionCostBatchAttempt> attempts, Failures failures, CancellationToken cancellationToken)
    {
        var store = State ?? Reads as IStateStore;
        var (archived, today, orders) = await Reads.ReadCommittedAsync(
            new CommandContext(Tenant, company, Actor),
            reads =>
            {
                // The pass starts on its own, so it leaves an archived company out (spec company-archive CA43);
                // production costing that follows an event is not stopped.
                if (CompanyArchive.IsArchived(reads, company))
                {
                    return (true, default(DateOnly), (string[]?)null);
                }

                var day = todayOf(company, reads);
                if (store is not null)
                {
                    return (false, day, (string[]?)null);
                }

                // No state store: the kernel's rows that name the pending orders (#809).
                return (false, day, ProductionCloseRows.Unsettled(company, reads).ToArray());
            },
            cancellationToken).ConfigureAwait(false);
        if (archived)
        {
            return;
        }

        // Today and the pending list are read separately on purpose (the list is paged outside the read context's
        // snapshot). That is safe: every settlement below rereads the order's committed state, and its id is derived
        // from (order, period, fingerprint), so a row that changed in between is settled on its current state or not at all.
        orders ??= await PendingOrdersAsync(store!, company, cancellationToken).ConfigureAwait(false);

        // Every month whose last day is before today: up to the month before today's.
        var last = FixedOverhead.Month(today).AddMonths(-1);

        // Fixed overhead first (#601, decision 95): its reductions change the orders' costs, which the variance
        // settlements below then include.
        await failures.KeepAsync("fixed overhead", () => SettleFixedOverheadAsync(company, last, attempts, failures, cancellationToken)).ConfigureAwait(false);
        foreach (var order in orders)
        {
            await failures.KeepAsync(order, () => SettleVariancesAsync(company, order, last, attempts, cancellationToken, requireCaughtUp: true)).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// The orders of a company whose <c>production-variance-pending</c> row is pending, in ordinal order (#631):
    /// reads only pending rows through <see cref="ProductionStreamsM2.VariancePendingIndex"/> (O(pending)), in pages of
    /// up to <see cref="PendingPage"/> per query, falling back to <see cref="IStateStore.ListStatesAsync"/> only when a
    /// store has no list-index support.
    /// </summary>
    private async Task<string[]> PendingOrdersAsync(IStateStore store, CompanyId company, CancellationToken cancellationToken)
    {
        var orders = new SortedSet<string>(StringComparer.Ordinal);
        var partition = company.Value.ToString("D", CultureInfo.InvariantCulture);
        ListIndexCursor? afterIndex = null;
        try
        {
            while (true)
            {
                var read = new ListIndexRead(ProductionStreamsM2.VariancePendingIndex, partition, PendingPage) { After = afterIndex };
                var page = await store.ListIndexAsync(Tenant, read, cancellationToken).ConfigureAwait(false);
                foreach (var entry in page)
                {
                    if (entry.Row.State is ProductionVariancePendingRow { Pending: true } pending)
                    {
                        orders.Add(pending.OrderNo);
                    }
                }

                // A store may return fewer rows than asked: only an empty page ends the list.
                if (page.Count == 0)
                {
                    return [.. orders];
                }

                afterIndex = page[^1].Cursor;
            }
        }
        catch (NotSupportedException)
        {
            orders.Clear();
        }

        var prefix = string.Create(CultureInfo.InvariantCulture, $"{company.Value:D}:");
        string? after = null;
        while (true)
        {
            var page = await store.ListStatesAsync(Tenant, ProductionStreams.VariancePendingCategory, prefix, after, PendingPage, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.State is ProductionVariancePendingRow { Pending: true } pending)
                {
                    orders.Add(pending.OrderNo);
                }
            }

            if (page.Count == 0)
            {
                return [.. orders];
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>
    /// The period-end pass's fixed overhead part (#601, decision 95): every ended month up to <paramref name="last"/>
    /// that <c>production.overhead-unsettled</c> would list (a fixed rule with hours and no settlement on them), oldest
    /// month first, then rule; hard-closed months are skipped. Each committed settlement's orders are costed at once. Before
    /// them go the orders that an earlier settlement left uncosted: the month has its settlement then, so nothing else would
    /// bring the pass back to them.
    /// </summary>
    private async Task SettleFixedOverheadAsync(CompanyId company, DateOnly last, List<ProductionCostBatchAttempt> attempts, Failures failures, CancellationToken cancellationToken)
    {
        if (Explain is not { } explain)
        {
            return;
        }

        var context = new CommandContext(Tenant, company, Actor);
        var (ordersLeft, candidates) = await Reads.ReadCommittedAsync(
            context,
            reads =>
            {
                var keys = reads.Get<RecordKeys>(ProductionStreamsM2.FixedOverheadHoursDirectory(company))?.Keys ?? [];
                var unsettled = keys
                    .Select(key => reads.Get<FixedOverheadHoursRow>(StreamId.For(ProductionStreamsM2.FixedOverheadHoursCategory, key)))
                    .Where(row => row is not null && row.Period <= last)
                    .Select(row => (row!.RuleCode, row.Period))
                    .Distinct()
                    .Where(c => FixedOverhead.UnsettledMonth(company, c.RuleCode, c.Period, reads)
                        && ManufacturingRules.CheckPeriod(company, ProductionVariances.End(c.Period), ManufacturingRules.Name<SettleFixedOverhead>(), reads)?.Code != PeriodErrorCodes.Closed)
                    .OrderBy(c => c.Period)
                    .ThenBy(c => c.RuleCode, StringComparer.Ordinal)
                    .ToArray();
                return (keys.Count == 0 ? [] : FixedOverhead.OrdersLeft(company, reads), unsettled);
            },
            cancellationToken).ConfigureAwait(false);
        foreach (var order in ordersLeft)
        {
            await failures.KeepAsync(order, () => LoopAsync(company, order, attempts, cancellationToken)).ConfigureAwait(false);
        }

        foreach (var (rule, month) in candidates)
        {
            await failures.KeepAsync(
                $"overhead rule {rule} for {FixedOverhead.Text(month)}",
                () => SettleFixedOverheadAsync(company, explain, rule, month, attempts, failures, cancellationToken)).ConfigureAwait(false);
        }
    }

    /// <summary>Settles one ended month of a fixed overhead rule, then costs the orders the settlement notified.</summary>
    private async Task SettleFixedOverheadAsync(CompanyId company, IExplainService explain, string rule, DateOnly month, List<ProductionCostBatchAttempt> attempts, Failures failures, CancellationToken cancellationToken)
    {
        var context = new CommandContext(Tenant, company, Actor);
        var inputs = await Reads.ReadCommittedAsync(
            context,
            reads =>
            {
                if (!FixedOverhead.UnsettledMonth(company, rule, month, reads))
                {
                    return ((OverheadRuleVersion?, decimal, int, string[])?)null;
                }

                // A month whose version is not fixed is settled for its returns only (#623): H 0, F_actual 0.
                var version = FixedOverhead.Version(reads.Get<OverheadRuleState>(ManufacturingStreams.OverheadRule(company, rule)), month) is { Behaviour: OverheadBehaviour.Fixed } v ? v : null;
                var row = reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, rule, month));
                var hours = version is null ? 0m : FixedOverhead.Hours(row).Hours;
                var count = reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, rule, month))?.Count ?? 0;
                return (version, hours, count, FixedOverhead.AffectedOrders(row));
            },
            cancellationToken).ConfigureAwait(false);
        if (inputs is not { } found)
        {
            return;
        }

        var (ruleVersion, h, n, affected) = found;
        var actual = ruleVersion is null ? 0m : (await ProductionReads.ActualAsync(
            explain,
            context,
            (id, token) => Reads.ReadCommittedAsync(context, reads => reads.Get<DimensionSetState>(FinanceStreams.DimensionSet(company, id)), token),
            ruleVersion,
            month,
            cancellationToken).ConfigureAwait(false)).Sum(a => a.Amount);
        var commandId = SettlementCommandId(Tenant, company, rule, month, h, actual, n);
        var result = await SendAsync(context, new SettleFixedOverhead(commandId, rule, month, actual), cancellationToken).ConfigureAwait(false);
        var error = result.Errors.Count > 0 ? result.Errors[0] : null;
        var outcome = result switch
        {
            { Duplicate: true } => CostBatchOutcome.Duplicate,
            { Committed: true } => CostBatchOutcome.Committed,
            _ when error?.Code is PeriodErrorCodes.NotOpen or PeriodErrorCodes.SoftClosed or PeriodErrorCodes.Closed => CostBatchOutcome.PeriodNotOpen,
            _ when error?.Code == ProductionErrors.CostUpToDate => CostBatchOutcome.UpToDate,
            _ => CostBatchOutcome.Refused,
        };
        attempts.Add(new ProductionCostBatchAttempt(company, rule, 0, 0, null, null, commandId, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error));
        if (outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate && ruleVersion is not null)
        {
            // A posting on the expense accounts that committed between the read of F_actual and the settlement found no
            // settlement to redo (decision 83 settles only settled months). Read F_actual once more; the subscriber
            // handles any posting after this read, because the settlement now exists (#601 review).
            await ResettleIfActualChangedAsync(company, explain, context, rule, month, ruleVersion, attempts, cancellationToken).ConfigureAwait(false);
        }

        if (outcome == CostBatchOutcome.Committed)
        {
            foreach (var order in affected)
            {
                await failures.KeepAsync(order, () => LoopAsync(company, order, attempts, cancellationToken)).ConfigureAwait(false);
            }
        }
    }

    private async Task ResettleIfActualChangedAsync(
        CompanyId company, IExplainService explain, CommandContext context, string rule, DateOnly month, OverheadRuleVersion version, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        var actual = (await ProductionReads.ActualAsync(
            explain,
            context,
            (id, token) => Reads.ReadCommittedAsync(context, reads => reads.Get<DimensionSetState>(FinanceStreams.DimensionSet(company, id)), token),
            version,
            month,
            cancellationToken).ConfigureAwait(false)).Sum(a => a.Amount);
        var settled = await Reads.ReadCommittedAsync(
            context,
            reads => (reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, rule, month)), FixedOverhead.Hours(reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, rule, month))).Hours),
            cancellationToken).ConfigureAwait(false);
        if (settled.Item1 is not { } settlement || settlement.ActualFixedOverhead == actual || settlement.Hours != settled.Hours)
        {
            return;
        }

        var id = SettlementCommandId(Tenant, company, rule, month, settled.Hours, actual, settlement.Count);
        var result = await SendAsync(context, new SettleFixedOverhead(id, rule, month, actual), cancellationToken).ConfigureAwait(false);
        var error = result.Errors.Count > 0 ? result.Errors[0] : null;
        var outcome = result switch
        {
            { Duplicate: true } => CostBatchOutcome.Duplicate,
            { Committed: true } => CostBatchOutcome.Committed,
            _ when error?.Code is PeriodErrorCodes.NotOpen or PeriodErrorCodes.SoftClosed or PeriodErrorCodes.Closed => CostBatchOutcome.PeriodNotOpen,
            _ when error?.Code == ProductionErrors.CostUpToDate => CostBatchOutcome.UpToDate,
            _ => CostBatchOutcome.Refused,
        };
        attempts.Add(new ProductionCostBatchAttempt(company, rule, 0, 0, null, null, id, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error));
    }

    /// <summary>
    /// A closed standard order that is caught up (nothing cost-pending) and has an unsettled month is settled at once
    /// (#598, decision 93). A released order waits for the period-end pass; an order without a standard output has
    /// nothing to settle.
    /// </summary>
    private static bool ClosedDue(CompanyId company, string order, IReadContext reads)
    {
        if (!IsClosed(company, order, reads)
            || ProductionCostRows.Get(reads, company, order) is not { } state
            || ProductionCloseBlockers.PendingDate(company, order, reads) is not null)
        {
            return false;
        }

        var settlements = reads.Get<ProductionVarianceState>(ProductionStreamsM2.Variance(company, order));
        return ProductionVariances.Months(state, DateOnly.MaxValue).Any(m => ProductionVariances.Unsettled(state, settlements, m));
    }

    private static bool IsClosed(CompanyId company, string order, IReadContext reads) =>
        reads.Get<ProductionOrderState>(ProductionStreams.Order(company, order))?.Status == ProductionOrderStatus.Closed;

    /// <summary>
    /// Settles every unsettled month of a standard order up to <paramref name="last"/>, oldest first. With
    /// <paramref name="requireCaughtUp"/> (the period-end pass) it stops at a month the order is still cost-pending for;
    /// with <paramref name="closing"/> (a close event) it goes on only while the order is closed.
    /// </summary>
    private async Task SettleVariancesAsync(
        CompanyId company, string order, DateOnly last, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken, bool requireCaughtUp = false, bool closedOnly = false, bool closing = false)
    {
        var context = new CommandContext(Tenant, company, Actor);
        for (var round = 0; round < 120; round++)
        {
            var next = await Reads.ReadCommittedAsync(
                context,
                reads =>
                {
                    var state = ProductionCostRows.Get(reads, company, order);
                    if (state is null)
                    {
                        return ((DateOnly, string)?)null;
                    }

                    // The closed-order rule re-checks in every round's snapshot: a reopen or a new cost row in between
                    // stops it (review minor).
                    if ((closedOnly && !ClosedDue(company, order, reads)) || (closing && !IsClosed(company, order, reads)))
                    {
                        return null;
                    }

                    var settlements = reads.Get<ProductionVarianceState>(ProductionStreamsM2.Variance(company, order));
                    var month = ProductionVariances.Months(state, last).FirstOrDefault(m => ProductionVariances.Unsettled(state, settlements, m));
                    if (month == default)
                    {
                        return null;
                    }

                    if (requireCaughtUp && ProductionCloseBlockers.PendingDate(company, order, reads) is { } pending && pending <= ProductionVariances.End(month))
                    {
                        return null;
                    }

                    return ((DateOnly, string)?)(month, ProductionVariances.Fingerprint(state, month));
                },
                cancellationToken).ConfigureAwait(false);
            if (next is not { } found)
            {
                return;
            }

            var id = VarianceCommandId(Tenant, company, order, found.Item1, found.Item2);
            var result = await SendAsync(context, new SettleProductionVariances(id, order, found.Item1), cancellationToken).ConfigureAwait(false);
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            var outcome = result switch
            {
                { Duplicate: true } => CostBatchOutcome.Duplicate,
                { Committed: true } => CostBatchOutcome.Committed,
                _ when error?.Code is PeriodErrorCodes.NotOpen or PeriodErrorCodes.SoftClosed or PeriodErrorCodes.Closed => CostBatchOutcome.PeriodNotOpen,
                _ when error?.Code == ProductionErrors.CostUpToDate => CostBatchOutcome.UpToDate,
                _ => CostBatchOutcome.Refused,
            };
            attempts.Add(new ProductionCostBatchAttempt(company, order, 0, 0, null, null, id, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error));
            if (outcome is not CostBatchOutcome.Committed)
            {
                return;
            }
        }
    }

    /// <summary>The derived id of a fixed overhead settlement on given hours and actual.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="rule">The rule.</param>
    /// <param name="period">The month.</param>
    /// <param name="hours">H.</param>
    /// <param name="actual">F_actual.</param>
    /// <param name="count">The settlements of the rule and month so far (decision 96), so the id never repeats after the inputs change and change back.</param>
    /// <returns>The id.</returns>
    public static Guid SettlementCommandId(TenantId tenant, CompanyId company, string rule, DateOnly period, decimal hours, decimal actual, int count) =>
        DerivedIds.For(
            tenant,
            "manufacturing.fixed-overhead",
            company.Value.ToString("D", CultureInfo.InvariantCulture),
            rule,
            FixedOverhead.Text(period),
            hours.ToString("G29", CultureInfo.InvariantCulture),
            actual.ToString("G29", CultureInfo.InvariantCulture),
            count.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Settles again the settled months whose actual fixed overhead differs from the one they used (decision 83). Only the
    /// (rule, month) pairs of the lines the handled command <paramref name="commandId"/> posted to the rules' expense
    /// accounts are re-read (erratum E86): one explain per expense account, filtered by the command through the journal's
    /// command index (ADR 0039), so a command that posted to none of them costs no read per settled month. The filter is by
    /// command, not by "lines after the newest seen", because entry ids are taken at insert while commits run concurrently:
    /// a line can commit behind one already seen. With <paramref name="full"/> (a period opened, soft closed or reopened)
    /// every settled month is checked, as a safety net.
    /// </summary>
    private async Task ResettleTouchedAsync(
        CompanyId company, IExplainService explain, Guid commandId, bool full, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        var context = new CommandContext(Tenant, company, Actor);
        var pass = _passAccounts;
        var accounts = !full && pass?.GetValueOrDefault(company.Value) is { } known ? known : await Reads.ReadCommittedAsync(
            context,
            reads => (reads.Get<RecordKeys>(ManufacturingStreams.OverheadRuleDirectory(company))?.Keys ?? [])
                .Select(key => reads.Get<OverheadRuleState>(StreamId.For(ManufacturingStreams.OverheadRuleCategory, key)))
                .SelectMany(rule => rule?.Versions ?? [])
                .Where(v => v.Behaviour == OverheadBehaviour.Fixed)
                .SelectMany(v => v.ExpenseAccounts ?? [])
                .Distinct(StringComparer.Ordinal)
                .Order(StringComparer.Ordinal)
                .ToArray(),
            cancellationToken).ConfigureAwait(false);
        pass?[company.Value] = accounts;
        if (accounts.Length == 0)
        {
            return;
        }

        var touched = new HashSet<(string Account, DateOnly Month)>();
        if (!full && commandId != Guid.Empty)
        {
            foreach (var account in accounts)
            {
                long? after = null;
                while (true)
                {
                    var request = new ExplainRequest(new BalanceTarget(account, CommandId: commandId), ExplainRequest.MaxEntriesLimit, after) { NameAccounts = false };
                    if (await explain.ExplainAsync(context, request, cancellationToken).ConfigureAwait(false) is not { } page)
                    {
                        break;
                    }

                    foreach (var entry in page.Entries)
                    {
                        touched.Add((account, FixedOverhead.Month(entry.PostingDate)));
                    }

                    if (!page.Truncated || page.Entries.Count == 0)
                    {
                        break;
                    }

                    after = page.Entries[^1].Sequence;
                }
            }
        }

        if (!full && touched.Count == 0)
        {
            return;
        }

        var settled = await Reads.ReadCommittedAsync(
            context,
            reads =>
            {
                var found = new List<(FixedOverheadSettlementState Settlement, OverheadRuleVersion Version, decimal Hours)>();
                IEnumerable<(string Rule, DateOnly Month)> candidates = full
                    ? (reads.Get<RecordKeys>(ProductionStreamsM2.FixedOverheadHoursDirectory(company))?.Keys ?? [])
                        .Select(key => reads.Get<FixedOverheadHoursRow>(StreamId.For(ProductionStreamsM2.FixedOverheadHoursCategory, key)))
                        .Where(row => row is not null)
                        .Select(row => (row!.RuleCode, row.Period))
                    : (reads.Get<RecordKeys>(ManufacturingStreams.OverheadRuleDirectory(company))?.Keys ?? [])
                        .Select(key => reads.Get<OverheadRuleState>(StreamId.For(ManufacturingStreams.OverheadRuleCategory, key)))
                        .Where(rule => rule is not null)
                        .SelectMany(rule => touched
                            .Where(t => FixedOverhead.Version(rule, t.Month) is { Behaviour: OverheadBehaviour.Fixed } v && (v.ExpenseAccounts ?? []).Contains(t.Account, StringComparer.Ordinal))
                            .Select(t => (rule!.Code, t.Month)))
                        .Distinct()
                        .OrderBy(c => c.Month)
                        .ThenBy(c => c.Code, StringComparer.Ordinal);
                foreach (var (rule, month) in candidates)
                {
                    if (reads.Get<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverhead(company, rule, month)) is not { } settlement
                        || reads.Get<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHours(company, rule, month)) is not { } row
                        || FixedOverhead.Version(reads.Get<OverheadRuleState>(ManufacturingStreams.OverheadRule(company, rule)), month) is not { Behaviour: OverheadBehaviour.Fixed } version
                        || ManufacturingRules.CheckPeriod(company, month.AddMonths(1).AddDays(-1), ManufacturingRules.Name<SettleFixedOverhead>(), reads) is not null)
                    {
                        continue;
                    }

                    found.Add((settlement, version, FixedOverhead.Hours(row).Hours));
                }

                return found;
            },
            cancellationToken).ConfigureAwait(false);
        foreach (var (settlement, version, hours) in settled)
        {
            var actual = (await ProductionReads.ActualAsync(
                explain,
                context,
                (id, token) => Reads.ReadCommittedAsync(context, reads => reads.Get<DimensionSetState>(FinanceStreams.DimensionSet(company, id)), token),
                version,
                settlement.Period,
                cancellationToken).ConfigureAwait(false)).Sum(a => a.Amount);
            if (actual == settlement.ActualFixedOverhead)
            {
                continue;
            }

            var id = SettlementCommandId(Tenant, company, settlement.RuleCode, settlement.Period, hours, actual, settlement.Count);
            var result = await SendAsync(context, new SettleFixedOverhead(id, settlement.RuleCode, settlement.Period, actual), cancellationToken).ConfigureAwait(false);
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            var outcome = result switch
            {
                { Duplicate: true } => CostBatchOutcome.Duplicate,
                { Committed: true } => CostBatchOutcome.Committed,
                _ when error?.Code == ProductionErrors.CostUpToDate => CostBatchOutcome.UpToDate,
                _ => CostBatchOutcome.Refused,
            };
            attempts.Add(new ProductionCostBatchAttempt(company, settlement.RuleCode, 0, 0, null, null, id, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error));
        }
    }

    /// <summary>The derived id of a row batch.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="from">The first version.</param>
    /// <param name="to">The last version.</param>
    /// <returns>The id.</returns>
    public static Guid BatchCommandId(TenantId tenant, CompanyId company, string orderNo, long from, long to) =>
        DerivedIds.For(tenant, "manufacturing.cost-batch", company.Value.ToString("D", CultureInfo.InvariantCulture), orderNo, from.ToString(CultureInfo.InvariantCulture), to.ToString(CultureInfo.InvariantCulture));

    /// <summary>The derived id of a notice run.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="from">The first notice.</param>
    /// <param name="to">The last notice.</param>
    /// <returns>The id.</returns>
    public static Guid NoticeCommandId(TenantId tenant, CompanyId company, string orderNo, long from, long to) =>
        DerivedIds.For(tenant, "manufacturing.cost-notices", company.Value.ToString("D", CultureInfo.InvariantCulture), orderNo, from.ToString(CultureInfo.InvariantCulture), to.ToString(CultureInfo.InvariantCulture));

    private async Task LoopAsync(CompanyId company, string order, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        // After the batches, whether or not this call committed any (a redelivery, a person's adjust-cost), a closed order
        // is settled at once (#598, decision 93).
        // The check is made in the loop's last read (nothing left to cost), so it costs no extra transaction.
        if (await BatchLoopAsync(company, order, attempts, cancellationToken, checkClosed: true).ConfigureAwait(false))
        {
            await SettleVariancesAsync(company, order, DateOnly.MaxValue, attempts, cancellationToken, closedOnly: true).ConfigureAwait(false);
        }
    }

    /// <summary>Runs the order's cost batches; with <paramref name="checkClosed"/>, true when it ended caught up on a closed order with something to settle.</summary>
    private async Task<bool> BatchLoopAsync(CompanyId company, string order, List<ProductionCostBatchAttempt> attempts, CancellationToken cancellationToken, bool checkClosed = false)
    {
        var context = new CommandContext(Tenant, company, Actor);
        for (var round = 0; round < 10_000; round++)
        {
            var (next, due) = await Reads.ReadCommittedAsync(
                context,
                reads =>
                {
                    var batch = Next(company, order, reads);
                    return (batch, batch is null && checkClosed && ClosedDue(company, order, reads));
                },
                cancellationToken).ConfigureAwait(false);
            if (next is null)
            {
                return due;
            }

            var (command, from, to, fromNotice, toNotice) = next.Value;
            var result = await SendAsync(context, command, cancellationToken).ConfigureAwait(false);
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            var outcome = result switch
            {
                { Duplicate: true } => CostBatchOutcome.Duplicate,
                { Committed: true } => CostBatchOutcome.Committed,
                _ => error?.Code switch
                {
                    ProductionErrors.StaleBatch => CostBatchOutcome.Stale,
                    ProductionErrors.CostUpToDate => CostBatchOutcome.UpToDate,
                    ProductionErrors.SourcePending => CostBatchOutcome.SourcePending,
                    PeriodErrorCodes.NotOpen => CostBatchOutcome.PeriodNotOpen,
                    _ => CostBatchOutcome.Refused,
                },
            };
            attempts.Add(new ProductionCostBatchAttempt(company, order, from, to, fromNotice, toNotice, command.CommandId, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error));
            if (outcome is not (CostBatchOutcome.Committed or CostBatchOutcome.Duplicate or CostBatchOutcome.Stale))
            {
                return false;
            }
        }

        return false;
    }

    private (AdjustProductionCost Command, long From, long To, long? FromNotice, long? ToNotice)? Next(CompanyId company, string order, IReadContext reads) =>
        NextBatch(Tenant, company, order, reads);

    /// <summary>
    /// The next batch of an order: its notices first while one of them is dated before the next row, else its rows of one date
    /// (<see cref="ProductionCostSequence"/>, which the command asks too, so it accepts what is offered here); null when nothing
    /// is pending. The worker runs it, and the production-order record's <i>Update cost</i> prefills it
    /// (docs/specs/production-web.md).
    /// </summary>
    internal static (AdjustProductionCost Command, long From, long To, long? FromNotice, long? ToNotice)? NextBatch(TenantId tenant, CompanyId company, string order, IReadContext reads)
    {
        var state = ProductionCostRows.Get(reads, company, order);
        var position = state?.Position ?? 0;
        var sequence = new ProductionCostSequence(company, order, state, reads);
        if (reads.Get<ProductionMovementRow>(ProductionStreams.Movement(company, order, position + 1)) is { } first
            && sequence.Rows(first).Rows is { Count: > 0 } rows)
        {
            var last = rows[^1].Version;
            return (new AdjustProductionCost(BatchCommandId(tenant, company, order, position + 1, last), order, position + 1, last), position + 1, last, null, null);
        }

        if (sequence.Notices() is { Count: > 0 } notices)
        {
            var (from, to) = (notices[0].N, notices[^1].N);
            return (new AdjustProductionCost(NoticeCommandId(tenant, company, order, from, to), order, Sources: new CostNoticeRun(from, to)), position + 1, position, from, to);
        }

        return null;
    }
}
