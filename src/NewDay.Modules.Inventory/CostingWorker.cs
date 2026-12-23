using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>What became of one <c>cost.adjust</c> the worker sent.</summary>
public enum CostBatchOutcome
{
    /// <summary>The batch committed.</summary>
    Committed,

    /// <summary>The batch had already committed under its derived id.</summary>
    Duplicate,

    /// <summary>Refused <c>cost.stale-batch</c>: another batch moved the position first.</summary>
    Stale,

    /// <summary>Refused <c>cost.up-to-date</c>: nothing to cost.</summary>
    UpToDate,

    /// <summary>Refused <c>cost.source-pending</c>: the source of a cross-stream follows line, or a movement a notice names, is not costed yet.</summary>
    SourcePending,

    /// <summary>Refused <c>period.not-open</c>: no date accepts the adjustment yet.</summary>
    PeriodNotOpen,

    /// <summary>Refused for another reason: the item and location stays pending.</summary>
    Refused,
}

/// <summary>One <c>cost.adjust</c> the worker sent, and its outcome.</summary>
/// <param name="Company">The company.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="LocationCode">The location.</param>
/// <param name="FromVersion">The from version as sent.</param>
/// <param name="ToVersion">The to version as sent.</param>
/// <param name="CommandId">The derived command id.</param>
/// <param name="Outcome">The outcome.</param>
/// <param name="Error">The refusal's first error, or null.</param>
public sealed record CostBatchAttempt(CompanyId Company, string ItemNo, string LocationCode, long FromVersion, long ToVersion, Guid CommandId, CostBatchOutcome Outcome, TypedError? Error = null)
{
    /// <summary>The notice run the batch applied (part C), or null for a batch of movements or a forwarding page.</summary>
    public CostNoticeRun? Notices { get; init; }

    /// <summary>True for a batch that continued a pending forwarding page (part C).</summary>
    public bool Forwarding { get; init; }
}

/// <summary>A failure while costing one item and location: names them and their company, and wraps what was thrown.</summary>
public sealed class CostingFailedException : Exception
{
    /// <summary>Creates the failure.</summary>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    /// <param name="inner">What was thrown.</param>
    public CostingFailedException(CompanyId company, string itemNo, string locationCode, Exception inner)
        : base($"Costing {itemNo} at {locationCode} of company {company.Value} failed: {inner?.Message}", inner)
    {
        Company = company;
        ItemNo = itemNo;
        LocationCode = locationCode;
    }

    /// <summary>The company.</summary>
    public CompanyId Company { get; }

    /// <summary>The item.</summary>
    public string ItemNo { get; }

    /// <summary>The location.</summary>
    public string LocationCode { get; }
}

/// <summary>
/// The costing worker (docs/specs/costing.md, "The worker"): handed every committed event once or more, it costs each item
/// and location whose movements are past its cost position by sending <c>cost.adjust</c> batches under derived ids, as the
/// system actor <c>inventory.costing</c>. It reads committed state only (the cost streams, the movement rows and the
/// directory), never a stock stream, and takes no locks. Redelivery, a second worker or a crash end only in skips,
/// duplicates and stale refusals (COST73). The host runs it in <c>CostingService</c>; tests drive it directly.
/// </summary>
public sealed partial class CostingWorker
{
    /// <summary>The most movements one batch the worker sends may span (toVersion at most fromVersion + 499); a batch never costs more than 500 lines.</summary>
    private const long MaxBatchMovements = CostAdjustment.MaxBatchLines;

    /// <summary>A guard against a loop that would never end (a batch is at most 500 movements, so this is far beyond any backlog step).</summary>
    private const int MaxRounds = 100_000;

    private readonly IKernel _kernel;
    private readonly ICommittedReads _reads;
    private readonly TenantId _tenant;
    private readonly SortedSet<Guid> _companies = [];

    /// <summary>
    /// Per item and location, the command of the batch this worker committed last, when that batch left nothing to cost
    /// (<see cref="LeftNothing"/>). Its own <c>cost.applied</c> then needs no read. A memory only: without it, after a
    /// restart, the event is read for as any other. The pass over the pending items (<see cref="CostPendingAsync"/>) runs
    /// beside the events and shares it. It stays true in whatever order the two act on an item: it speaks of one batch, and
    /// what came after that batch's read has an event of its own, which is read for. Guarded by <see cref="_companies"/>.
    /// </summary>
    private readonly Dictionary<(CompanyId Company, string Item, string Location), Guid> _caughtUp = [];

    /// <summary>Creates a worker for one tenant.</summary>
    /// <param name="kernel">The kernel it sends <c>cost.adjust</c> to.</param>
    /// <param name="reads">Committed reads of the same kernel.</param>
    /// <param name="tenant">The tenant.</param>
    public CostingWorker(IKernel kernel, ICommittedReads reads, TenantId tenant)
    {
        ArgumentNullException.ThrowIfNull(kernel);
        ArgumentNullException.ThrowIfNull(reads);
        _kernel = kernel;
        _reads = reads;
        _tenant = tenant;
    }

    /// <summary>The system actor the worker sends its batches as.</summary>
    public static Actor Actor { get; } = new("inventory.costing", ActorKind.System);

    /// <summary>
    /// Asked before every command, once what the command needs was read; what it throws ends the work as it is. A host that
    /// runs the worker under a lease asks here whether it still has the lease (#906). Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>The derived id of a batch: from the tenant, company, item, location and the range as sent.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="itemNo">The item.</param>
    /// <param name="locationCode">The location.</param>
    /// <param name="fromVersion">The from version as sent.</param>
    /// <param name="toVersion">The to version as sent.</param>
    public static Guid BatchCommandId(TenantId tenant, CompanyId company, string itemNo, string locationCode, long fromVersion, long toVersion) =>
        DerivedIds.For(
            tenant,
            "inventory.cost-batch",
            company.Value.ToString("D", CultureInfo.InvariantCulture),
            itemNo,
            locationCode,
            fromVersion.ToString(CultureInfo.InvariantCulture),
            toVersion.ToString(CultureInfo.InvariantCulture));

    /// <summary>
    /// Handles one committed event: a stock movement past the position costs its item and location; a <c>cost.applied</c>
    /// continues its item and location and wakes its dependants; a period opened, soft-closed or reopened retries every
    /// pending item and location of the company. Anything else is ignored. One that fails does not keep the others from their
    /// turn; what failed is thrown at the end (<see cref="Failures"/>).
    /// </summary>
    /// <param name="recorded">The event as committed.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Every <c>cost.adjust</c> sent, in order.</returns>
    /// <exception cref="CostingFailedException">One item and location failed.</exception>
    /// <exception cref="AggregateException">Several failed: a <see cref="CostingFailedException"/> for each.</exception>
    public async Task<IReadOnlyList<CostBatchAttempt>> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        var attempts = new List<CostBatchAttempt>();
        await HandleAsync(recorded, attempts, cancellationToken).ConfigureAwait(false);
        return attempts;
    }

    /// <summary>As <see cref="HandleAsync(RecordedEvent, CancellationToken)"/>; the caller has what was sent also when it throws.</summary>
    /// <param name="recorded">The event as committed.</param>
    /// <param name="attempts">Gets every <c>cost.adjust</c> sent, in order.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    public async Task HandleAsync(RecordedEvent recorded, ICollection<CostBatchAttempt> attempts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(attempts);
        if (CompanyOf(recorded.Stream) is not { } company)
        {
            return;
        }

        if (recorded.Event is StockMovementPosted or CostApplied)
        {
            lock (_companies)
            {
                _companies.Add(company.Value);
            }
        }

        var failures = new Failures(DatabaseAnswersAsync, cancellationToken);
        switch (recorded.Event)
        {
            case StockMovementPosted moved:
                await RunAsync(company, new(moved.ItemNo, moved.LocationCode), moved.Version, attempts, cancellationToken).ConfigureAwait(false);
                break;

            case CostApplied applied:
                if (!IsCaughtUp(company, applied, recorded.CommandId))
                {
                    await RunEachAsync(company, [new(applied.ItemNo, applied.LocationCode)], attempts, failures, cancellationToken).ConfigureAwait(false);
                }

                await RunEachAsync(company, applied.Dependants, attempts, failures, cancellationToken).ConfigureAwait(false);
                break;

            case ICostDependants sender:
                // Another costing (a production order's) sent notices to these stock streams (part C).
                await RunEachAsync(company, sender.Dependants, attempts, failures, cancellationToken).ConfigureAwait(false);
                break;

            case PeriodOpened or PeriodSoftClosed or PeriodReopened:
                await RunEachAsync(company, await PendingAsync(company, cancellationToken).ConfigureAwait(false), attempts, failures, cancellationToken).ConfigureAwait(false);
                break;
        }

        failures.ThrowIfAny();
    }

    /// <summary>
    /// Forgets that the items and locations <paramref name="committed"/> sent notices to were left caught up, and no
    /// others, so the next event of each is read for. The worker does it for its own batches. A host that hands on events
    /// in a fixed order calls it with what another worker just committed, when the very next event is to find the notice as
    /// it would without the memory; a host that does not call it finds the notice when the event that carries it arrives.
    /// </summary>
    /// <param name="committed">A committed result; events that send no notice are ignored.</param>
    public void ForgetCaughtUp(ExecutionResult committed)
    {
        ArgumentNullException.ThrowIfNull(committed);
        lock (_companies)
        {
            foreach (var recorded in committed.Events)
            {
                if (recorded.Event is ICostDependants sender && CompanyOf(recorded.Stream) is { } company)
                {
                    foreach (var woken in sender.Dependants)
                    {
                        _caughtUp.Remove((company, woken.ItemNo, woken.LocationCode));
                    }
                }
            }
        }
    }

    /// <summary>
    /// Whether <paramref name="applied"/> is the batch that left its item and location caught up when this worker committed
    /// it: then there is nothing to read. What came later (a movement, a notice, a period) has its own event, delivered
    /// after that commit, and that event is read for.
    /// </summary>
    private bool IsCaughtUp(CompanyId company, CostApplied applied, Guid commandId)
    {
        lock (_companies)
        {
            var key = (company, applied.ItemNo, applied.LocationCode);
            return _caughtUp.TryGetValue(key, out var last) && last == commandId && _caughtUp.Remove(key);
        }
    }

    /// <summary>
    /// The period-end pass (docs/specs/manufacturing.md, "Cyclic production (M3b)", erratum E61): for every company the
    /// worker has seen and every cycle with activity in a period whose last day is before <paramref name="today"/>, oldest
    /// period first, it sends <c>cost.settle-cycle</c> when the settlement is missing, stale or has a page left (one per
    /// cycle per call), under an id derived from company, key, period, fingerprint and cursor, so a repeated pass is a
    /// duplicate. Workers have no clock: the host calls it on its schedule.
    /// </summary>
    /// <param name="today">The host's day.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>Every settlement sent, in order.</returns>
    public Task<IReadOnlyList<CycleSettlementAttempt>> SettleCyclesAsync(DateOnly today, CancellationToken cancellationToken = default) =>
        SettleCyclesAsync((_, _) => today, [], cancellationToken);

    /// <summary>
    /// The hosted period-end pass: as <see cref="SettleCyclesAsync(DateOnly, CancellationToken)"/>, with each company's
    /// today worked out from <paramref name="now"/> in the company's time zone (<see cref="CompanyTime"/>), for the
    /// companies the worker has seen and <paramref name="companies"/> (those with cycle activity, read by the host so a
    /// restart forgets none).
    /// </summary>
    /// <param name="now">The host's clock.</param>
    /// <param name="companies">More companies to settle.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    internal Task<IReadOnlyList<CycleSettlementAttempt>> SettleCyclesAsync(DateTimeOffset now, IReadOnlyCollection<CompanyId> companies, CancellationToken cancellationToken) =>
        SettleCyclesAsync(
            (company, reads) => CompanyTime.Today(now, reads.Provide(CompanyTime.Zone, new CompanyTimeZoneRequest(company))),
            companies,
            cancellationToken);

    private async Task<IReadOnlyList<CycleSettlementAttempt>> SettleCyclesAsync(Func<CompanyId, IReadContext, DateOnly> todayOf, IReadOnlyCollection<CompanyId> more, CancellationToken cancellationToken)
    {
        SortedSet<Guid> companies;
        lock (_companies)
        {
            companies = [.. _companies];
        }

        companies.UnionWith(more.Select(c => c.Value));
        var attempts = new List<CycleSettlementAttempt>();
        foreach (var id in companies)
        {
            var company = new CompanyId(id);
            var context = Context(company);
            // The pass starts on its own, so it leaves an archived company out: its cycle plans are not even asked for
            // (spec company-archive CA43). Settling the cost of a movement, which follows an event, is not stopped.
            var plans = await _reads.ReadCommittedAsync(
                context,
                reads => CompanyArchive.IsArchived(reads, company)
                    ? (IReadOnlyList<CyclePlan>)[]
                    : reads.Provide(InventorySlots.CyclePlans, new CyclePlanRequest(company, todayOf(company, reads))),
                cancellationToken).ConfigureAwait(false);
            foreach (var plan in plans)
            {
                var period = plan.Period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
                var commandId = DerivedIds.For(_tenant, "inventory.cost-cycle", Text(company), plan.CycleKey, period, plan.Fingerprint, plan.Cursor is { } cursor ? Text(cursor) : "-");
                if (BeforeStep is { } before)
                {
                    await before(cancellationToken).ConfigureAwait(false);
                }

                var result = await _kernel.ExecuteAsync(context, CommandPlan.Of(new SettleCostCycle(commandId, plan.CycleKey, plan.Period, plan.UseFixedValues)), cancellationToken).ConfigureAwait(false);
                TransientResultException.ThrowIfTransient(result); // as a conflict: the pass runs again (decision 18)
                var error = result.Errors.Count > 0 ? result.Errors[0] : null;
                var outcome = result switch
                {
                    { Duplicate: true } => CostBatchOutcome.Duplicate,
                    { Committed: true } => CostBatchOutcome.Committed,
                    _ => error?.Code == CycleErrors.UpToDate ? CostBatchOutcome.UpToDate : CostBatchOutcome.Refused,
                };
                attempts.Add(new CycleSettlementAttempt(company, plan.CycleKey, period, commandId, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error));
            }
        }

        return attempts;
    }

    /// <summary>The loop for one item and location; a failure is thrown as <see cref="CostingFailedException"/> naming them.</summary>
    private async Task RunAsync(CompanyId company, StockStreamRef stock, long? eventVersion, ICollection<CostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        try
        {
            await LoopAsync(company, stock.ItemNo, stock.LocationCode, eventVersion, attempts, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            throw new CostingFailedException(company, stock.ItemNo, stock.LocationCode, e);
        }
    }

    /// <summary>The loop for one item and location (costing.md, "The loop for one item and location").</summary>
    private async Task LoopAsync(CompanyId company, string item, string location, long? eventVersion, ICollection<CostBatchAttempt> attempts, CancellationToken cancellationToken)
    {
        var context = Context(company);
        for (var round = 0; round < MaxRounds; round++)
        {
            var work = await _reads.ReadCommittedAsync(context, reads => Work(company, item, location, eventVersion, reads), cancellationToken).ConfigureAwait(false);
            var (position, newest) = (work.Position, work.Newest);
            if (eventVersion is { } version && version <= position && work.Forward is null && work.Notices is null)
            {
                return;
            }

            eventVersion = null;
            CostBatchAttempt attempt;
            ExecutionResult? rows = null;

            // A notice of more than 500 lines, stored before #1005, is applied in parts. Each part and its pages have ids of their own.
            string[] part = work.AppliedLines is { } lines ? [Text(lines)] : [];
            if (work.Forward is { } forward)
            {
                // Takes that earlier batches did not get to: the next forwarding page goes first (part C). A page saves the row of the first
                // layer that waits, so the row's version tells it from an earlier one that found the layer at the same take (#976).
                var id = DerivedIds.For(_tenant, "inventory.cost-forward", [Text(company), item, location, Text(position), Text(work.Applied), Text(forward.Version), Text(forward.Line), Text(work.LayerVersion), Text(work.Cursor), .. part]);
                (attempt, _) = await SendAsync(context, new AdjustCost(id, item, location), position, position, cancellationToken).ConfigureAwait(false);
                attempt = attempt with { Forwarding = true };
            }
            else if (work.Notices is { } run && (newest <= position || work.NoticesFirst))
            {
                var id = DerivedIds.For(_tenant, "inventory.cost-notices", [Text(company), item, location, Text(run.FromNotice), Text(run.ToNotice), .. part]);
                (attempt, _) = await SendAsync(context, new AdjustCost(id, item, location, Sources: run), position + 1, position, cancellationToken).ConfigureAwait(false);
                attempt = attempt with { Notices = run };
            }
            else if (newest > position)
            {
                (attempt, rows) = await RowsAsync(context, company, item, location, position, newest, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                return;
            }

            attempts.Add(attempt);
            if (attempt.Outcome is not (CostBatchOutcome.Committed or CostBatchOutcome.Duplicate or CostBatchOutcome.Stale))
            {
                return;
            }

            if (attempt.Outcome == CostBatchOutcome.Committed && rows is not null && work.Notices is null && LeftNothing(rows, item, location, position, newest))
            {
                // The read before the batch and the batch itself say there is nothing left; reading again would only see
                // what committed in between, and each of those has its own event still to come. The exception: when that
                // event is skipped because this item failed on it (CostingService), a notice this read would have found
                // waits for the next pass, the item's next movement or a period event; cost.pending shows it, so the period
                // does not close over it.
                lock (_companies)
                {
                    _caughtUp[(company, item, location)] = attempt.CommandId;
                }

                return;
            }
        }
    }

    /// <summary>
    /// Whether a committed batch of movements left its item and location with nothing to cost: it reached
    /// <paramref name="newest"/>, which was the last movement there was (not the 500th on from the position, where the
    /// search for it stops), it left no forwarding page, and it sent its own stream no notice.
    /// </summary>
    private static bool LeftNothing(ExecutionResult result, string item, string location, long position, long newest) =>
        newest - position < MaxBatchMovements
        && result.Events.Select(e => e.Event).OfType<CostApplied>().LastOrDefault(a => a.ItemNo == item && a.LocationCode == location) is { Forwarding.Count: 0 } applied
        && applied.ToVersion >= newest
        && !result.Events.Select(e => e.Event).OfType<ICostDependants>().Any(e => e.Dependants.Contains(new StockStreamRef(item, location)));

    private Task<(CostBatchAttempt Attempt, ExecutionResult Result)> RowsAsync(CommandContext context, CompanyId company, string item, string location, long position, long newest, CancellationToken cancellationToken)
    {
        var from = position + 1;
        var id = BatchCommandId(_tenant, company, item, location, from, newest);
        return SendAsync(context, new AdjustCost(id, item, location, from, newest), from, newest, cancellationToken);
    }

    private async Task<(CostBatchAttempt Attempt, ExecutionResult Result)> SendAsync(CommandContext context, AdjustCost command, long from, long to, CancellationToken cancellationToken)
    {
        if (BeforeStep is { } before)
        {
            await before(cancellationToken).ConfigureAwait(false);
        }

        var result = await _kernel.ExecuteAsync(context, CommandPlan.Of(command), cancellationToken).ConfigureAwait(false);

        // kernel.locks-exhausted is of the moment (period-close decision 18): not a Refused outcome, which would leave the
        // item pending until something tries it again; thrown, as a conflict is, for the subscriber to deliver the event again.
        TransientResultException.ThrowIfTransient(result);
        if (result.Committed)
        {
            ForgetCaughtUp(result); // Whoever the batch sent a notice to is not caught up any more.
        }

        var error = result.Errors.Count > 0 ? result.Errors[0] : null;
        var outcome = result switch
        {
            { Duplicate: true } => CostBatchOutcome.Duplicate,
            { Committed: true } => CostBatchOutcome.Committed,
            _ => error?.Code switch
            {
                InventoryErrors.CostStaleBatch => CostBatchOutcome.Stale,
                InventoryErrors.CostUpToDate => CostBatchOutcome.UpToDate,
                InventoryErrors.CostSourcePending => CostBatchOutcome.SourcePending,
                PeriodErrorCodes.NotOpen => CostBatchOutcome.PeriodNotOpen,
                _ => CostBatchOutcome.Refused,
            },
        };
        return (new CostBatchAttempt(context.Company, command.ItemNo, command.LocationCode, from, to, command.CommandId, outcome, outcome is CostBatchOutcome.Committed or CostBatchOutcome.Duplicate ? null : error), result);
    }

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);

    private static string Text(CompanyId company) => company.Value.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>
    /// What is left to cost for one item and location: the movement range (<see cref="Range"/>), a pending forwarding page,
    /// and the inbox's unapplied notices, with whether they go before the next movement (<see cref="ItemCostSequence"/>, the
    /// rule <c>cost.adjust</c> checks a batch by).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="item">The item.</param>
    /// <param name="location">The location.</param>
    /// <param name="eventVersion">The movement the event being handled posted, likely the next one to cost; a guess, to read ahead (ADR 0047).</param>
    /// <param name="reads">The read context.</param>
    private static Pending Work(CompanyId company, string item, string location, long? eventVersion, IReadContext reads)
    {
        List<StreamId> soon = [InventoryStreams.Cost(company, item, location), InventoryM2Streams.CostInbox(company, InventoryM2Streams.StockTarget(item, location))];
        if (eventVersion is { } version)
        {
            soon.Add(InventoryStreams.Movement(company, item, location, version));
            soon.Add(InventoryStreams.Movement(company, item, location, version + 1));
        }

        reads.Prefetch(soon);
        var (position, newest) = Range(company, item, location, reads);
        var state = reads.Get<CostState>(InventoryStreams.Cost(company, item, location));
        var inbox = reads.Get<CostInboxState>(InventoryM2Streams.CostInbox(company, InventoryM2Streams.StockTarget(item, location)));
        var forward = state?.Forwarding is { Count: > 0 } forwarding ? forwarding[0] : null;
        var (layer, layerVersion) = forward is null ? (null, 0L) : reads.GetWithVersion<CostLayerState>(InventoryM2Streams.CostLayer(company, item, location, forward.Version, forward.Line));
        var cursor = layer?.Cursor ?? 0;
        if (inbox is null || inbox.Applied >= inbox.Counter)
        {
            return new Pending(position, newest, forward, layerVersion, cursor, inbox?.Applied ?? 0, null, null, false);
        }

        var sequence = new ItemCostSequence(company, inbox.Target, position, inbox, reads);
        var first = newest <= position || reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item, location, position + 1)) is not { } next
            || sequence.Before(next.PostingDate).NoticesFrom is not null;

        // The run's notices are read only when it is sent. While the movements go first it is all that is left.
        var last = first && forward is null && sequence.NextRun() is { Count: > 0 } run ? run[^1].N : inbox.Counter;
        return new Pending(position, newest, forward, layerVersion, cursor, inbox.Applied, inbox.AppliedLines, new CostNoticeRun(inbox.Applied + 1, last), first);
    }

    private sealed record Pending(long Position, long Newest, CostForwarding? Forward, long LayerVersion, int Cursor, long Applied, int? AppliedLines, CostNoticeRun? Notices, bool NoticesFirst);

    private CommandContext Context(CompanyId company) => new(_tenant, company, Actor);

    /// <summary>
    /// The cost position and the newest movement row a batch from position + 1 may reach (at most 500 movements on):
    /// found by doubling, then halving, over the movement rows, which are written in version order. Never a stock stream.
    /// </summary>
    private static (long Position, long Newest) Range(CompanyId company, string item, string location, IReadContext reads)
    {
        var position = reads.Get<CostState>(InventoryStreams.Cost(company, item, location))?.Position ?? 0;
        bool Exists(long version) => reads.Get<StockMovementRow>(InventoryStreams.Movement(company, item, location, version)) is not null;
        var from = position + 1;
        if (!Exists(from))
        {
            return (position, position);
        }

        var cap = from + MaxBatchMovements - 1;
        long low = from, high, step = 1;
        while (true)
        {
            var probe = low + step;
            if (probe > cap)
            {
                high = cap + 1;
                break;
            }

            if (!Exists(probe))
            {
                high = probe;
                break;
            }

            low = probe;
            step *= 2;
        }

        while (high - low > 1)
        {
            var middle = low + ((high - low) / 2);
            if (Exists(middle))
            {
                low = middle;
            }
            else
            {
                high = middle;
            }
        }

        return (position, low);
    }

    private static CompanyId? CompanyOf(StreamId stream) =>
        Guid.TryParse(InventoryStreams.CompanyOf(stream), out var company) ? new CompanyId(company) : null;
}
