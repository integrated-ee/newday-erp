using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Planning;

/// <summary>
/// The whole-plan computation both plan queries page over (docs/specs/planning.md "Result", erratum PE1), the three plan
/// queries and the two record lists. A plan is computed per read from committed state, O(scope) (decision 14); nothing is
/// stored.
/// </summary>
public static class PlanningReads
{
    /// <summary>The list index of item planning parameters: the company, item and location partitions.</summary>
    internal const string ParameterIndex = "planning.item-parameters";

    /// <summary>The list index of sourcing versions: one entry per version, in the company and item partitions.</summary>
    internal const string SourcingIndex = "planning.sourcing-versions";

    /// <summary>The list index of cut patterns (P2): the company and item partitions, key item then alternative.</summary>
    internal const string CutPatternIndex = "planning.cut-patterns";

    private const string CursorPrefix = "p1.";

    /// <summary>
    /// The plan of <paramref name="request"/> over committed state. Refusals throw <see cref="QueryRefusedException"/>
    /// (<c>query.parameter-required</c>, <c>query.parameter-invalid</c>, <c>item.not-found</c>, <c>location.not-found</c>,
    /// <c>planning.cycle-in-scope</c>, <c>planning.scope-too-large</c>, <c>planning.amount-out-of-range</c>, and the
    /// kernel's <c>kernel.rule-*</c> refusals unchanged). Reads no clock: a null <c>asOf</c> is <see cref="ReadScope.Today"/>.
    /// With <see cref="ReadScope.Rules"/>, the planning rules (<see cref="PlanningRules.Slots"/>) are asked through a rule session run as rule-bindings §3
    /// says, and the basis also covers the session's reads (docs/specs/planning-extensions.md decision 7); without it,
    /// every rule is built-in.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="request">The read's parameters.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<PlanResult> PlanAsync(ReadScope scope, PlanRequest request, CancellationToken cancellationToken = default)
    {
        var input = await PlanLoader.LoadAsync(scope, request, cancellationToken).ConfigureAwait(false);
        if (scope.Rules is null)
        {
            return await RunAsync(scope, input, PlanningRuleAsks.BuiltIn, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            return await RunWithRulesAsync(scope, scope.Rules, input, cancellationToken).ConfigureAwait(false);
        }
        catch (RuleRefusedException e)
        {
            // Decision 8 and erratum PXE2: the kernel's typed error, unchanged; never a partial plan.
            throw new QueryRefusedException(e.Error);
        }
    }

    /// <summary>The passes of rule-bindings §3 around the planner: a discovery pass when a provider has a prefetch, one load, then real passes.</summary>
    private static async Task<PlanResult> RunWithRulesAsync(ReadScope scope, IReadSideRules rules, PlanInput input, CancellationToken ct)
    {
        var session = await rules.OpenAsync(PlanningRules.Slots, input.Items.Count, ct).ConfigureAwait(false);
        // The sourcing rule's bound provider as the session loaded it (one snapshot with the plan): the name the warning
        // planning.sourcing-declined gives; null when only refinements could decline.
        var asks = PlanningRuleAsks.On(session, session.BoundProvider(PlanningRules.SourcingChoiceSlot));
        if (session.NeedsDiscovery)
        {
            session.BeginPass(discovery: true);
            try
            {
                await RunAsync(scope, input, asks, ct).ConfigureAwait(false);
            }
            catch (Exception e) when (e is StreamNotLoadedException or RuleRefusedException or QueryRefusedException)
            {
                // A discovery pass only collects what to load; its result and refusals are discarded (the real pass decides).
            }

            await session.LoadPendingAsync(ct).ConfigureAwait(false);
        }

        // Each real pass that stops loads the stream it stopped on, and the loads are capped at 64 + 2 × items. A pass
        // that stops on the stream the previous pass stopped on was not stopped by the session (it would have loaded it):
        // another pass would stop there again, so it is rethrown at once.
        var passes = 64 + (2 * input.Items.Count) + 2;
        StreamId? stoppedOn = null;
        PlanResult result;
        while (true)
        {
            session.BeginPass(discovery: false);
            try
            {
                result = await RunAsync(scope, input, asks, ct).ConfigureAwait(false);
                break;
            }
            catch (StreamNotLoadedException missing) when (--passes > 0 && missing.Stream != stoppedOn)
            {
                stoppedOn = missing.Stream;
                await session.LoadPendingAsync(ct).ConfigureAwait(false);
            }
        }

        var reads = session.Reads;
        return reads.Count == 0 ? result : Rebase(result, PlanLoader.BasisOf(input, reads));
    }

    /// <summary><paramref name="plan"/> with <paramref name="basis"/> on its header and every row.</summary>
    private static PlanResult Rebase(PlanResult plan, string basis) => new(
        plan.Header with { Basis = basis },
        [.. plan.Requirements.Select(r => r with { Basis = basis })],
        [.. plan.Proposals.Select(p => p with { Basis = basis })]);

    /// <summary>One run of the planner over <paramref name="input"/>, with the finance module's rate lookup.</summary>
    private static async Task<PlanResult> RunAsync(ReadScope scope, PlanInput input, IPlanningRules rules, CancellationToken cancellationToken)
    {
        if (!input.Items.Any(i => i.Sourcings.Count > 0 || i.IsCut))
        {
            // No sourcing or cut material price in the scope: no price to convert.
            return Planner.Plan(input, (_, _) => (1m, null), rules);
        }

        // The rates through the finance module's own lookup (the rules a posting uses), over the states the loader read
        // and so the basis covers; only the rate calendars (a provider slot) are asked of committed reads.
        var committed = scope.Committed
            ?? scope.State as ICommittedReads
            ?? scope.Services?.GetService(typeof(ICommittedReads)) as ICommittedReads;
        var context = new CommandContext(scope.Tenant, scope.Company, new Actor("planning.read", ActorKind.System));
        // Without a host-supplied ICommittedReads (for example direct read-scope calls in tests),
        // LoadedReads answers provider slots (the rate calendars) as absent on purpose so no rate-outdated
        // calendar check runs; with ICommittedReads, both hosting paths share the same provider slots.
        if (committed is null)
        {
            return Planner.Plan(input, Rates(input, new LoadedReads(input, context, null)), rules);
        }

        return await committed.ReadCommittedAsync(
            context,
            reads => Planner.Plan(input, Rates(input, new LoadedReads(input, context, reads)), rules),
            cancellationToken).ConfigureAwait(false);
    }

    private static RateLookup Rates(PlanInput input, IReadContext reads) => (currency, date) =>
    {
        var lookup = ExchangeRates.Lookup(input.Company, currency, date, "itemNo", reads);
        return lookup.Error is { } error ? (0m, error.Code) : (lookup.Rate, null);
    };

    /// <summary>
    /// A read context over the plan's loaded finance states (the company and the sourcing currencies): every other stream
    /// reads as absent. Provider slots (the rate calendars) go to <c>inner</c>, or answer nothing without it.
    /// </summary>
    private sealed class LoadedReads(PlanInput input, CommandContext context, IReadContext? inner) : IReadContext
    {
        public CommandContext Context => context;

        public TState? Get<TState>(StreamId stream)
            where TState : class
        {
            if (stream == FinanceStreams.Company(input.Company))
            {
                return input.CompanyRecord as TState;
            }

            return stream.Category == FinanceStreams.CurrencyCategory
                ? input.Currencies.FirstOrDefault(c => FinanceStreams.Currency(input.Company, c.Key) == stream).Value as TState
                : null;
        }

        public TState? GetVersion<TState>(StreamId record, long version)
            where TState : class => null;

        public TValue Use<TState, TValue>(StreamId stream, Func<TState?, TValue> select)
            where TState : class => select(Get<TState>(stream));

        // A stream exists when it is one of the loaded states, as Get answers it: every other stream reads as absent.
        public bool Exists(StreamId stream) => Get<object>(stream) is not null;

        public TResult Provide<TRequest, TResult>(ProviderSlot<TRequest, TResult> slot, TRequest request) =>
            inner is null ? default! : inner.Provide(slot, request);

        // Catalog configuration: from inner. Without it this context knows no record reads, and says so as the
        // interface's default does rather than answer a "no" it does not know.
        public bool TakesAttachments(string category) =>
            inner?.TakesAttachments(category) ?? throw new NotSupportedException("This read context knows no record reads.");
    }

    // ---- the plan queries --------------------------------------------------------------------------------------------------

    /// <summary><c>planning.requirements</c>: the plan's rows, paged over the whole plan.</summary>
    internal static Task<QueryPage> RequirementsAsync(ReadScope scope, QueryRequest request, CancellationToken ct) =>
        PagedAsync(scope, request, PlanningReadNames.Requirements, plan => plan.Requirements, ct);

    /// <summary><c>planning.proposals</c>: the plan's proposals, paged over the whole plan.</summary>
    internal static Task<QueryPage> ProposalsAsync(ReadScope scope, QueryRequest request, CancellationToken ct) =>
        PagedAsync(scope, request, PlanningReadNames.Proposals, plan => plan.Proposals, ct);

    /// <summary><c>planning.plan</c> (erratum PE13): one row, the header with the plan's status; never a cursor.</summary>
    internal static async Task<QueryPage> PlanRowAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var plan = await PlanAsync(scope, Parse(request), ct).ConfigureAwait(false);
        return new QueryPage([ToPlanRow(plan, Parse(request))], null);
    }

    /// <summary>The <c>planning.plan</c> row of <paramref name="plan"/>.</summary>
    internal static PlanRow ToPlanRow(PlanResult plan, PlanRequest request)
    {
        var header = plan.Header;
        var status = plan.Requirements.Select(r => r.Status).DefaultIfEmpty(CoverageStatus.Covered).MaxBy(Rank);
        var items = string.Join(",", request.ItemNos.Select(i => i.Trim()).Where(i => i.Length > 0).Distinct(StringComparer.Ordinal));
        return new PlanRow(
            header.Basis,
            items,
            header.LocationCode,
            header.AsOf,
            header.HorizonEnd.DayNumber - header.AsOf.DayNumber,
            header.HorizonEnd,
            header.Scope,
            status,
            [.. header.Warnings.Select(w => new PlanWarning(w.Code, w.Field, w.Args ?? new Dictionary<string, string>(StringComparer.Ordinal)))],
            header.Basis);
    }

    /// <summary>The PE3 order of a status: covered &lt; proposed &lt; late &lt; uncovered.</summary>
    private static int Rank(CoverageStatus status) => status switch
    {
        CoverageStatus.Covered => 0,
        CoverageStatus.Proposed => 1,
        CoverageStatus.Late => 2,
        _ => 3,
    };

    private static async Task<QueryPage> PagedAsync<TRow>(ReadScope scope, QueryRequest request, string query, Func<PlanResult, IReadOnlyList<TRow>> rows, CancellationToken ct)
        where TRow : class
    {
        // A malformed cursor is a FormatException before anything is read (the host answers query.invalid-paging).
        var (offset, basis) = request.After is null ? (0, null) : Cursor(request.After);
        var plan = await PlanAsync(scope, Parse(request), ct).ConfigureAwait(false);
        if (basis is not null && !string.Equals(basis, plan.Header.Basis, StringComparison.Ordinal))
        {
            throw new QueryRefusedException(new TypedError(
                PlanningErrors.PlanChanged,
                "The plan has changed since the first page was read.",
                "after",
                "plan-unchanged-between-pages",
                new SuggestedCommand(query, "Read the plan again from the first page.")));
        }

        var all = rows(plan);
        var limit = Math.Max(1, request.Limit);
        var page = all.Skip(offset).Take(limit).ToArray();
        var next = offset + page.Length < all.Count && page.Length > 0
            ? CursorPrefix + (offset + page.Length).ToString(CultureInfo.InvariantCulture) + "." + plan.Header.Basis
            : null;
        return new QueryPage([.. page.Select(r => (object)r)], next);
    }

    private static (int Offset, string Basis) Cursor(string after)
    {
        var parts = after.Split('.');
        if (parts.Length != 3
            || parts[0] + "." != CursorPrefix
            || !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var offset)
            || parts[2].Length != 64
            || !parts[2].All(c => c is (>= '0' and <= '9') or (>= 'a' and <= 'f')))
        {
            throw new FormatException("The cursor is not a cursor of this plan read.");
        }

        return (offset, parts[2]);
    }

    /// <summary>The plan request of a query's filters; a malformed <c>asOf</c> or <c>horizonDays</c> is refused.</summary>
    internal static PlanRequest Parse(QueryRequest request)
    {
        var filters = request.Filters;
        var items = (filters.GetValueOrDefault("itemNo") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        var location = filters.GetValueOrDefault("locationCode") ?? "";
        DateOnly? asOf = null;
        if (filters.GetValueOrDefault("asOf") is { Length: > 0 } a)
        {
            if (!DateOnly.TryParseExact(a, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            {
                throw new QueryRefusedException(PlanRefusals.Invalid("asOf", "asOf is a date as yyyy-MM-dd."));
            }

            asOf = date;
        }

        int? horizon = null;
        if (filters.GetValueOrDefault("horizonDays") is { Length: > 0 } h)
        {
            if (!int.TryParse(h, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var days))
            {
                throw new QueryRefusedException(new TypedError(
                    "query.parameter-invalid",
                    $"horizonDays is 1 to {PlanLoader.MaxHorizon}.",
                    "horizonDays",
                    "plan-horizon-range",
                    args: ErrorArgs.Of(("min", "1"), ("max", PlanLoader.MaxHorizon.ToString(CultureInfo.InvariantCulture)))));
            }

            horizon = days;
        }

        return new PlanRequest(location, items, asOf, horizon);
    }

    // ---- the record lists ----------------------------------------------------------------------------------------------------

    /// <summary>The index entries of an item's planning parameters: by company, by item and by location, key item then location.</summary>
    internal static IReadOnlyList<ListIndexEntry> ParameterEntries(StreamId stream, ItemPlanningParametersState state)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Id(state.ItemNo), ListKeys.Id(state.LocationCode));
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "item", state.ItemNo), key),
            new(ListKeys.Filter(company, "location", state.LocationCode), key),
        ];
    }

    /// <summary>The index entries of a sourcing: one per version, by company and by item, key item, vendor, valid-from.</summary>
    internal static IReadOnlyList<ListIndexEntry> SourcingEntries(StreamId stream, SourcingState state)
    {
        var company = ListKeys.Company(stream);
        var entries = new List<ListIndexEntry>(state.Versions.Count * 2);
        foreach (var version in state.Versions)
        {
            var key = ListKeys.Join(ListKeys.Id(state.ItemNo), state.VendorId.ToString("D"), ListKeys.Date(version.ValidFrom));
            entries.Add(new(company, key));
            entries.Add(new(ListKeys.Filter(company, "item", state.ItemNo), key));
        }

        return entries;
    }

    internal static async Task<QueryPage> ParameterListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var partition = item is not null ? ListKeys.Filter(company, "item", item)
            : location is not null ? ListKeys.Filter(company, "location", location)
            : company;
        var scan = new ListIndexScan(partition, false)
        {
            Keep = item is not null && location is not null
                ? r => string.Equals(((ItemPlanningParametersState)r.State).LocationCode, location, StringComparison.Ordinal)
                : null,
        };
        var page = await scope.PageAsync(request, ParameterIndex, scan, ct).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var p = (ItemPlanningParametersState)r.State;
            return new ItemPlanningParameterListRow(
                r.Stream.Key,
                p.ItemNo,
                p.LocationCode,
                p.Replenishment,
                p.LeadTimeDays,
                p.SafetyStock,
                p.MinimumQuantity,
                p.OrderMultiple,
                p.BatchWindowDays,
                p.NominalLength,
                p.NominalWidth,
                p.RemnantLength,
                r.Version,
                p.JoinDraftOrders);
        });
    }

    internal static async Task<QueryPage> SourcingListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        Guid? vendor = null;
        if (request.Filters.GetValueOrDefault("vendorId") is { Length: > 0 } v)
        {
            vendor = Guid.TryParse(v, out var id) ? id : throw new QueryRefusedException(PlanRefusals.Invalid("vendorId", "vendorId is a vendor id."));
        }

        var partition = item is not null ? ListKeys.Filter(company, "item", item) : company;
        var scan = new ListIndexScan(partition, false)
        {
            Keep = vendor is { } only ? r => ((SourcingState)r.State).VendorId == only : null,
        };
        var page = await scope.PageAsync(request, SourcingIndex, scan, ct).ConfigureAwait(false);
        var names = new Dictionary<Guid, string>();
        var rows = new List<object>(page.Rows.Count);
        for (var i = 0; i < page.Rows.Count; i++)
        {
            var row = page.Rows[i];
            var s = (SourcingState)row.State;
            var validFrom = ValidFromOf(page.SortKeys.Count > i ? page.SortKeys[i] : null);
            var version = s.Versions.LastOrDefault(x => validFrom is null || x.ValidFrom == validFrom) ?? s.Versions[^1];
            if (!names.TryGetValue(s.VendorId, out var name))
            {
                var vendorRow = await scope.State.GetStateAsync(scope.Tenant, PurchaseStreams.Vendor(scope.Company, s.VendorId), ct).ConfigureAwait(false);
                name = (vendorRow?.State as VendorState)?.Name ?? "";
                names[s.VendorId] = name;
            }

            rows.Add(new SourcingListRow(
                row.Stream.Key + "@" + version.ValidFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                s.ItemNo,
                s.VendorId,
                name,
                version.ValidFrom,
                version.UnitPrice,
                version.Currency,
                version.LeadTimeDays,
                version.MinimumQuantity,
                version.OrderMultiple,
                version.Blocked));
        }

        return new QueryPage(rows, page.Next);
    }

    /// <summary>The index entries of a cut pattern: by company and by item, key item then alternative.</summary>
    internal static IReadOnlyList<ListIndexEntry> CutPatternEntries(StreamId stream, CutPatternState state)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Join(ListKeys.Id(state.ItemNo), ListKeys.Id(state.Alternative));
        return [new(company, key), new(ListKeys.Filter(company, "item", state.ItemNo), key)];
    }

    internal static async Task<QueryPage> CutPatternListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var item = request.Filters.GetValueOrDefault("itemNo");
        var partition = item is { Length: > 0 } ? ListKeys.Filter(company, "item", item) : company;
        var page = await scope.PageAsync(request, CutPatternIndex, new ListIndexScan(partition, false), ct).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var p = (CutPatternState)r.State;
            return new CutPatternListRow(
                r.Stream.Key,
                p.ItemNo,
                p.Alternative,
                string.Join(", ", p.Pieces.Select(x => $"{x.ItemNo} {x.Width.ToString("0.###", CultureInfo.InvariantCulture)} × {x.Count.ToString(CultureInfo.InvariantCulture)}")),
                p.UsedWidth,
                p.PieceLength,
                p.InputItemNo,
                p.Blocked,
                r.Version);
        });
    }

    private static DateOnly? ValidFromOf(string? sortKey)
    {
        if (sortKey is null)
        {
            return null;
        }

        // The last part of the key is ListKeys.Date's closed run: its marks go before it is parsed.
        var last = string.Concat(sortKey[(sortKey.LastIndexOf(ListKeys.Separator) + 1)..].Where(c => !char.IsControl(c)));
        return DateOnly.TryParseExact(last, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;
    }
}
