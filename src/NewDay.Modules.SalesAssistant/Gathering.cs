using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;

namespace NewDay.Modules.SalesAssistant;

/// <summary>A refusal of a gathering: the activity read model is not ready, or a rule refused.</summary>
/// <param name="error">The typed error.</param>
internal sealed class GatherRefusedException(TypedError error) : Exception(error.Message)
{
    /// <summary>The typed error.</summary>
    public TypedError Error { get; } = error;
}

/// <summary>The signals of a day and the provider that gave them.</summary>
/// <param name="AsOf">The evaluated day.</param>
/// <param name="Signals">The signals, targets in id order.</param>
/// <param name="Provider">The bound provider of <c>follow-up.signals</c>, or null for the built-in rule.</param>
internal sealed record Gathered(DateOnly AsOf, IReadOnlyList<FollowUpSignal> Signals, string? Provider);

/// <summary>
/// Gathers the facts of every target from the books and asks <c>follow-up.signals</c> about each (decisions 5, 6, 8, 9,
/// 10, 11 and 14). Shared by <c>follow-up.preview</c> and the scheduled input, so both give the same signals (SA91).
/// Reads only.
/// </summary>
internal static class Gathering
{
    /// <summary>The most states of one category a gathering reads.</summary>
    public const int Cap = 200_000;

    private const int PageSize = 500;

    /// <summary>The signals of <paramref name="asOf"/> under <paramref name="settings"/>.</summary>
    /// <exception cref="GatherRefusedException">The activity read model is not ready, or the rule refused.</exception>
    public static async Task<Gathered> GatherAsync(ReadScope scope, DateOnly asOf, FollowUpSettings settings, CancellationToken ct)
    {
        var activity = await ActivityAsync(scope, ct).ConfigureAwait(false);
        var zone = scope.TimeZone ?? await ZoneAsync(scope, ct).ConfigureAwait(false);
        Books books;
        try
        {
            books = await Books.ReadAsync(scope, activity, zone, ct).ConfigureAwait(false);
        }
        catch (ReadLimitExceededException e)
        {
            // More quotes, open items, contacts, ... than one gathering holds: a typed refusal, never a crash (#743 M3).
            throw new GatherRefusedException(TooMuchHistory(e.Category, e.Max));
        }

        var requests = books.Requests(asOf, settings);
        try
        {
            return await AskAsync(scope, asOf, requests, ct).ConfigureAwait(false);
        }
        catch (RuleRefusedException e)
        {
            throw new GatherRefusedException(e.Error);
        }
    }

    /// <summary>The refusal of a gathering whose read of <paramref name="category"/> holds more than <paramref name="max"/> states.</summary>
    internal static TypedError TooMuchHistory(string category, int max) => new(
        FollowUpErrors.TooMuchHistory,
        FormattableString.Invariant($"The books hold more {category} than one follow-up run reads (at most {max}); nothing is recorded."),
        rule: "gathering-cap",
        args: ErrorArgs.Of(("category", category), ("max", max.ToString(CultureInfo.InvariantCulture))));

    /// <summary>The company's time zone through the slot <c>company.time-zone</c> when the read scope does not carry it.</summary>
    private static async Task<string?> ZoneAsync(ReadScope scope, CancellationToken ct) =>
        scope.Committed is { } committed
            ? await committed.ReadCommittedAsync(
                new CommandContext(scope.Tenant, scope.Company, new Actor("sales-assistant.read", ActorKind.System)),
                reads => reads.Provide(CompanyTime.Zone, new CompanyTimeZoneRequest(scope.Company)),
                ct).ConfigureAwait(false)
            : null;

    /// <summary>The company's activity rows, after a catch-up read, when the model has no fold error and is of this version.</summary>
    private static async Task<Dictionary<string, ActivityRow>> ActivityAsync(ReadScope scope, CancellationToken ct)
    {
        var prefix = scope.CompanyPrefix;

        // The order rows ({company}:order:{no}) sort last and only feed the fold's own counts: the reading stops there.
        var orders = prefix + "order:";
        var rows = new Dictionary<string, ActivityRow>(StringComparer.Ordinal);
        var after = prefix;
        while (true)
        {
            var page = await scope.ReadModels.ListAsync<ActivityRow>(SalesAssistantReadNames.Activity, after, PageSize, ct).ConfigureAwait(false);
            var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal) && !r.Key.StartsWith(orders, StringComparison.Ordinal)).ToArray();
            foreach (var row in mine)
            {
                rows[row.Key] = row.Row;
            }

            if (page.Count < PageSize || mine.Length < page.Count)
            {
                break;
            }

            after = page[^1].Key;
        }

        var status = await scope.ReadModels.StatusAsync(SalesAssistantReadNames.Activity, ct).ConfigureAwait(false);
        if (status.Error is not null || status.Version != Activity.Version)
        {
            throw new GatherRefusedException(new TypedError(
                FollowUpErrors.ActivityNotReady,
                "The sales assistant's activity read model is being rebuilt or has a fold error; try again later.",
                rule: "activity-ready"));
        }

        return rows;
    }

    /// <summary>Asks the slot about each target through the read scope's rule session (rule-bindings §3), or the built-in rule.</summary>
    private static async Task<Gathered> AskAsync(ReadScope scope, DateOnly asOf, List<FollowUpSignalsRequest> requests, CancellationToken ct)
    {
        if (scope.Rules is null)
        {
            return new Gathered(asOf, [.. requests.SelectMany(r => FollowUpRules.BuiltIn(r).Signals)], null);
        }

        var session = await scope.Rules.OpenAsync([FollowUpSlots.Signals.Name], requests.Count, ct).ConfigureAwait(false);
        var provider = session.BoundProvider(FollowUpSlots.Signals.Name);
        List<FollowUpSignal> Run() => [.. requests.SelectMany(r => session.Provide(FollowUpSlots.Signals, r).Signals)];

        if (session.NeedsDiscovery)
        {
            session.BeginPass(discovery: true);
            try
            {
                _ = Run();
            }
            catch (Exception e) when (e is StreamNotLoadedException or RuleRefusedException)
            {
                // A discovery pass only collects what to load; the real pass decides.
            }

            await session.LoadPendingAsync(ct).ConfigureAwait(false);
        }

        var passes = 64 + (2 * requests.Count) + 2;
        StreamId? stoppedOn = null;
        while (true)
        {
            session.BeginPass(discovery: false);
            try
            {
                return new Gathered(asOf, Run(), provider);
            }
            catch (StreamNotLoadedException missing) when (--passes > 0 && missing.Stream != stoppedOn)
            {
                stoppedOn = missing.Stream;
                await session.LoadPendingAsync(ct).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The states a gathering reads, read once.</summary>
    private sealed class Books
    {
        private readonly Dictionary<Guid, ContactState> _contacts = [];
        private readonly Dictionary<Guid, OpportunityState> _opportunities = [];
        private readonly Dictionary<string, ActivityRow> _activity;
        private readonly string _company;
        private readonly string? _zone;
        private readonly CompanyId _companyId;
        private List<CustomerState> _customers = [];
        private ILookup<Guid, SalesQuoteState> _sentQuotes = Array.Empty<SalesQuoteState>().ToLookup(q => q.CustomerId);
        private List<OpenItemState> _openItems = [];
        private Dictionary<Guid, SalesAccountState> _accounts = [];
        private ILookup<Guid, (FollowUpKind Kind, DismissalEntry Entry)> _dismissals = Array.Empty<(Guid, FollowUpKind, DismissalEntry)>().ToLookup(d => d.Item1, d => (d.Item2, d.Item3));
        private ILookup<FollowUpTarget, (FollowUpState State, DateOnly On)> _done = Array.Empty<(FollowUpState, DateOnly)>().ToLookup(d => d.Item1.Target);

        private Books(ReadScope scope, Dictionary<string, ActivityRow> activity, string? zone)
        {
            _activity = activity;
            _companyId = scope.Company;
            _company = scope.Company.Value.ToString("D");
            _zone = zone;
        }

        public static async Task<Books> ReadAsync(ReadScope scope, Dictionary<string, ActivityRow> activity, string? zone, CancellationToken ct)
        {
            var books = new Books(scope, activity, zone);
            var prefix = scope.CompanyPrefix;
            async Task<List<T>> All<T>(string category)
                where T : class =>
                [.. (await scope.AllStatesWithinCapAsync(category, prefix, Cap, ct).ConfigureAwait(false)).Select(r => r.State).OfType<T>()];

            books._customers = await All<CustomerState>(SalesStreams.CustomerCategory).ConfigureAwait(false);
            foreach (var contact in await All<ContactState>(CrmStreams.ContactCategory).ConfigureAwait(false))
            {
                books._contacts[contact.ContactId] = contact;
            }

            foreach (var opportunity in await All<OpportunityState>(CrmStreams.OpportunityCategory).ConfigureAwait(false))
            {
                books._opportunities[opportunity.OpportunityId] = opportunity;
            }

            // Grouped by customer once: each target's request looks its own up (#743 M3).
            books._sentQuotes = (await All<SalesQuoteState>(CrmStreams.QuoteCategory).ConfigureAwait(false))
                .Where(q => q.Status == QuoteStatus.Sent && q.No is not null)
                .ToLookup(q => q.CustomerId);
            books._openItems = await All<OpenItemState>(PaymentStreams.OpenItemCategory).ConfigureAwait(false);

            foreach (var row in await scope.AllStatesWithinCapAsync(SalesAssistantStreams.AccountCategory, prefix, Cap, ct).ConfigureAwait(false))
            {
                if (row.State is SalesAccountState account && Guid.TryParse(row.Stream.Key[prefix.Length..], out var customer))
                {
                    books._accounts[customer] = account;
                }
            }

            var dismissals = new List<(Guid Target, FollowUpKind Kind, DismissalEntry Entry)>();
            foreach (var row in await scope.AllStatesWithinCapAsync(SalesAssistantStreams.FeedbackCategory, prefix, Cap, ct).ConfigureAwait(false))
            {
                var parts = row.Stream.Key[prefix.Length..].Split(':');
                if (row.State is FollowUpFeedbackState feedback && parts.Length == 2 && Guid.TryParse(parts[0], out var target) && KindOf(parts[1]) is { } kind)
                {
                    dismissals.AddRange(feedback.Dismissals.Select(d => (target, kind, d)));
                }
            }

            books._dismissals = dismissals.ToLookup(d => d.Target, d => (d.Kind, d.Entry));

            var done = new List<(FollowUpState State, DateOnly On)>();
            foreach (var row in await scope.AllStatesWithinCapAsync(SalesAssistantStreams.KeyCategory, prefix, Cap, ct).ConfigureAwait(false))
            {
                if (row.State is FollowUpKeyState { LastDoneOn: { } doneOn } key
                    && (await scope.State.GetStateAsync(scope.Tenant, SalesAssistantStreams.FollowUp(scope.Company, key.LatestId), ct).ConfigureAwait(false))?.State is FollowUpState state)
                {
                    done.Add((state, doneOn));
                }
            }

            books._done = done.ToLookup(d => d.State.Target);

            return books;
        }

        /// <summary>One request per target: every customer not blocked or suppressed, then every prospect with an open opportunity.</summary>
        public List<FollowUpSignalsRequest> Requests(DateOnly asOf, FollowUpSettings settings)
        {
            ContactState? Contact(Guid id) => _contacts.GetValueOrDefault(id);

            var suppressed = _openItems
                .Where(i => i.ReversedOn is null && i.Remaining > 0m && string.Equals(i.Item.Party.Kind, SalesStreams.CustomerPartyKind, StringComparison.Ordinal))
                .Where(i => i.Item.DueDate <= asOf.AddDays(-settings.OverdueSuppressDays))
                .Select(i => Guid.TryParse(i.Item.Party.Id, out var id) ? id : Guid.Empty)
                .ToHashSet();
            var customers = _customers
                .Where(c => !c.Blocked && !suppressed.Contains(c.CustomerId))
                .OrderBy(c => c.CustomerId.ToString("D"), StringComparer.Ordinal)
                .ToList();
            var key = KeyCustomers(asOf, settings);

            // Contacts and opportunities by target, mapped now (decision 10: later links apply).
            var contactsOf = new Dictionary<FollowUpTarget, List<Guid>>();
            foreach (var contact in _contacts.Values)
            {
                if (Targets.OfContact(contact.ContactId, Contact) is { } target)
                {
                    (contactsOf.TryGetValue(target, out var list) ? list : contactsOf[target] = []).Add(contact.ContactId);
                }
            }

            var opportunitiesOf = new Dictionary<FollowUpTarget, List<OpportunityState>>();
            foreach (var opportunity in _opportunities.Values)
            {
                if (Targets.OfContact(opportunity.ContactId, Contact) is { } target)
                {
                    (opportunitiesOf.TryGetValue(target, out var list) ? list : opportunitiesOf[target] = []).Add(opportunity);
                }
            }

            var requests = new List<FollowUpSignalsRequest>();
            foreach (var customer in customers)
            {
                var target = new FollowUpTarget(TargetKind.Customer, customer.CustomerId);
                var (lastContact, lastMeeting) = Contacts(target, contactsOf, opportunitiesOf, asOf);
                var quotes = _sentQuotes[customer.CustomerId]
                    .OrderBy(q => q.QuoteId.ToString("D"), StringComparer.Ordinal)
                    .Select(q => new QuoteFact(
                        q.QuoteId,
                        q.No!,
                        q.QuoteDate,
                        q.ValidUntil,
                        q.OpportunityId is { } o ? _opportunities.GetValueOrDefault(o)?.OwnerId : null,
                        lastContact is { } c && c >= q.QuoteDate ? c : null))
                    .ToList();
                var account = _accounts.GetValueOrDefault(customer.CustomerId);
                requests.Add(new FollowUpSignalsRequest(
                    _companyId,
                    asOf,
                    target,
                    (account?.Key ?? false) || key.Contains(customer.CustomerId),
                    account?.OwnerId,
                    settings,
                    History(customer.CustomerId, asOf, lastContact, lastMeeting),
                    quotes,
                    Opportunities(target, opportunitiesOf, asOf),
                    Feedback(target, asOf)));
            }

            foreach (var target in opportunitiesOf.Keys
                .Where(t => t.Kind == TargetKind.Contact && opportunitiesOf[t].Any(o => o.Status == OpportunityStatus.Open))
                .OrderBy(t => t.Id.ToString("D"), StringComparer.Ordinal))
            {
                var (lastContact, lastMeeting) = Contacts(target, contactsOf, opportunitiesOf, asOf);
                requests.Add(new FollowUpSignalsRequest(
                    _companyId,
                    asOf,
                    target,
                    false,
                    null,
                    settings,
                    new TargetHistory([], [], [], [], lastContact, lastMeeting),
                    [],
                    Opportunities(target, opportunitiesOf, asOf),
                    Feedback(target, asOf)));
            }

            return requests;
        }

        /// <summary>The top N customers by net of the four complete quarters before the day (decision 5).</summary>
        private HashSet<Guid> KeyCustomers(DateOnly asOf, FollowUpSettings settings)
        {
            if (settings.KeyCustomerTopN is not { } n || n < 1)
            {
                return [];
            }

            var last = SignalRules.LastCompleteQuarter(asOf);
            var quarters = Enumerable.Range(0, 4).Select(i => last.AddMonths(-3 * i)).ToHashSet();
            return _customers
                .Select(c => (c.CustomerId, Net: Row(Activity.CustomerKey(_company, c.CustomerId))?.Quarters?.Where(q => quarters.Contains(q.QuarterStart)).Sum(q => q.Net) ?? 0m))
                .Where(c => c.Net > 0m)
                .OrderByDescending(c => c.Net)
                .ThenBy(c => c.CustomerId.ToString("D"), StringComparer.Ordinal)
                .Take(n)
                .Select(c => c.CustomerId)
                .ToHashSet();
        }

        private ActivityRow? Row(string key) => _activity.GetValueOrDefault(key);

        /// <summary>The instants of a contact's or an opportunity's row as dates in the company's zone, up to the day.</summary>
        private IEnumerable<DateOnly> Dates(IReadOnlyList<DateTimeOffset>? instants, DateOnly asOf) =>
            (instants ?? []).Select(i => CompanyTime.Today(i, _zone)).Where(d => d <= asOf);

        /// <summary>The target's last contact and last meeting: on its contacts and on its opportunities.</summary>
        private (DateOnly? Contact, DateOnly? Meeting) Contacts(
            FollowUpTarget target, Dictionary<FollowUpTarget, List<Guid>> contactsOf, Dictionary<FollowUpTarget, List<OpportunityState>> opportunitiesOf, DateOnly asOf)
        {
            var rows = (contactsOf.GetValueOrDefault(target) ?? []).Select(c => Row(Activity.ContactKey(_company, c)))
                .Concat((opportunitiesOf.GetValueOrDefault(target) ?? []).Select(o => Row(Activity.OpportunityKey(_company, o.OpportunityId))))
                .OfType<ActivityRow>()
                .ToArray();
            return (Max(rows.SelectMany(r => Dates(r.Contacts, asOf))), Max(rows.SelectMany(r => Dates(r.Meetings, asOf))));
        }

        /// <summary>The target's open opportunities, the last contact on the opportunity or its contact.</summary>
        private List<OpportunityFact> Opportunities(FollowUpTarget target, Dictionary<FollowUpTarget, List<OpportunityState>> opportunitiesOf, DateOnly asOf) =>
            [.. (opportunitiesOf.GetValueOrDefault(target) ?? [])
                .Where(o => o.Status == OpportunityStatus.Open)
                .OrderBy(o => o.OpportunityId.ToString("D"), StringComparer.Ordinal)
                .Select(o =>
                {
                    var own = Row(Activity.OpportunityKey(_company, o.OpportunityId));
                    var contact = Row(Activity.ContactKey(_company, o.ContactId));
                    var created = own?.CreatedAt is { } at ? CompanyTime.Today(at, _zone) : asOf;
                    var last = Max(Dates(own?.Contacts, asOf).Concat(Dates(contact?.Contacts, asOf)));
                    return new OpportunityFact(o.OpportunityId, o.OwnerId, o.ExpectedCloseDate, created, last);
                })];

        /// <summary>The customer's history (decisions 6 and 8) from its activity row.</summary>
        private TargetHistory History(Guid customerId, DateOnly asOf, DateOnly? lastContact, DateOnly? lastMeeting)
        {
            var row = Row(Activity.CustomerKey(_company, customerId)) ?? new ActivityRow();
            var orderDates = (row.OrderDates ?? []).Select(o => o.Date).Where(d => d <= asOf).Distinct().Order().TakeLast(13).ToArray();
            var invoiceDates = (row.InvoiceDates ?? []).Where(d => d <= asOf).Distinct().Order().TakeLast(13).ToArray();
            var last = SignalRules.LastCompleteQuarter(asOf);
            decimal Net(IReadOnlyList<ActivityQuarter>? quarters, DateOnly quarter) => (quarters ?? []).Where(q => q.QuarterStart == quarter).Sum(q => q.Net);
            var quarters = Enumerable.Range(0, 8).Reverse().Select(i => last.AddMonths(-3 * i)).Select(q => new QuarterNet(q, Net(row.Quarters, q))).ToArray();
            var groups = new List<ProductGroupQuarter>();
            var five = Enumerable.Range(0, 5).Reverse().Select(i => last.AddMonths(-3 * i)).ToArray();
            foreach (var group in row.Groups ?? [])
            {
                var lastInvoiced = Max((group.InvoiceDates ?? []).Where(d => d <= asOf));
                var nets = five.Select(q => (Quarter: q, Net: Net(group.Quarters, q))).ToArray();
                if (lastInvoiced is { } on && nets.Any(n => n.Net != 0m))
                {
                    groups.AddRange(nets.Select(n => new ProductGroupQuarter(group.ProductGroup, n.Quarter, n.Net, on)));
                }
            }

            return new TargetHistory(orderDates, invoiceDates, quarters, groups, lastContact, lastMeeting);
        }

        /// <summary>The target's done and not-relevant closes in the 365 days up to the day, not reopened.</summary>
        private List<FeedbackFact> Feedback(FollowUpTarget target, DateOnly asOf)
        {
            bool InWindow(DateOnly d) => d > asOf.AddDays(-RecordHandler.WindowDays) && d <= asOf;
            return
            [
                .. _done[target]
                    .Where(d => InWindow(d.On))
                    .Select(d => new FeedbackFact(d.State.Kind, d.State.SubjectId, d.State.SubjectKey, FollowUpCloseReason.Done, d.On)),
                .. _dismissals[target.Id]
                    .Where(d => InWindow(d.Entry.DismissedOn))
                    .Select(d => new FeedbackFact(d.Kind, d.Entry.SubjectId, d.Entry.SubjectKey, FollowUpCloseReason.NotRelevant, d.Entry.DismissedOn)),
            ];
        }

        private static DateOnly? Max(IEnumerable<DateOnly> dates)
        {
            DateOnly? max = null;
            foreach (var d in dates)
            {
                if (max is null || d > max)
                {
                    max = d;
                }
            }

            return max;
        }
    }

    /// <summary>The kind of a contract name, or null.</summary>
    public static FollowUpKind? KindOf(string name) =>
        Enum.GetValues<FollowUpKind>().Cast<FollowUpKind?>().FirstOrDefault(k => string.Equals(SalesAssistantStreams.Name(k!.Value), name, StringComparison.Ordinal));

    /// <summary>The ordinal text of a Guid, for stable orders.</summary>
    public static string D(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);
}
