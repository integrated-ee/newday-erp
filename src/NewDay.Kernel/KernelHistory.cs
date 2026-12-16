using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// Read access to what a kernel committed: journal entries, audit records and events. Every kernel
/// store implements it (the in-memory kernel for tests, the PostgreSQL kernel in production), and
/// <see cref="ExplainService"/> builds explanations and record histories on top of it. Read-only.
/// <para>
/// Entry queries come in two parts so a database store never loads a whole account: an aggregate
/// (<see cref="SummarizeEntriesAsync"/>, a <c>SUM</c>/<c>COUNT</c>) and a bounded page
/// (<see cref="FindEntriesAsync"/>, keyset-paged by sequence). They are separate reads: entries
/// committed between them may show in one and not the other.
/// </para>
/// </summary>
public interface IKernelHistory : IStreamLog
{
    /// <summary>Every committed version of a versioned master-data record, oldest first; empty when it has none (explain and record history).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default);

    /// <summary>
    /// The latest committed version of a record, or 0 when it has none. Internal records (ADR 0038) return no
    /// master-data history, only their current version, so reading only the latest version avoids loading every saved
    /// state. The default reads <see cref="ReadRecordVersionsAsync"/>; stores override it with an O(1) read.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="record">The record.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<long> ReadLatestRecordVersionAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default)
    {
        var versions = await ReadRecordVersionsAsync(tenant, record, cancellationToken).ConfigureAwait(false);
        return versions.Count == 0 ? 0 : versions[^1].Version;
    }

    /// <summary>
    /// The rows of the company's balance projection that match <paramref name="query"/> (spec
    /// docs/specs/balance-projection.md, #303): per account, global dimension values and calendar month, the debit and
    /// credit movements of the primary ledger, kept in the commit transaction of every posting. Every balance read
    /// (account balances, journal totals, reports) totals whole months from these rows and reads journal lines only for
    /// the partial months at the ends of its range.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company; rows of other companies never match.</param>
    /// <param name="query">The filters; null members do not filter.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// The default sums the rows from every entry in the months asked with <see cref="FindEntriesAsync"/>, for a history
    /// that keeps no projection; the kernels keep it and override this.
    /// </remarks>
    Task<IReadOnlyList<PeriodBalance>> ReadPeriodBalancesAsync(TenantId tenant, CompanyId company, PeriodBalanceQuery query, CancellationToken cancellationToken = default) =>
        BalanceReads.RowsFromEntriesAsync(this, tenant, company, query, cancellationToken);

    /// <summary>
    /// Totals over every committed entry of a company that matches <paramref name="query"/>: how many
    /// entries match, and the sum of their lines that pass <see cref="EntryQuery.MatchesLine"/>.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company; entries of other companies never match.</param>
    /// <param name="query">The filters; null members do not filter.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default);

    /// <summary>
    /// The balances of several parties in one read: per party, the sum of its lines on every account of the company's
    /// primary ledger (debit positive). A party without lines is left out. Lists use it for a page of rows (one grouped
    /// query on PostgreSQL), so a list shows the same balance as the record without one round trip per row. The
    /// default sums each party with <see cref="SummarizeEntriesAsync"/>.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="parties">The parties.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<PartyRef, decimal>> SummarizePartyBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parties);
        var balances = new Dictionary<PartyRef, decimal>();
        foreach (var party in parties.Distinct())
        {
            var totals = await SummarizeEntriesAsync(tenant, company, new EntryQuery(Party: party), cancellationToken).ConfigureAwait(false);
            if (totals.EntryCount > 0)
            {
                balances[party] = totals.Amount;
            }
        }

        return balances;
    }

    /// <summary>
    /// An account's balance split by stock reference, with the lines without one apart (docs/specs/inventory.md): per item and
    /// location, the sum of the account's lines on the company's primary ledger (debit positive). The default reads the
    /// account's entries with <see cref="FindEntriesAsync"/>; stores override it with one grouped read.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="account">The account.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<StockBalances> SummarizeStockBalancesAsync(TenantId tenant, CompanyId company, string account, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(account);
        var query = new EntryQuery(Account: account);
        var rows = new List<(string?, string?, decimal)>();
        long? after = null;
        while (true)
        {
            var page = await FindEntriesAsync(tenant, company, query, 1000, after, cancellationToken).ConfigureAwait(false);
            rows.AddRange(page.SelectMany(e => e.Entry.Lines.Where(query.MatchesLine)).Select(l => (l.Stock?.Item, l.Stock?.Location, l.Amount.Amount)));
            if (page.Count < 1000)
            {
                break;
            }

            after = page[^1].Sequence;
        }

        return StockBalances.Of(account, rows);
    }

    /// <summary>
    /// The balances of several accounts in one read: per account, the sum of its lines on the company's primary ledger
    /// (debit positive) posted on or before <paramref name="asOf"/>. An account without lines is left out. The chart of
    /// accounts uses it for a page of rows (one grouped query on PostgreSQL). The default is the net of
    /// <see cref="SummarizeJournalAsync"/> to <paramref name="asOf"/>: whole months from the balance projection, journal
    /// entries only of <paramref name="asOf"/>'s own month (spec docs/specs/balance-projection.md).
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="accounts">The account numbers.</param>
    /// <param name="asOf">The last posting date included, or null for every line.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<string, decimal>> SummarizeAccountBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<string> accounts, DateOnly? asOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var distinct = accounts.Distinct(StringComparer.Ordinal).ToArray();
        if (distinct.Length == 0)
        {
            return new Dictionary<string, decimal>(StringComparer.Ordinal);
        }

        var totals = await SummarizeJournalAsync(tenant, company, new JournalLineQuery(distinct, To: asOf), cancellationToken).ConfigureAwait(false);
        return totals.ToDictionary(t => t.Account, t => t.Net, StringComparer.Ordinal);
    }

    /// <summary>
    /// For each account in <paramref name="accounts"/>, the primary-ledger balance split into lines carrying a cost object
    /// and lines without one (#538), read from an O(1) balance source where the kernel keeps one. Accounts without lines
    /// are left out. The default totals each account with <see cref="SummarizeEntriesAsync"/>.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="accounts">The account numbers.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> SummarizeCostObjectBalancesAsync(
        TenantId tenant, CompanyId company, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var balances = new Dictionary<string, AccountCostObjectBalance>(StringComparer.Ordinal);
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            var total = await SummarizeEntriesAsync(tenant, company, new EntryQuery(Account: account), cancellationToken).ConfigureAwait(false);
            if (total.EntryCount == 0)
            {
                continue;
            }

            var unreferenced = await SummarizeEntriesAsync(tenant, company, new EntryQuery(Account: account, WithoutCostObject: true), cancellationToken).ConfigureAwait(false);
            balances[account] = new AccountCostObjectBalance(account, total.Amount - unreferenced.Amount, unreferenced.Amount);
        }

        return balances;
    }

    /// <summary>
    /// One page of the committed entries of a company that match <paramref name="query"/>, newest first (sequence
    /// descending), whole: what an account's journal lists. The default reads every match with
    /// <see cref="FindEntriesAsync"/>; stores override it with one bounded read.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="query">The filters; null members do not filter.</param>
    /// <param name="limit">The most entries to return; at least 1.</param>
    /// <param name="before">Only entries with a smaller sequence; null for the newest.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyList<PostedEntry>> FindEntriesNewestFirstAsync(
        TenantId tenant, CompanyId company, EntryQuery query, int limit, long? before = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var all = new List<PostedEntry>();
        long? after = null;
        while (true)
        {
            var page = await FindEntriesAsync(tenant, company, query, 1000, after, cancellationToken).ConfigureAwait(false);
            all.AddRange(page);
            if (page.Count < 1000)
            {
                break;
            }

            after = page[^1].Sequence;
        }

        return [.. all.Where(e => before is null || e.Sequence < before).OrderByDescending(e => e.Sequence).Take(limit)];
    }

    /// <summary>
    /// One page of the committed entries of a company that match <paramref name="query"/>, in sequence
    /// order, whole (with every line). See <see cref="EntryQuery.Matches"/> for what matches.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company; entries of other companies never match.</param>
    /// <param name="query">The filters; null members do not filter.</param>
    /// <param name="limit">The most entries to return; at least 1.</param>
    /// <param name="after">Only entries with a greater sequence; null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(
        TenantId tenant,
        CompanyId company,
        EntryQuery query,
        int limit,
        long? after = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The audit records of the given commands, in commit order; commands without one are skipped. A
    /// command id has at most one audit record per tenant (it is the command's idempotency key), and
    /// stores enforce that, e.g. with a unique index.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="commandIds">The command ids.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// One page of the activity log of a company: its audit records that match <paramref name="query"/>, newest first
    /// (by commit, then step, descending), with the streams each command changed and the document of its first entry
    /// (spec docs/specs/provenance-and-activity-log.md section 5). A filtering scan examines at most
    /// <see cref="ActivityQuery.ScanBudget"/> audit records per page and then ends the page early with a cursor.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company; audit records of other companies never match.</param>
    /// <param name="query">The filters.</param>
    /// <param name="limit">The most rows, 1 to <see cref="ActivityQuery.MaxLimit"/>.</param>
    /// <param name="after">The cursor of the previous page (<see cref="ActivityPage.Next"/>), or null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="limit"/> is out of range.</exception>
    /// <exception cref="FormatException"><paramref name="after"/> was not made for this company and query.</exception>
    /// <exception cref="NotSupportedException">The history keeps no activity log (a test double); both kernels do.</exception>
    Task<ActivityPage> FindActivityAsync(
        TenantId tenant,
        CompanyId company,
        ActivityQuery query,
        int limit,
        string? after = null,
        CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This history keeps no activity log.");

    /// <summary>The events the given commands appended, in log order.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="commandIds">The command ids.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default);

    /// <summary>
    /// Where committed plans sit in the event log (spec docs/specs/kernel-ids-audit.md §3, #270), so explain cuts a
    /// posting's account names off as the command result and a retry do (<c>AccountNameCutoff.ForStep</c>): per plan,
    /// the first and last log position of each step's events and, for a plan that appended none, what was committed
    /// before it: the position of the last event (<see cref="PlanLogPositions.Before"/>) and, for each of
    /// <paramref name="streams"/>, the stream's version (<see cref="PlanLogPositions.StreamsBefore"/>). Positions and
    /// versions only, never event payloads; a plan that is not found, or is another tenant's, is left out.
    /// <para>
    /// The in-memory kernel commits one plan at a time, so its positions are exact. The PostgreSQL kernel places a plan
    /// without events by the transaction of its journal entries, in the order subscribers read the log (<c>tx_id</c>,
    /// then position): an event of an earlier transaction is before the plan, and a stream's version before it is the
    /// last version an earlier transaction appended. That is exact when commits do not overlap. Known limit (ADR 0013
    /// item 4, follow-up #767): a rename of an account the posting did not read, by a transaction with a lower
    /// <c>tx_id</c> that committed after the posting decided (or was still in flight at its commit), counts as before
    /// it; the reference is the first result's names, taken from the decision snapshot.
    /// </para>
    /// <para>
    /// Every kernel history declares it (an architecture test checks); this default, a test double's, finds none, and
    /// explain then cuts a posting's names off at its own last event, or its commit time when it appended none.
    /// </para>
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="planIds">The plan ids (<see cref="AuditRecord.PlanId"/>).</param>
    /// <param name="streams">The streams whose versions before a plan without events are wanted; null or empty for none.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyDictionary<Guid, PlanLogPositions>> FindPlanLogPositionsAsync(
        TenantId tenant, IReadOnlyCollection<Guid> planIds, IReadOnlyCollection<StreamId>? streams = null, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyDictionary<Guid, PlanLogPositions>>(new Dictionary<Guid, PlanLogPositions>());

    /// <summary>
    /// For each query, the stream of one event its command appended on a stream of one of <paramref name="categories"/>:
    /// the one whose key is the query's <see cref="RecordStreamQuery.PreferredKey"/> when the command appended one there,
    /// else the first in log order (docs/specs/general-journal-ui.md §4: the record of the document that posted an
    /// entry). Streams only, never event payloads, so a command with thousands of events costs one row per query; a
    /// query whose command appended nothing in those categories is left out. The default reads the commands' events
    /// with <see cref="FindEventsAsync"/>; the PostgreSQL kernel reads one row per query.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="queries">The commands, each with the key it prefers.</param>
    /// <param name="categories">The stream categories that count (the record types').</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<RecordStreamQuery, StreamId>> FindRecordStreamsAsync(
        TenantId tenant, IReadOnlyCollection<RecordStreamQuery> queries, IReadOnlyCollection<string> categories, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(categories);
        var found = new Dictionary<RecordStreamQuery, StreamId>();
        if (queries.Count == 0 || categories.Count == 0)
        {
            return found;
        }

        var events = await FindEventsAsync(tenant, [.. queries.Select(q => q.CommandId).Distinct()], cancellationToken).ConfigureAwait(false);
        return RecordStreamQuery.Choose(queries, categories, events.Select(e => (e.CommandId, e.Position, e.Stream)));
    }

    /// <summary>
    /// Every event of several streams in one read, in log (position) order; streams without events contribute none.
    /// Explain reads the accounts of a page this way (ADR 0013). The default reads each stream with
    /// <see cref="IStreamLog.ReadStreamAsync"/>.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="streams">The streams.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyList<RecordedEvent>> ReadStreamsAsync(TenantId tenant, IReadOnlyCollection<StreamId> streams, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(streams);
        var events = new List<RecordedEvent>();
        foreach (var stream in streams.Distinct())
        {
            events.AddRange(await ReadStreamAsync(tenant, stream, cancellationToken).ConfigureAwait(false));
        }

        return [.. events.OrderBy(e => e.Position)];
    }

    /// <summary>
    /// The totals per account of the company's journal lines that match <paramref name="query"/>, in ordinal account
    /// order; accounts without a matching line are left out (see <see cref="IExplainService.SummarizeJournalAsync"/>).
    /// The default totals the whole calendar months of the range from <see cref="ReadPeriodBalancesAsync"/> and reads
    /// entries (<see cref="FindEntriesAsync"/>, commit times from <see cref="FindAuditAsync"/>) only for the partial
    /// months at its ends; with <see cref="JournalLineQuery.KnownAt"/> it takes out the lines of the whole months
    /// committed after the instant, read newest first (<see cref="FindEntriesNewestFirstAsync"/>). Stores override it
    /// with one grouped read. A whole month whose only matching lines are zero-amount lines committed after "known at"
    /// still lists its account (with zeros): the projection does not count lines.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="query">The filters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(TenantId tenant, CompanyId company, JournalLineQuery query, CancellationToken cancellationToken = default) =>
        BalanceReads.TotalsAsync(this, tenant, company, query, at => BalanceReads.LateAsync(this, tenant, company, at, cancellationToken), cancellationToken);

    /// <summary>
    /// One page of the company's journal lines that match <paramref name="query"/>, in <paramref name="order"/> (see
    /// <see cref="IExplainService.FindJournalLinesAsync"/>). The default reads every match in memory; stores override it
    /// with one bounded keyset read.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="query">The filters.</param>
    /// <param name="order">The order of the lines and of the cursor.</param>
    /// <param name="limit">The most lines; at least 1.</param>
    /// <param name="after">The last line of the previous page, or null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        TenantId tenant, CompanyId company, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var rows = await MatchingJournalLinesAsync(tenant, company, query, cancellationToken).ConfigureAwait(false);
        return [.. JournalLineRows.Sort(rows, order).Where(r => after is null || after.Precedes(r, order)).Take(limit)];
    }

    /// <summary>
    /// The highest journal entry sequence of the company whose command committed at or before
    /// <paramref name="knownAt"/> (every entry when null); 0 when there is none.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="knownAt">The instant, or null for now.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <remarks>
    /// The default reads the newest entries in growing pages (<see cref="FindEntriesNewestFirstAsync"/>) until one
    /// committed by the instant. That relies on entry sequences following commit order, which holds for the in-memory
    /// kernel (one commit at a time). PostgreSQL does not rely on it: entry ids are taken at insert and commits run
    /// concurrently, so it filters on the commit time directly.
    /// </remarks>
    Task<long> JournalPositionAsync(TenantId tenant, CompanyId company, DateTimeOffset? knownAt, CancellationToken cancellationToken = default) =>
        BalanceReads.PositionAsync(this, tenant, company, knownAt, cancellationToken);

    /// <summary>
    /// Several journal reads of one report run (see <see cref="IExplainService.ReadJournalBatchAsync"/>). The default
    /// reads each in turn, finding the entries committed after each "known at" instant once for the whole batch;
    /// PostgreSQL reads them in one REPEATABLE READ transaction.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="batch">The reads.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<JournalReadResult> ReadJournalBatchAsync(TenantId tenant, CompanyId company, JournalReadBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var late = new Dictionary<DateTimeOffset, LateEntries>();
        async Task<LateEntries> LateAt(DateTimeOffset at)
        {
            if (!late.TryGetValue(at, out var found))
            {
                late[at] = found = await BalanceReads.LateAsync(this, tenant, company, at, cancellationToken).ConfigureAwait(false);
            }

            return found;
        }

        var totals = new List<IReadOnlyList<JournalAccountTotals>>();
        foreach (var query in batch.Totals)
        {
            totals.Add(await BalanceReads.TotalsAsync(this, tenant, company, query, LateAt, cancellationToken).ConfigureAwait(false));
        }

        var lines = batch.Lines is { } page
            ? await FindJournalLinesAsync(tenant, company, page.Query, page.Order, page.Limit, page.After, cancellationToken).ConfigureAwait(false)
            : [];
        var position = !batch.Position ? 0L
            : batch.PositionAt is { } positionAt ? (await LateAt(positionAt).ConfigureAwait(false)).Position
            : await BalanceReads.PositionAsync(this, tenant, company, null, cancellationToken).ConfigureAwait(false);
        return new JournalReadResult(totals, lines, position);
    }

    private async Task<IReadOnlyList<JournalLineRow>> MatchingJournalLinesAsync(TenantId tenant, CompanyId company, JournalLineQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.SlotValues() is not { } slots)
        {
            return [];
        }

        var entries = await CommittedEntriesAsync(tenant, company, new EntryQuery(From: query.From, To: query.To, ClosingEntries: query.ClosingEntries), cancellationToken).ConfigureAwait(false);
        return [.. entries
            .Where(e => query.MatchesEntry(e.Entry, e.CommittedAt))
            .SelectMany(e => Enumerable.Range(0, e.Entry.Entry.Lines.Count)
                .Where(i => query.MatchesLine(e.Entry.Entry.Lines[i], slots))
                .Select(i => new JournalLineRow(e.Entry.Sequence, i, e.Entry.Entry.PostingDate, e.Entry.Entry.DocumentNo, e.Entry.Entry.Description, e.CommittedAt, e.Entry.Entry.Lines[i], e.Entry.Entry.Closing)))];
    }

    private async Task<IReadOnlyList<(PostedEntry Entry, DateTimeOffset CommittedAt)>> CommittedEntriesAsync(
        TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken)
    {
        var entries = new List<PostedEntry>();
        long? after = null;
        while (true)
        {
            var page = await FindEntriesAsync(tenant, company, query, 1000, after, cancellationToken).ConfigureAwait(false);
            entries.AddRange(page);
            if (page.Count < 1000)
            {
                break;
            }

            after = page[^1].Sequence;
        }

        if (entries.Count == 0)
        {
            return [];
        }

        var audits = await FindAuditAsync(tenant, [.. entries.Select(e => e.CommandId).Distinct()], cancellationToken).ConfigureAwait(false);
        var committed = new Dictionary<Guid, DateTimeOffset>();
        foreach (var audit in audits)
        {
            committed.TryAdd(audit.CommandId, audit.CommittedAt);
        }

        return [.. entries.Select(e => (e, committed.TryGetValue(e.CommandId, out var at)
            ? at
            : throw new InvalidOperationException($"Journal entry {e.Sequence} has no audit record for command {e.CommandId}; every committed command must have one.")))];
    }
}

/// <summary>
/// Rebuilds what a kernel keeps from what it logged, the same way in every kernel: projection rows
/// from the event log, and versioned records from their change log. A rebuild gives identical rows
/// (scenario K10); the kernels' tests compare the two.
/// </summary>
public static class KernelRebuild
{
    /// <summary>
    /// The state and version of every stream: event streams and synchronous projection rows folded
    /// from <paramref name="log"/> in order, and each record's latest version from <paramref name="records"/>.
    /// </summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="log">Every committed event, in log order.</param>
    /// <param name="records">Every committed record version.</param>
    public static IReadOnlyDictionary<StreamId, StreamSnapshot> Streams(ModuleCatalog catalog, IEnumerable<RecordedEvent> log, IEnumerable<StoredRecordVersion> records)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(records);
        var streams = new Dictionary<StreamId, StreamSnapshot>();
        foreach (var recorded in log)
        {
            // States go through JSON as the kernels store them, so a fold that sees them (ADR 0017) sees what a commit saw.
            var current = streams.GetValueOrDefault(recorded.Stream);
            var next = new StreamSnapshot(RoundTrip(catalog, recorded.Stream, catalog.Apply(recorded.Stream, current.State, recorded.Event)), current.Version + 1);
            streams[recorded.Stream] = next;
            foreach (var (row, apply) in catalog.SyncProjectionsOf(recorded.Stream, recorded.Event, current.State, next.State))
            {
                if (ModuleCatalog.FoldRow(streams.GetValueOrDefault(row), apply) is { } folded)
                {
                    streams[row] = folded;
                }
            }
        }

        foreach (var (row, snapshot) in RecordProjectionRows(catalog, records, null))
        {
            streams[row] = snapshot;
        }

        foreach (var version in records)
        {
            if (version.Version > streams.GetValueOrDefault(version.Record).Version)
            {
                streams[version.Record] = new StreamSnapshot(version.State, version.Version);
            }
        }

        foreach (var (row, snapshot) in RecordDirectoryRows(catalog, streams.Keys.Where(s => catalog.IsRecord(s.Category)).ToArray(), catalog.RecordDirectories.Keys.ToArray()))
        {
            streams[row] = snapshot;
        }

        return InStreamOrder(streams);
    }

    /// <summary>
    /// The streams enumerated in ordinal order of their names (<c>{category}/{key}</c>), whatever order they were stored or
    /// rebuilt in: a kernel's streams, its replay and this rebuild list the same streams in the same order, so a record saved
    /// between two event streams' first events (e.g. <c>number-series.prefixes/{company}</c>) compares equal.
    /// </summary>
    /// <param name="streams">The streams.</param>
    public static IReadOnlyDictionary<StreamId, StreamSnapshot> InStreamOrder(IEnumerable<KeyValuePair<StreamId, StreamSnapshot>> streams)
    {
        ArgumentNullException.ThrowIfNull(streams);
        // A Dictionary that is only added to enumerates in insertion order (the runtime's behaviour, relied on here and
        // pinned by the rebuild tests that compare enumerations); nothing is ever removed from this one.
        var ordered = new Dictionary<StreamId, StreamSnapshot>();
        foreach (var (stream, snapshot) in streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal))
        {
            ordered.Add(stream, snapshot);
        }

        return ordered;
    }

    /// <summary>
    /// The rows of the given record directories (ADR 0022) listing <paramref name="records"/>: each row's keys in ordinal
    /// order, its version their count, as the commits that saved the records' first versions wrote them.
    /// </summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="records">Every record that has a version.</param>
    /// <param name="categories">The directory categories to build.</param>
    public static IReadOnlyDictionary<StreamId, StreamSnapshot> RecordDirectoryRows(ModuleCatalog catalog, IEnumerable<StreamId> records, IReadOnlyCollection<string> categories)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(records);
        ArgumentNullException.ThrowIfNull(categories);
        var wanted = categories.ToHashSet(StringComparer.Ordinal);
        var rows = new Dictionary<StreamId, StreamSnapshot>();
        foreach (var record in records.Distinct().OrderBy(r => r.Key, StringComparer.Ordinal))
        {
            foreach (var row in catalog.RecordDirectoryRowsOf(record).Where(r => wanted.Contains(r.Category)))
            {
                var before = rows.GetValueOrDefault(row);
                rows[row] = new StreamSnapshot(RecordKeys.Add(before.State as RecordKeys, record.Key), before.Version + 1);
            }
        }

        return rows;
    }

    /// <summary>
    /// The rows of the record projections (ADR 0023) folded from the record versions in the order given, which is commit
    /// order (PostgreSQL's <c>record_version.id</c>, the in-memory change log), each version from the one before it of its
    /// record, exactly as the commits folded them (P57, P58); only <paramref name="categories"/> when given.
    /// </summary>
    private static Dictionary<StreamId, StreamSnapshot> RecordProjectionRows(ModuleCatalog catalog, IEnumerable<StoredRecordVersion> records, HashSet<string>? categories)
    {
        var rows = new Dictionary<StreamId, StreamSnapshot>();
        var states = new Dictionary<StreamId, object>();
        foreach (var version in records)
        {
            var before = states.GetValueOrDefault(version.Record);
            foreach (var (row, apply) in catalog.RecordProjectionsOf(version.Record, before, version.State))
            {
                if (categories is null || categories.Contains(row.Category))
                {
                    var current = rows.GetValueOrDefault(row);
                    rows[row] = new StreamSnapshot(RoundTrip(catalog, row, apply(current.State)), current.Version + 1);
                }
            }

            states[version.Record] = version.State;
        }

        return rows;
    }

    /// <summary>
    /// The rows of the given synchronous projection categories folded from <paramref name="log"/> in order, with the
    /// versions <see cref="Streams"/> gives them (one per event folded in): what a category that was not folded by the
    /// commits so far (newly registered) holds.
    /// </summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="log">Every committed event, in log order.</param>
    /// <param name="categories">The synchronous projection categories to fold.</param>
    /// <param name="records">Every committed record version, for the categories folded from record saves (ADR 0023); none when null.</param>
    public static IReadOnlyDictionary<StreamId, StreamSnapshot> SyncProjectionRows(
        ModuleCatalog catalog, IEnumerable<RecordedEvent> log, IReadOnlyCollection<string> categories, IEnumerable<StoredRecordVersion>? records = null)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(log);
        ArgumentNullException.ThrowIfNull(categories);
        var wanted = categories.ToHashSet(StringComparer.Ordinal);
        var rows = new Dictionary<StreamId, StreamSnapshot>();

        // The appended streams' states before and after each event, rebuilt from the log as the commits saw them, for
        // folds that read them (ADR 0017); only streams whose events a wanted category folds are kept.
        var states = new Dictionary<StreamId, object?>();
        foreach (var recorded in log)
        {
            var before = states.GetValueOrDefault(recorded.Stream);
            var after = catalog.StateType(recorded.Stream.Category) is null || catalog.IsSyncProjection(recorded.Stream.Category)
                ? null
                : RoundTrip(catalog, recorded.Stream, catalog.Apply(recorded.Stream, before, recorded.Event));
            states[recorded.Stream] = after;

            // Keys may depend on the states before and after the event (period-close decision 20).
            var folds = catalog.SyncProjectionRowsOf(recorded.Stream, recorded.Event, before, after).Any(row => wanted.Contains(row.Category));
            if (!folds)
            {
                continue;
            }

            foreach (var (row, apply) in catalog.SyncProjectionsOf(recorded.Stream, recorded.Event, before, after))
            {
                if (wanted.Contains(row.Category))
                {
                    if (ModuleCatalog.FoldRow(rows.GetValueOrDefault(row), apply) is { } folded)
                    {
                        rows[row] = folded;
                    }
                }
            }
        }

        foreach (var (row, snapshot) in RecordProjectionRows(catalog, records ?? [], wanted))
        {
            rows[row] = snapshot;
        }

        return rows;
    }

    /// <summary>A stream's state written and read back as JSON, as the kernels store it; null stays null.</summary>
    private static object? RoundTrip(ModuleCatalog catalog, StreamId stream, object? state) =>
        state is null || catalog.StateType(stream.Category) is not { } type
            ? state
            : JsonSerializer.Deserialize(KernelJson.Serialize(state), type, KernelJson.Options);

    /// <summary>The rows of a read model folded from <paramref name="log"/> from scratch, in ordinal key order.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="name">The read model's name.</param>
    /// <param name="log">Every committed event, in delivery (commit) order.</param>
    public static IReadOnlyList<KeyValuePair<string, object>> ReadModel(ModuleCatalog catalog, string name, IEnumerable<RecordedEvent> log)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        ArgumentNullException.ThrowIfNull(log);
        var rows = new SortedDictionary<string, object>(StringComparer.Ordinal);
        var batch = new ReadModelBatch(key => rows.GetValueOrDefault(key));
        foreach (var recorded in log)
        {
            catalog.ApplyReadModel(name, recorded, batch);
            foreach (var (key, row) in batch.Changes)
            {
                if (row is null)
                {
                    rows.Remove(key);
                }
                else
                {
                    rows[key] = row;
                }
            }

            batch.Clear();
        }

        return [.. rows];
    }
}

/// <summary>
/// Where a committed plan sits in the event log (<see cref="IKernelHistory.FindPlanLogPositionsAsync"/>, spec
/// docs/specs/kernel-ids-audit.md §3): enough to cut a posting step's account names off at a place in the log.
/// </summary>
/// <param name="Steps">The plan's steps in step order (follow-up commands included), each with its events' positions.</param>
/// <param name="Before">
/// For a plan that appended no events, the position of the last event committed before it (0 when there is none); null
/// when the plan appended events (their positions place it) or the kernel cannot tell. On PostgreSQL it is the last event
/// of an earlier transaction, and it does not cut off the names of a stream listed in <paramref name="StreamsBefore"/>:
/// only of streams that were not asked for, so a caller that passes no streams gets position order only.
/// </param>
/// <param name="CommittedAt">When the plan committed (UTC).</param>
/// <param name="StreamsBefore">
/// For a plan that appended no events, on a kernel whose log orders commits by transaction (PostgreSQL), each requested
/// stream's version as the transactions before the plan left it (0 when none appended to it); null otherwise, and then
/// <paramref name="Before"/> places the plan.
/// </param>
public sealed record PlanLogPositions(
    IReadOnlyList<PlanStepPositions> Steps, long? Before, DateTimeOffset CommittedAt, IReadOnlyDictionary<StreamId, long>? StreamsBefore = null)
{
    /// <summary>The index of the step that committed <paramref name="commandId"/>, from 0; -1 when it is not a step of the plan.</summary>
    /// <param name="commandId">The command id.</param>
    public int StepOf(Guid commandId)
    {
        for (var i = 0; i < Steps.Count; i++)
        {
            if (Steps[i].CommandId == commandId)
            {
                return i;
            }
        }

        return -1;
    }
}

/// <summary>One step of a committed plan and where its events are in the log.</summary>
/// <param name="CommandId">The step's command id.</param>
/// <param name="First">The position of its first event; null when it appended none.</param>
/// <param name="Last">The position of its last event; null when it appended none.</param>
public sealed record PlanStepPositions(Guid CommandId, long? First, long? Last);

/// <summary>Totals of the entries that match an <see cref="EntryQuery"/>.</summary>
/// <param name="EntryCount">How many entries match.</param>
/// <param name="Amount">The sum of their lines that pass <see cref="EntryQuery.MatchesLine"/>.</param>
/// <param name="Currency">The accounting currency of those lines, or null when there are none.</param>
public sealed record EntryTotals(int EntryCount, decimal Amount, string? Currency)
{
    /// <summary>No entries.</summary>
    public static EntryTotals None { get; } = new(0, 0m, null);
}

/// <summary>
/// Filters for <see cref="IKernelHistory"/> entry queries; null members do not filter. Only lines of
/// the primary ledger (<see cref="JournalLine.Ledger"/> null) count, so a parallel ledger never
/// doubles a balance.
/// </summary>
/// <param name="Sequence">Only the entry with this sequence.</param>
/// <param name="DocumentNo">Only entries with this document number (ordinal comparison).</param>
/// <param name="Account">Only lines on this account.</param>
/// <param name="Party">Only lines of this party (on <paramref name="Account"/> when both are given, on the same line).</param>
/// <param name="From">Only entries posted on or after this date.</param>
/// <param name="To">Only entries posted on or before this date.</param>
/// <param name="Stock">Only lines with this stock reference (item and location).</param>
/// <param name="CostObject">Only lines with this cost object (e.g. a production order's reference; ADR 0039).</param>
/// <param name="CommandId">Only entries the command with this id posted (erratum E86, ADR 0039).</param>
/// <param name="ClosingEntries">Which entries count by their closing mark (docs/specs/year-end-close.md); every entry by default.</param>
/// <param name="WithoutCostObject">When true, only lines with no cost object match (#538).</param>
public sealed record EntryQuery(
    long? Sequence = null,
    string? DocumentNo = null,
    string? Account = null,
    PartyRef? Party = null,
    DateOnly? From = null,
    DateOnly? To = null,
    StockRef? Stock = null,
    CostObjectRef? CostObject = null,
    Guid? CommandId = null,
    ClosingEntries ClosingEntries = ClosingEntries.Include,
    bool WithoutCostObject = false)
{
    /// <summary>True when <paramref name="line"/> is on the primary ledger and passes the account and party filters.</summary>
    /// <param name="line">A journal line.</param>
    public bool MatchesLine(JournalLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Ledger is null
            && (Account is null || string.Equals(line.Account, Account, StringComparison.Ordinal))
            && (Party is null || line.Party == Party)
            && (Stock is null || line.Stock == Stock)
            && (CostObject is null || line.CostObject == CostObject)
            && (!WithoutCostObject || line.CostObject is null);
    }

    /// <summary>True when <paramref name="entry"/> passes the entry filters and has at least one line that <see cref="MatchesLine"/>.</summary>
    /// <param name="entry">A posted entry.</param>
    public bool Matches(PostedEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        return (Sequence is null || entry.Sequence == Sequence)
            && (CommandId is null || entry.CommandId == CommandId)
            && (DocumentNo is null || string.Equals(entry.Entry.DocumentNo, DocumentNo, StringComparison.Ordinal))
            && (From is null || entry.Entry.PostingDate >= From)
            && (To is null || entry.Entry.PostingDate <= To)
            && ClosingEntries.Counts(entry.Entry.Closing)
            && entry.Entry.Lines.Any(MatchesLine);
    }

    /// <summary>The totals of <paramref name="entries"/> that match; a reference for stores that total in memory.</summary>
    /// <param name="entries">Candidate entries.</param>
    public EntryTotals Totals(IEnumerable<PostedEntry> entries)
    {
        ArgumentNullException.ThrowIfNull(entries);
        var count = 0;
        var amount = 0m;
        string? currency = null;
        foreach (var entry in entries.Where(Matches))
        {
            count++;
            foreach (var line in entry.Entry.Lines.Where(MatchesLine))
            {
                amount += line.Amount.Amount;
                currency ??= line.Amount.Currency.Code;
            }
        }

        return new EntryTotals(count, amount, currency);
    }
}

/// <summary>A command whose record stream <see cref="IKernelHistory.FindRecordStreamsAsync"/> looks for.</summary>
/// <param name="CommandId">The command.</param>
/// <param name="PreferredKey">The stream key to take when the command appended an event there (a document number's key), or null.</param>
public sealed record RecordStreamQuery(Guid CommandId, string? PreferredKey)
{
    /// <summary>
    /// The choice of <see cref="IKernelHistory.FindRecordStreamsAsync"/> over a command's events (command, position,
    /// stream): per query, the stream with the preferred key among the given categories, else the first by position.
    /// </summary>
    /// <param name="queries">The queries.</param>
    /// <param name="categories">The categories that count.</param>
    /// <param name="events">The commands' events.</param>
    public static IReadOnlyDictionary<RecordStreamQuery, StreamId> Choose(
        IEnumerable<RecordStreamQuery> queries, IReadOnlyCollection<string> categories, IEnumerable<(Guid CommandId, long Position, StreamId Stream)> events)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(categories);
        ArgumentNullException.ThrowIfNull(events);
        var wanted = categories.ToHashSet(StringComparer.Ordinal);
        var byCommand = events
            .Where(e => wanted.Contains(e.Stream.Category))
            .GroupBy(e => e.CommandId)
            .ToDictionary(g => g.Key, g => g.OrderBy(e => e.Position).Select(e => e.Stream).ToArray());
        var found = new Dictionary<RecordStreamQuery, StreamId>();
        foreach (var query in queries.Distinct())
        {
            if (byCommand.TryGetValue(query.CommandId, out var streams) && streams.Length > 0)
            {
                var preferred = query.PreferredKey is null
                    ? null
                    : streams.Where(s => string.Equals(s.Key, query.PreferredKey, StringComparison.Ordinal)).Select(s => (StreamId?)s).FirstOrDefault();
                found[query] = preferred ?? streams[0];
            }
        }

        return found;
    }
}
