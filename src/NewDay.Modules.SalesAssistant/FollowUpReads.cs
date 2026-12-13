using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.SalesAssistant;

// Reads of docs/specs/sales-assistant.md (#582), "Reads". The spec names the reads and
// the list row; how a read learns the reader's person, permits and language is not in the spec, so the in-process reads
// below take them explicitly (FollowUpReader) and the registered query and endpoint fill them from the caller.

/// <summary>The names of the sales assistant's reads.</summary>
public static class SalesAssistantReadNames
{
    /// <summary>The day's list (query).</summary>
    public const string FollowUpList = "follow-up.list";

    /// <summary>A target's follow-ups of any status (query; a related list on the customer record).</summary>
    public const string FollowUpHistory = "follow-up.history";

    /// <summary>What a record would do for a day (module endpoint, MCP read tool).</summary>
    public const string FollowUpPreview = "follow-up.preview";

    /// <summary>The sales accounts (query, filter <c>customerId</c>).</summary>
    public const string SalesAccountList = "sales-account.list";

    /// <summary>The read-side operation that sees and acts on every salesperson's follow-ups (scope <c>crm.manage</c>).</summary>
    public const string ManageAll = "follow-up.manage-all";

    /// <summary>The activity read model (version 1).</summary>
    public const string Activity = "sales-assistant.activity";

    /// <summary>
    /// The contacts of a follow-up's target (lookup, filter <c>targetId</c>): the contacts whose interactions
    /// <c>follow-up.complete</c> accepts for that target, for the "Done" dialog of the Follow-ups page (SA84).
    /// </summary>
    public const string TargetContact = "follow-up.target-contact";
}

/// <summary>Who reads: the person <c>$me</c> stands for, what they are permitted, and their language.</summary>
/// <param name="PersonId">The person (an agent's on-behalf-of), or null for an in-process read.</param>
/// <param name="Permits">Whether the reader is permitted a route operation; null permits everything.</param>
/// <param name="Language">The reader's language, <c>en</c> or <c>et</c>.</param>
public sealed record FollowUpReader(string? PersonId, Func<string, bool>? Permits, string Language = "en");

/// <summary>A row of <c>follow-up.list</c>.</summary>
/// <param name="Id">The follow-up.</param>
/// <param name="TargetKind">Customer or contact.</param>
/// <param name="TargetId">The target.</param>
/// <param name="TargetName">The target's name, read at read time.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="OwnerName">The owner's name, or null.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Reason">The reason built from the facts in the reader's language, day counts to the read's today.</param>
/// <param name="Score">The follow-up's score.</param>
/// <param name="RowScore">The highest score of the target's rows on the same owner's list plus 10 for each other one.</param>
/// <param name="AsOf">The day of its last record.</param>
/// <param name="TargetFollowUpIds">The ids of the target's rows on the same owner's list (open, not snoozed).</param>
/// <param name="OpportunityId">The opportunity of an opportunity row, which "Done" logs the interaction on (SA62); null otherwise.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record FollowUpListRow(
    [Hidden] Guid Id,
    [Label("en", "Target kind"), Label("et", "Sihtmärgi liik"), Hidden] TargetKind TargetKind,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter] Guid TargetId,
    [Label("en", "Customer"), Label("et", "Klient")] string TargetName,
    [Label("en", "Salesperson"), Label("et", "Müügiesindaja"), Hidden, Filter] string? OwnerId,
    [Label("en", "Salesperson"), Label("et", "Müügiesindaja")] string? OwnerName,
    [Label("en", "Kind"), Label("et", "Liik"), Filter] FollowUpKind Kind,
    [Label("en", "Reason"), Label("et", "Põhjus"), AgentVisible(TrustReasons.CompanyText)] string Reason,
    [Label("en", "Score"), Label("et", "Skoor")] int Score,
    [Label("en", "Row score"), Label("et", "Rea skoor"), Hidden] int RowScore,
    [Label("en", "As of"), Label("et", "Seisuga")] DateOnly AsOf,
    [Hidden] IReadOnlyList<Guid> TargetFollowUpIds,
    [Hidden] Guid? OpportunityId = null);

/// <summary>A row of <c>follow-up.history</c>.</summary>
/// <param name="Id">The follow-up.</param>
/// <param name="TargetKind">Customer or contact.</param>
/// <param name="TargetId">The target.</param>
/// <param name="OwnerId">The owner, or null.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Status">The status.</param>
/// <param name="OpenedOn">The day it was opened.</param>
/// <param name="ClosedOn">The day it was closed, or null.</param>
/// <param name="CloseReason">Why it was closed, or null.</param>
/// <param name="Reason">The reason text, as in the list.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record FollowUpHistoryRow(
    [Hidden] Guid Id,
    [Label("en", "Target kind"), Label("et", "Sihtmärgi liik"), Hidden] TargetKind TargetKind,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter] Guid TargetId,
    [Label("en", "Salesperson"), Label("et", "Müügiesindaja"), Filter] string? OwnerId,
    [Label("en", "Kind"), Label("et", "Liik"), Filter] FollowUpKind Kind,
    [Label("en", "Status"), Label("et", "Olek")] FollowUpStatus Status,
    [Label("en", "Opened"), Label("et", "Avatud")] DateOnly OpenedOn,
    [Label("en", "Closed"), Label("et", "Suletud")] DateOnly? ClosedOn,
    [Label("en", "Close reason"), Label("et", "Sulgemise põhjus")] FollowUpCloseReason? CloseReason,
    [Label("en", "Reason"), Label("et", "Põhjus"), AgentVisible(TrustReasons.CompanyText)] string Reason);

/// <summary>The request of <c>follow-up.preview</c>.</summary>
/// <param name="AsOf">The day; null for the read's today.</param>
/// <param name="Settings">Unsaved settings to try; null for the stored ones (enabled or not).</param>
public sealed record FollowUpPreviewRequest(DateOnly? AsOf, FollowUpSettings? Settings);

/// <summary>What a record would do with a signal.</summary>
public enum FollowUpPreviewAction
{
    /// <summary>Open a new follow-up.</summary>
    Open,

    /// <summary>Refresh the open follow-up of its key.</summary>
    Refresh,

    /// <summary>Leave the open follow-up of its key as it is.</summary>
    Unchanged,
}

/// <summary>A signal of the preview and what a record would do with it.</summary>
/// <param name="Signal">The signal.</param>
/// <param name="Action">Open, refresh or unchanged.</param>
/// <param name="FollowUpId">The open follow-up it refreshes or leaves; null for open.</param>
public sealed record FollowUpPreviewSignal(FollowUpSignal Signal, FollowUpPreviewAction Action, Guid? FollowUpId);

/// <summary>The answer of <c>follow-up.preview</c>. Writes nothing.</summary>
/// <param name="AsOf">The evaluated day.</param>
/// <param name="Signals">The signals <c>follow-up.record</c> would be given, each with its action.</param>
/// <param name="WouldResolve">The open follow-ups the record would resolve.</param>
public sealed record FollowUpPreviewResult(DateOnly AsOf, IReadOnlyList<FollowUpPreviewSignal> Signals, IReadOnlyList<Guid> WouldResolve);

/// <summary>The sales assistant's reads, in process. Pure reads: never write.</summary>
public static class FollowUpReads
{
    /// <summary>The most open follow-ups one list read covers.</summary>
    public const int MaxOpen = 5000;

    /// <summary>The <c>ownerId</c> filter value that stands for the reader.</summary>
    public const string Me = "$me";

    /// <summary>The <c>ownerId</c> filter value that stands for no owner.</summary>
    public const string Unassigned = "$unassigned";

    /// <summary>
    /// <c>follow-up.list</c>: one row per open follow-up not snoozed past the read's today, in the list's order. Filters
    /// <c>ownerId</c> (<c>$me</c>, <c>$unassigned</c>), <c>targetId</c>, <c>kind</c>. Without <c>follow-up.manage-all</c>
    /// the rows are the reader's own. More than 5000 open follow-ups is refused <c>follow-up.list-too-large</c>
    /// (<see cref="QueryRefusedException"/>).
    /// </summary>
    /// <param name="scope">The read scope; its <c>Today</c> is the read's today.</param>
    /// <param name="reader">Who reads.</param>
    /// <param name="filters">The filters, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<FollowUpListRow>> ListAsync(ReadScope scope, FollowUpReader reader, IReadOnlyDictionary<string, string>? filters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reader);
        var settings = await SettingsAsync(scope, cancellationToken).ConfigureAwait(false);
        if (settings is not { Enabled: true })
        {
            return [];
        }

        var today = scope.Today;
        var open = await OpenAsync(scope, cancellationToken).ConfigureAwait(false);
        var listed = open.Where(s => s.Status == FollowUpStatus.Open && (s.SnoozedUntil is null || s.SnoozedUntil <= today)).ToList();

        // The rows of a target on one owner's list: RowScore and TargetFollowUpIds (before the filters: the owner's whole list).
        var groups = listed.GroupBy(s => (s.Target.Id, s.OwnerId)).ToDictionary(g => g.Key, g => g.ToList());
        var visible = Visible(listed, reader, filters);
        var names = await NamesAsync(scope, visible, settings, cancellationToken).ConfigureAwait(false);
        var rows = visible.Select(s =>
        {
            var group = groups[(s.Target.Id, s.OwnerId)];
            var rowScore = group.Max(g => g.Score) + (10 * (group.Count - 1));
            return new FollowUpListRow(
                s.FollowUpId,
                s.Target.Kind,
                s.Target.Id,
                names.Target(s.Target),
                s.OwnerId,
                s.OwnerId is { } owner ? names.Person(owner) : null,
                s.Kind,
                Reasons.Of(s, reader.Language, today, names.Reasons),
                s.Score,
                rowScore,
                s.AsOf,
                [.. group.Select(g => g.FollowUpId).OrderBy(Gathering.D, StringComparer.Ordinal)],
                SignalRules.IsOpportunityKind(s.Kind) ? s.SubjectId : null);
        });
        return
        [
            .. rows
                .OrderByDescending(r => r.RowScore)
                .ThenBy(r => Gathering.D(r.TargetId), StringComparer.Ordinal)
                .ThenByDescending(r => r.Score)
                .ThenBy(r => Gathering.D(r.Id), StringComparer.Ordinal),
        ];
    }

    /// <summary><c>follow-up.history</c>: the follow-ups of a target, any status, newest first, filtered like the list.</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="reader">Who reads.</param>
    /// <param name="filters">The filters (<c>targetId</c>, <c>ownerId</c>, <c>kind</c>), or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<FollowUpHistoryRow>> HistoryAsync(ReadScope scope, FollowUpReader reader, IReadOnlyDictionary<string, string>? filters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reader);
        IReadOnlyList<StateRow> all;
        try
        {
            all = await scope.AllStatesWithinCapAsync(SalesAssistantStreams.FollowUpCategory, scope.CompanyPrefix, Gathering.Cap, cancellationToken).ConfigureAwait(false);
        }
        catch (ReadLimitExceededException)
        {
            throw new QueryRefusedException(TooLarge(Gathering.Cap));
        }

        var visible = Visible([.. all.Select(r => r.State).OfType<FollowUpState>()], reader, filters);
        var settings = await SettingsAsync(scope, cancellationToken).ConfigureAwait(false) ?? FollowUpDefaults.Settings;
        var names = await NamesAsync(scope, visible, settings, cancellationToken).ConfigureAwait(false);
        var episodes = new Dictionary<Guid, int>();
        foreach (var key in visible.Select(s => s.KeyId).Distinct())
        {
            var record = await StateAsync<FollowUpKeyState>(scope, SalesAssistantStreams.Key(scope.Company, key), cancellationToken).ConfigureAwait(false);
            for (var episode = 1; episode <= (record?.Episodes ?? 0); episode++)
            {
                episodes[SalesAssistantStreams.FollowUpId(scope.Tenant, scope.Company, key, episode)] = episode;
            }
        }

        return
        [
            .. visible
                .OrderByDescending(s => s.OpenedOn)
                .ThenByDescending(s => episodes.GetValueOrDefault(s.FollowUpId))
                .ThenBy(s => Gathering.D(s.FollowUpId), StringComparer.Ordinal)
                .Select(s => new FollowUpHistoryRow(
                    s.FollowUpId, s.Target.Kind, s.Target.Id, s.OwnerId, s.Kind, s.Status, s.OpenedOn, s.ClosedOn, s.CloseReason, Reasons.Of(s, reader.Language, scope.Today, names.Reasons))),
        ];
    }

    /// <summary>
    /// <c>follow-up.preview</c>: the signals <c>follow-up.record</c> would be given for the day and what it would do,
    /// filtered like the list. Works while the feature is off. Writes nothing. Refused
    /// <c>follow-up.activity-not-ready</c> when the activity read model has a fold error or another version.
    /// </summary>
    /// <param name="scope">The read scope; its <c>Rules</c> answer <c>follow-up.signals</c>.</param>
    /// <param name="reader">Who reads.</param>
    /// <param name="request">The day and the settings.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<FollowUpPreviewResult> PreviewAsync(ReadScope scope, FollowUpReader reader, FollowUpPreviewRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(request);
        var asOf = request.AsOf ?? scope.Today;
        var settings = request.Settings ?? await SettingsAsync(scope, cancellationToken).ConfigureAwait(false) ?? FollowUpDefaults.Settings;
        if (request.Settings is { } unsaved && SettingsRules.Check(unsaved) is { Count: > 0 } invalid)
        {
            throw new QueryRefusedException(invalid[0]);
        }

        Gathered gathered;
        try
        {
            gathered = await Gathering.GatherAsync(scope, asOf, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (GatherRefusedException e)
        {
            throw new QueryRefusedException(e.Error);
        }

        var (person, manageAll) = Who(reader);
        bool Sees(string? owner) => manageAll || (person is not null && string.Equals(owner, person, StringComparison.Ordinal));
        var signals = new List<FollowUpPreviewSignal>();
        var recorded = new HashSet<Guid>();
        foreach (var signal in gathered.Signals)
        {
            var keyId = SalesAssistantStreams.KeyId(scope.Tenant, scope.Company, signal.Target, signal.Kind, signal.SubjectId, signal.SubjectKey);
            var key = await StateAsync<FollowUpKeyState>(scope, SalesAssistantStreams.Key(scope.Company, keyId), cancellationToken).ConfigureAwait(false);
            var feedback = await StateAsync<FollowUpFeedbackState>(scope, SalesAssistantStreams.Feedback(scope.Company, signal.Target.Id, signal.Kind), cancellationToken).ConfigureAwait(false);
            // As the record does: a muted signal is not recorded, so its open follow-up is resolved (#743 m2).
            if (recorded.Contains(keyId) || RecordHandler.IsMuted(key, feedback, asOf, settings))
            {
                continue;
            }

            recorded.Add(keyId);

            FollowUpPreviewSignal marked;
            if (key?.OpenId is { } openId && await StateAsync<FollowUpState>(scope, SalesAssistantStreams.FollowUp(scope.Company, openId), cancellationToken).ConfigureAwait(false) is { } state)
            {
                marked = new FollowUpPreviewSignal(signal, RecordHandler.Differs(state, signal) ? FollowUpPreviewAction.Refresh : FollowUpPreviewAction.Unchanged, openId);
            }
            else
            {
                marked = new FollowUpPreviewSignal(signal, FollowUpPreviewAction.Open, null);
            }

            if (Sees(signal.OwnerId))
            {
                signals.Add(marked);
            }
        }

        var resolve = new List<Guid>();
        foreach (var bucket in SalesAssistantStreams.Buckets)
        {
            var open = await StateAsync<OpenFollowUpsState>(scope, SalesAssistantStreams.OpenBucket(scope.Company, bucket), cancellationToken).ConfigureAwait(false);
            foreach (var entry in open?.Open ?? [])
            {
                if (!recorded.Contains(entry.KeyId)
                    && await StateAsync<FollowUpState>(scope, SalesAssistantStreams.FollowUp(scope.Company, entry.FollowUpId), cancellationToken).ConfigureAwait(false) is { } state
                    && Sees(state.OwnerId))
                {
                    resolve.Add(entry.FollowUpId);
                }
            }
        }

        return new FollowUpPreviewResult(asOf, signals, [.. resolve.OrderBy(Gathering.D, StringComparer.Ordinal)]);
    }

    /// <summary>
    /// The contacts of the target named by the filter <c>targetId</c> whose name contains the request's text: the people
    /// first, then the company contacts, each by name. Without the filter, no options.
    /// </summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="request">Text, limit and the filter <c>targetId</c>.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyList<LookupOption>> TargetContactsAsync(ReadScope scope, LookupRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(request);
        if (!Guid.TryParse(request.Filters.GetValueOrDefault("targetId"), out var targetId))
        {
            return [];
        }

        var contacts = (await scope.AllStatesWithinCapAsync(CrmStreams.ContactCategory, scope.CompanyPrefix, Gathering.Cap, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State).OfType<ContactState>().ToDictionary(c => c.ContactId);
        ContactState? Contact(Guid id) => contacts.GetValueOrDefault(id);
        var text = request.Text?.Trim() ?? "";
        return [.. contacts.Values
            .Where(c => Targets.OfContact(c.ContactId, Contact)?.Id == targetId)
            .Where(c => text.Length == 0 || c.Name.Contains(text, StringComparison.OrdinalIgnoreCase))
            .OrderBy(c => c.Kind == ContactKind.Person ? 0 : 1)
            .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(c => c.ContactId)
            .Take(Math.Clamp(request.Limit, 1, LookupDefinition.MaxLimit))
            .Select(c => new LookupOption(c.ContactId.ToString("D"), c.Name, c.JobTitle))];
    }

    /// <summary><c>sales-account.list</c>: the company's sales accounts, filtered by <c>customerId</c>.</summary>
    /// <param name="scope">The read scope.</param>
    /// <param name="filters">The filters, or null.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public static async Task<IReadOnlyList<SalesAccountRow>> SalesAccountsAsync(ReadScope scope, IReadOnlyDictionary<string, string>? filters = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var prefix = scope.CompanyPrefix;
        IReadOnlyList<StateRow> rows;
        if (filters?.GetValueOrDefault("customerId") is { } customerFilter)
        {
            rows = Guid.TryParse(customerFilter, out var customer)
                && await scope.State.GetStateAsync(scope.Tenant, SalesAssistantStreams.Account(scope.Company, customer), cancellationToken).ConfigureAwait(false) is { } one
                ? [one]
                : [];
        }
        else
        {
            rows = await scope.AllStatesWithinCapAsync(SalesAssistantStreams.AccountCategory, prefix, Gathering.Cap, cancellationToken).ConfigureAwait(false);
        }

        var people = await PeopleAsync(scope, cancellationToken).ConfigureAwait(false);
        return
        [
            .. rows
                .Where(r => r.State is SalesAccountState)
                .Select(r => (Customer: Guid.Parse(r.Stream.Key[prefix.Length..]), State: (SalesAccountState)r.State))
                .OrderBy(r => Gathering.D(r.Customer), StringComparer.Ordinal)
                .Select(r => new SalesAccountRow(Gathering.D(r.Customer), Gathering.D(r.Customer), r.State.OwnerId, r.State.OwnerId is { } o ? people(o) : null, r.State.Key)),
        ];
    }

    /// <summary>The refusal of a list over more open follow-ups than a read covers.</summary>
    internal static TypedError TooLarge(int max) => new(
        FollowUpErrors.ListTooLarge,
        FormattableString.Invariant($"The list covers at most {max} follow-ups; filter it by salesperson or kind."),
        rule: "list-cap",
        args: ErrorArgs.Of(("max", max.ToString(CultureInfo.InvariantCulture))));

    /// <summary>The company's settings record, or null.</summary>
    internal static Task<FollowUpSettings?> SettingsAsync(ReadScope scope, CancellationToken ct) =>
        StateAsync<FollowUpSettings>(scope, SalesAssistantStreams.Settings(scope.Company), ct);

    private static async Task<T?> StateAsync<T>(ReadScope scope, StreamId stream, CancellationToken ct)
        where T : class =>
        (await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false))?.State as T;

    /// <summary>The open follow-ups of the open-set records; more than <see cref="MaxOpen"/> is refused.</summary>
    private static async Task<List<FollowUpState>> OpenAsync(ReadScope scope, CancellationToken ct)
    {
        var entries = new List<OpenEntry>();
        foreach (var bucket in SalesAssistantStreams.Buckets)
        {
            entries.AddRange((await StateAsync<OpenFollowUpsState>(scope, SalesAssistantStreams.OpenBucket(scope.Company, bucket), ct).ConfigureAwait(false))?.Open ?? []);
        }

        if (entries.Count > MaxOpen)
        {
            throw new QueryRefusedException(TooLarge(MaxOpen));
        }

        var wanted = entries.Select(e => e.FollowUpId).ToHashSet();
        var states = new List<FollowUpState>();
        if (wanted.Count <= PointReads)
        {
            foreach (var id in wanted)
            {
                if (await StateAsync<FollowUpState>(scope, SalesAssistantStreams.FollowUp(scope.Company, id), ct).ConfigureAwait(false) is { } state)
                {
                    states.Add(state);
                }
            }

            return states;
        }

        // Many open follow-ups: the follow-up streams in pages (#743 M3), not one round trip per follow-up; the reading
        // stops once every open one is found. Closed episodes in between are read and skipped (history: #751).
        string? after = null;
        var read = 0;
        while (states.Count < wanted.Count)
        {
            var page = await scope.State.ListStatesAsync(scope.Tenant, SalesAssistantStreams.FollowUpCategory, scope.CompanyPrefix, after, OpenPageSize, ct).ConfigureAwait(false);
            read += page.Count;
            states.AddRange(page.Select(r => r.State).OfType<FollowUpState>().Where(s => wanted.Contains(s.FollowUpId)));
            if (page.Count < OpenPageSize)
            {
                break;
            }

            if (read > Gathering.Cap)
            {
                throw new QueryRefusedException(TooLarge(Gathering.Cap));
            }

            after = page[^1].Stream.Key;
        }

        return states;
    }

    /// <summary>Up to this many open follow-ups are read one by one; more are read in pages of the follow-up streams.</summary>
    private const int PointReads = 32;

    /// <summary>The page size of the paged read of the follow-up streams.</summary>
    private const int OpenPageSize = 500;

    /// <summary>The reader's person and whether they see every salesperson's follow-ups.</summary>
    private static (string? Person, bool ManageAll) Who(FollowUpReader reader) =>
        (reader.PersonId, reader.Permits is null || reader.Permits(SalesAssistantReadNames.ManageAll));

    /// <summary>The follow-ups the reader sees, by the filters (decision 4: without manage-all, only their own).</summary>
    private static List<FollowUpState> Visible(IReadOnlyList<FollowUpState> states, FollowUpReader reader, IReadOnlyDictionary<string, string>? filters)
    {
        var (person, manageAll) = Who(reader);
        IEnumerable<FollowUpState> rows = states;
        if (!manageAll)
        {
            rows = rows.Where(s => person is not null && string.Equals(s.OwnerId, person, StringComparison.Ordinal));
        }
        else if (filters?.GetValueOrDefault("ownerId") is { } owner)
        {
            rows = owner switch
            {
                Unassigned => rows.Where(s => s.OwnerId is null),
                Me => rows.Where(s => person is not null && string.Equals(s.OwnerId, person, StringComparison.Ordinal)),
                _ => rows.Where(s => string.Equals(s.OwnerId, owner, StringComparison.Ordinal)),
            };
        }

        if (filters?.GetValueOrDefault("targetId") is { } target)
        {
            rows = rows.Where(s => Guid.TryParse(target, out var id) && s.Target.Id == id);
        }

        if (filters?.GetValueOrDefault("kind") is { } kind)
        {
            var k = Gathering.KindOf(kind);
            rows = rows.Where(s => s.Kind == k);
        }

        return [.. rows];
    }

    /// <summary>The names of the rows' targets, owners, opportunities and product groups, read at read time.</summary>
    private sealed record RowNames(Func<FollowUpTarget, string> Target, Func<string, string?> Person, Reasons.Names Reasons);

    private static async Task<RowNames> NamesAsync(ReadScope scope, IReadOnlyList<FollowUpState> states, FollowUpSettings settings, CancellationToken ct)
    {
        var targets = new Dictionary<FollowUpTarget, string>();
        foreach (var target in states.Select(s => s.Target).Distinct())
        {
            targets[target] = target.Kind == TargetKind.Customer
                ? (await StateAsync<CustomerState>(scope, SalesStreams.Customer(scope.Company, target.Id), ct).ConfigureAwait(false))?.Name ?? ""
                : (await StateAsync<ContactState>(scope, CrmStreams.Contact(scope.Company, target.Id), ct).ConfigureAwait(false))?.Name ?? "";
        }

        var opportunities = new Dictionary<Guid, string?>();
        foreach (var id in states.Select(s => s.Facts?.OpportunityId).OfType<Guid>().Distinct())
        {
            opportunities[id] = (await StateAsync<OpportunityState>(scope, CrmStreams.Opportunity(scope.Company, id), ct).ConfigureAwait(false))?.Name;
        }

        var groups = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var code in states.Select(s => s.Facts?.ProductGroup).OfType<string>().Distinct(StringComparer.Ordinal))
        {
            groups[code] = (await StateAsync<ProductPostingGroupState>(scope, FinanceStreams.ProductPostingGroup(scope.Company, code), ct).ConfigureAwait(false))?.Description;
        }

        var people = states.Any(s => s.OwnerId is not null) ? await PeopleAsync(scope, ct).ConfigureAwait(false) : _ => null;
        return new RowNames(
            t => targets.GetValueOrDefault(t) ?? "",
            people,
            new Reasons.Names(
                id => opportunities.GetValueOrDefault(id),
                code => groups.GetValueOrDefault(code),
                code => (settings.Seasonal ?? []).FirstOrDefault(r => string.Equals(r.Code, code, StringComparison.Ordinal))?.Name));
    }

    /// <summary>
    /// The person names of the company's members, by actor id, from the host's person lookup (<c>person</c>) when the
    /// read runs in the host; no names otherwise.
    /// </summary>
    private static async Task<Func<string, string?>> PeopleAsync(ReadScope scope, CancellationToken ct)
    {
        if (scope.Services?.GetService(typeof(ModuleCatalog)) is not ModuleCatalog catalog
            || catalog.Lookups.FirstOrDefault(l => string.Equals(l.Entity, KernelSlots.PersonLookup, StringComparison.Ordinal)) is not { } lookup)
        {
            return _ => null;
        }

        try
        {
            var options = await lookup.Search(scope, "", LookupDefinition.MaxLimit, ct).ConfigureAwait(false);
            var names = options.GroupBy(o => o.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Label, StringComparer.Ordinal);
            return id => names.GetValueOrDefault(id);
        }
        catch (Exception e) when (e is QueryRefusedException or InvalidOperationException or NotSupportedException)
        {
            return _ => null;
        }
    }
}

/// <summary>A row of <c>sales-account.list</c>: a customer's salesperson and key flag.</summary>
/// <param name="Id">The customer (the row opens it).</param>
/// <param name="CustomerId">The customer.</param>
/// <param name="OwnerId">The salesperson, or null.</param>
/// <param name="OwnerName">The salesperson's name, or null.</param>
/// <param name="Key">True for a key customer.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SalesAccountRow(
    [Hidden] string Id,
    [Label("en", "Customer"), Label("et", "Klient"), Hidden, Filter] string CustomerId,
    [Label("en", "Salesperson"), Label("et", "Müügiesindaja"), Hidden] string? OwnerId,
    [Label("en", "Salesperson"), Label("et", "Müügiesindaja")] string? OwnerName,
    [Label("en", "Key customer"), Label("et", "Võtmeklient")] bool Key);

/// <summary>
/// The scheduler's input of <c>follow-up.record</c> (decision 12): fills <c>asOf</c> (the occurrence's date), the signals
/// of the company's <c>follow-up.signals</c> binding and source <c>built-in</c>, naming a bound provider in the provenance
/// sources. Returns nothing to run (skipped) with <c>follow-up.disabled</c>, <c>follow-up.outside-source</c>,
/// <c>follow-up.activity-not-ready</c> or <c>follow-up.too-many-signals</c>.
/// </summary>
/// <param name="readScope">The read scope of an occurrence's company (the host builds it from its kernel).</param>
public sealed class FollowUpRecordInput(Func<ScheduledInputRequest, ReadScope> readScope) : IScheduledInput
{
    private readonly Func<ScheduledInputRequest, ReadScope> _readScope = readScope ?? throw new ArgumentNullException(nameof(readScope));

    /// <inheritdoc />
    public string Command => "follow-up.record";

    /// <inheritdoc />
    public async Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var scope = _readScope(request);
        var settings = await FollowUpReads.SettingsAsync(scope, cancellationToken).ConfigureAwait(false);
        if (settings is not { Enabled: true })
        {
            return ScheduledInputResult.Nothing(new TypedError(FollowUpErrors.Disabled, "The sales assistant is off for this company.", rule: "feature-enabled"));
        }

        if (!string.Equals(settings.RecordSource, FollowUpDefaults.BuiltInSource, StringComparison.Ordinal))
        {
            return ScheduledInputResult.Nothing(new TypedError(
                FollowUpErrors.OutsideSource,
                "The company takes its follow-ups from another source; the built-in run records nothing.",
                rule: "record-source"));
        }

        Gathered gathered;
        try
        {
            gathered = await Gathering.GatherAsync(scope, request.OccurrenceDate, settings, cancellationToken).ConfigureAwait(false);
        }
        catch (GatherRefusedException e) when (e.Error.Code is FollowUpErrors.ActivityNotReady or FollowUpErrors.TooMuchHistory)
        {
            return ScheduledInputResult.Nothing(e.Error);
        }
        catch (GatherRefusedException e)
        {
            return new ScheduledInputResult(null, [e.Error]);
        }

        if (gathered.Signals.Count > RecordHandler.MaxSignals)
        {
            return ScheduledInputResult.Nothing(new TypedError(
                FollowUpErrors.TooManySignals,
                FormattableString.Invariant($"The day gives more than {RecordHandler.MaxSignals} signals; nothing is recorded."),
                "signals",
                "max-signals",
                args: ErrorArgs.Of(("max", RecordHandler.MaxSignals.ToString(CultureInfo.InvariantCulture)))));
        }

        if (request.Command is not RecordFollowUps step)
        {
            return new ScheduledInputResult(null, [new TypedError(FollowUpErrors.SourceRequired, "The schedule step is not follow-up.record.", "command", "record-step")]);
        }

        var command = step with { AsOf = request.OccurrenceDate, Signals = gathered.Signals, Source = FollowUpDefaults.BuiltInSource };
        IReadOnlyList<SourceReference>? sources = gathered.Provider is { } provider
            ? [new SourceReference("rule-provider", FollowUpSlots.Signals.Name + ":" + provider, Label: provider)]
            : null;
        return new ScheduledInputResult(command, [], sources);
    }
}
