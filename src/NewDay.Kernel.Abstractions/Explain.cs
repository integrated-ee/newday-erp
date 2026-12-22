using System.Text.Json.Serialization;

namespace NewDay.Kernel;

/// <summary>
/// Explains numbers: walks from a balance, a journal entry, a single journal line or a document back
/// to the journal entries behind it, the commands that posted them, who issued those commands (and
/// for whom), when, from which inputs, and what each decision read. Modules add domain facts to lines
/// through <see cref="ILineExplainer"/>s (e.g. the tax category, the dated rate and the base of a tax
/// line). The MCP <c>explain</c> tool, REST and the UI's explain panel all call this one service, so a
/// person and an agent see the same explanation.
/// <para>
/// Free text that may come from outside (an agent's reason, labels of emails and files) is left out
/// unless the request asks for it with <see cref="ExplainRequest.IncludeFreeText"/>: an agent must not
/// receive document text on the way to choosing its next command (design rule 7).
/// </para>
/// </summary>
public interface IExplainService
{
    /// <summary>
    /// Explains a number in the caller's tenant and company. Returns null when the target does not exist
    /// there (an unknown entry, line or document). A balance with no lines is explained as zero with no
    /// entries.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="request">What to explain.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ArgumentException">The request is malformed, e.g. a balance with neither account nor party.</exception>
    Task<Explanation?> ExplainAsync(CommandContext context, ExplainRequest request, CancellationToken cancellationToken = default);

    /// <summary>
    /// The balances of several parties in the caller's company (every account, primary ledger, debit positive), in one
    /// read where the kernel can; a party without lines has 0. The default explains each party's balance in turn.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="parties">The parties.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<PartyRef, decimal>> PartyBalancesAsync(CommandContext context, IReadOnlyCollection<PartyRef> parties, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(parties);
        var balances = new Dictionary<PartyRef, decimal>();
        foreach (var party in parties.Distinct())
        {
            var explanation = await ExplainAsync(context, new ExplainRequest(new BalanceTarget(Party: party), MaxEntries: 1) { NameAccounts = false }, cancellationToken).ConfigureAwait(false);
            balances[party] = explanation?.Amount ?? 0m;
        }

        return balances;
    }

    /// <summary>
    /// An account's balance in the caller's company split by stock reference (primary ledger, debit positive), with the part
    /// no stock reference carries apart (docs/specs/inventory.md, ADR 0032 item 3). The default reads the account's whole
    /// explanation; the kernel's service totals it in one read.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="account">The account number.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<StockBalances> StockBalancesAsync(CommandContext context, string account, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(account);
        var rows = new List<(string?, string?, decimal)>();
        long? next = null;
        while (true)
        {
            var page = await ExplainAsync(context, new ExplainRequest(new BalanceTarget(account), ExplainRequest.MaxEntriesLimit, next) { NameAccounts = false }, cancellationToken).ConfigureAwait(false);
            if (page is null)
            {
                break;
            }

            rows.AddRange(page.Entries.SelectMany(e => e.Lines.Select(l => (l.Line.Stock?.Item, l.Line.Stock?.Location, l.Line.Amount.Amount))));
            if (!page.Truncated || page.Entries.Count == 0)
            {
                break;
            }

            next = page.Entries[^1].Sequence;
        }

        return StockBalances.Of(account, rows);
    }

    /// <summary>
    /// The balances of several G/L accounts in the caller's company (primary ledger, debit positive), in one read where
    /// the kernel can (one grouped query on PostgreSQL): what the chart of accounts shows for a page of rows, the same
    /// figure as explaining each account's balance. An account without lines has 0.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="accounts">The account numbers.</param>
    /// <param name="asOf">The last posting date included, or null for every line.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<string, decimal>> AccountBalancesAsync(CommandContext context, IReadOnlyCollection<string> accounts, DateOnly? asOf = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var balances = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            var explanation = await ExplainAsync(context, new ExplainRequest(new BalanceTarget(account, To: asOf), MaxEntries: 1) { NameAccounts = false }, cancellationToken).ConfigureAwait(false);
            balances[account] = explanation?.Amount ?? 0m;
        }

        return balances;
    }

    /// <summary>
    /// For each G/L account in <paramref name="accounts"/>, the primary-ledger balance split into lines carrying a cost
    /// object (<see cref="AccountCostObjectBalance.Referenced"/>) and lines without one
    /// (<see cref="AccountCostObjectBalance.Unreferenced"/>), read from an O(1) balance source where the kernel keeps one
    /// (#538). An account without lines has zero for both.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="accounts">The account numbers.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyDictionary<string, AccountCostObjectBalance>> AccountCostObjectBalancesAsync(
        CommandContext context, IReadOnlyCollection<string> accounts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(accounts);
        var balances = new Dictionary<string, AccountCostObjectBalance>(StringComparer.Ordinal);
        foreach (var account in accounts.Distinct(StringComparer.Ordinal))
        {
            var total = (await ExplainAsync(context, new ExplainRequest(new BalanceTarget(account), MaxEntries: 1) { NameAccounts = false }, cancellationToken).ConfigureAwait(false))?.Amount ?? 0m;
            var unreferenced = (await ExplainAsync(context, new ExplainRequest(new BalanceTarget(account, WithoutCostObject: true), MaxEntries: 1) { NameAccounts = false }, cancellationToken).ConfigureAwait(false))?.Amount ?? 0m;
            balances[account] = new AccountCostObjectBalance(account, total - unreferenced, unreferenced);
        }

        return balances;
    }

    /// <summary>
    /// One page of the primary-ledger journal lines on a G/L account in the caller's company, newest posting first
    /// (entry sequence descending, then line index ascending): what an account's journal shows (spec chart-of-accounts
    /// A8). Lines of every posting date are listed. The default reads the account's whole explanation; the kernel's
    /// service reads one bounded page.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="account">The account number.</param>
    /// <param name="limit">The most lines; at least 1.</param>
    /// <param name="after">The last line of the previous page, or null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<IReadOnlyList<AccountLine>> AccountLinesAsync(CommandContext context, string account, int limit, AccountLineCursor? after = null, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(account);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var lines = new List<AccountLine>();
        long? next = null;
        while (true)
        {
            var page = await ExplainAsync(context, new ExplainRequest(new BalanceTarget(account), ExplainRequest.MaxEntriesLimit, next) { NameAccounts = false }, cancellationToken).ConfigureAwait(false);
            if (page is null)
            {
                break;
            }

            lines.AddRange(page.Entries.SelectMany(e => e.Lines.Select(l => AccountLine.Of(e.Sequence, e.PostingDate, e.DocumentNo, e.Description, l.Index, l.Line, l.Facts))));
            if (!page.Truncated || page.Entries.Count == 0)
            {
                break;
            }

            next = page.Entries[^1].Sequence;
        }

        return [.. lines
            .OrderByDescending(l => l.Sequence)
            .ThenBy(l => l.Index)
            .Where(l => after is null || after.Precedes(l))
            .Take(limit)];
    }

    /// <summary>
    /// The totals per account of the company's journal lines that match <paramref name="query"/> (spec
    /// docs/specs/slice-4/reporting.md): one grouped read where the kernel can. Accounts without a matching line are left
    /// out; ordinal account order. Reports total cells with it; the "as known at" axis is the commit time of the command
    /// that posted each entry, as explain shows it.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="query">The filters.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="NotSupportedException">This explain service has no journal read for reports.</exception>
    Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(CommandContext context, JournalLineQuery query, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This explain service does not read the journal for reports.");

    /// <summary>One page of the company's journal lines that match <paramref name="query"/>, in <paramref name="order"/>.</summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="query">The filters.</param>
    /// <param name="order">The order of the lines and of the cursor.</param>
    /// <param name="limit">The most lines; at least 1.</param>
    /// <param name="after">The last line of the previous page, or null for the first page.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="NotSupportedException">This explain service has no journal read for reports.</exception>
    Task<IReadOnlyList<JournalLineRow>> FindJournalLinesAsync(
        CommandContext context, JournalLineQuery query, JournalLineOrder order, int limit, JournalLineCursor? after = null, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This explain service does not read the journal for reports.");

    /// <summary>
    /// The highest journal entry sequence of the company whose command committed at or before <paramref name="knownAt"/>
    /// (or so far, when null); 0 when there is none: the journal position a report reflects.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="knownAt">The instant, or null for now.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="NotSupportedException">This explain service has no journal read for reports.</exception>
    Task<long> JournalPositionAsync(CommandContext context, DateTimeOffset? knownAt, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException("This explain service does not read the journal for reports.");

    /// <summary>
    /// Several journal reads of one report run that must see the same committed data; the kernel's service reads them
    /// in one snapshot where the store can (one REPEATABLE READ transaction on PostgreSQL). The default reads each in turn
    /// with <see cref="SummarizeJournalAsync"/>, <see cref="FindJournalLinesAsync"/> and <see cref="JournalPositionAsync"/>.
    /// </summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="batch">The reads.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<JournalReadResult> ReadJournalBatchAsync(CommandContext context, JournalReadBatch batch, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(batch);
        var totals = new List<IReadOnlyList<JournalAccountTotals>>();
        foreach (var query in batch.Totals)
        {
            totals.Add(await SummarizeJournalAsync(context, query, cancellationToken).ConfigureAwait(false));
        }

        var lines = batch.Lines is { } page
            ? await FindJournalLinesAsync(context, page.Query, page.Order, page.Limit, page.After, cancellationToken).ConfigureAwait(false)
            : [];
        var position = batch.Position ? await JournalPositionAsync(context, batch.PositionAt, cancellationToken).ConfigureAwait(false) : 0L;
        return new JournalReadResult(totals, lines, position);
    }
}

/// <summary>A journal line on one account, as the account's journal lists it.</summary>
/// <param name="Sequence">The entry's sequence.</param>
/// <param name="Index">The line's index within its entry, from 0.</param>
/// <param name="PostingDate">The entry's posting date.</param>
/// <param name="DocumentNo">The entry's document number, or null.</param>
/// <param name="Description">
/// The line's text, or the entry's when the line has none; a line with a party shows its party's name after it, read now
/// (ADR 0024, <see cref="JournalLineText"/>).
/// </param>
/// <param name="Amount">The amount in the accounting currency, debit positive.</param>
public sealed record AccountLine(long Sequence, int Index, DateOnly PostingDate, string? DocumentNo, string? Description, decimal Amount)
{
    /// <summary>
    /// The record of the document that posted the line's entry (docs/specs/general-journal-ui.md §4): the first event of
    /// the posting command on a stream whose category is a record type's, as the web app lands after a commit (ui-polish
    /// U50); null when the command named no record type (a revaluation) or the explain service does not resolve sources.
    /// </summary>
    public RecordLink? Source { get; init; }

    /// <summary>The account line of one line of a posted entry.</summary>
    /// <param name="sequence">The entry's sequence.</param>
    /// <param name="postingDate">The entry's posting date.</param>
    /// <param name="documentNo">The entry's document number.</param>
    /// <param name="entryDescription">The entry's text.</param>
    /// <param name="index">The line's index.</param>
    /// <param name="line">The line.</param>
    public static AccountLine Of(long sequence, DateOnly postingDate, string? documentNo, string? entryDescription, int index, JournalLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return new(sequence, index, postingDate, documentNo, line.Description ?? entryDescription, line.Amount.Amount);
    }

    /// <summary>The account line of one explained line: its party's name from <paramref name="facts"/> after its text (ADR 0024).</summary>
    /// <param name="sequence">The entry's sequence.</param>
    /// <param name="postingDate">The entry's posting date.</param>
    /// <param name="documentNo">The entry's document number.</param>
    /// <param name="entryDescription">The entry's text.</param>
    /// <param name="index">The line's index.</param>
    /// <param name="line">The line.</param>
    /// <param name="facts">The facts line explainers stated about it.</param>
    public static AccountLine Of(long sequence, DateOnly postingDate, string? documentNo, string? entryDescription, int index, JournalLine line, IEnumerable<ExplainFact> facts)
    {
        var plain = Of(sequence, postingDate, documentNo, entryDescription, index, line);
        return line.Party is null ? plain : plain with { Description = JournalLineText.Display(plain.Description, JournalLineText.PartyName(facts)) };
    }
}

/// <summary>A record by its type and id, as <c>/records/{Entity}/{Id}</c> opens it.</summary>
/// <param name="Entity">The record type's entity, e.g. <c>sales-invoice</c>.</param>
/// <param name="Id">The record's id: its stream key without the company prefix, unescaped, e.g. <c>SI-1</c>.</param>
public sealed record RecordLink(string Entity, string Id)
{
    /// <summary>
    /// The record a stream leads to: the record type registered for the stream's category, with the stream key as its id
    /// (the leading <c>{company}:</c> dropped and the rest unescaped once, so a document's id is its number), as the web
    /// app finds the record of an event (ui-polish U50).
    /// </summary>
    /// <param name="stream">The stream.</param>
    /// <param name="records">The registered record types.</param>
    /// <returns>The record, or null when no record type has the stream's category.</returns>
    public static RecordLink? Of(StreamId stream, IEnumerable<RecordReadDefinition> records)
    {
        ArgumentNullException.ThrowIfNull(records);
        var record = records.FirstOrDefault(r => string.Equals(r.Category, stream.Category, StringComparison.Ordinal));
        if (record is null)
        {
            return null;
        }

        var key = stream.Key;
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        var part = colon == 36 && colon < key.Length - 1 && Guid.TryParseExact(key[..colon], "D", out _) ? key[(colon + 1)..] : key;

        // Keys hold numbers escaped as URI data strings (a series prefix may have '/' or a space): the id is the number.
        return new RecordLink(record.Entity, Uri.UnescapeDataString(part));
    }
}

/// <summary>Where a page of <see cref="IExplainService.AccountLinesAsync"/> ended: the last line listed.</summary>
/// <param name="Sequence">Its entry's sequence.</param>
/// <param name="Index">Its index within the entry.</param>
public sealed record AccountLineCursor(long Sequence, int Index)
{
    /// <summary>True when <paramref name="line"/> comes after this cursor in newest-first order.</summary>
    /// <param name="line">A line.</param>
    public bool Precedes(AccountLine line)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Sequence < Sequence || (line.Sequence == Sequence && line.Index > Index);
    }
}

/// <summary>
/// The history of one record (a stream, e.g. a customer card): every change with the command that made
/// it, the actor and on-behalf-of user, the time, and the record's state before and after. The UI's
/// History tab and agents use it.
/// </summary>
public interface IRecordHistory
{
    /// <summary>Returns a record's changes, oldest first; no changes when the stream has no events.</summary>
    /// <param name="context">The caller's tenant, company and actor.</param>
    /// <param name="request">The record and options.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<RecordHistory> GetHistoryAsync(CommandContext context, HistoryRequest request, CancellationToken cancellationToken = default);
}

/// <summary>A record-history request.</summary>
/// <param name="Record">The record's stream.</param>
/// <param name="IncludeFreeText">
/// True to include the commands' reasons, which may contain text from outside (an agent's reason, a
/// document), and the reason and source labels an approval keeps of the plan it holds. Leave false for agents;
/// the UI's History tab sets it for people.
/// </param>
public sealed record HistoryRequest(StreamId Record, bool IncludeFreeText = false);

/// <summary>What explain starts from. Serialized with a <c>kind</c> discriminator.</summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "kind")]
[JsonDerivedType(typeof(BalanceTarget), "balance")]
[JsonDerivedType(typeof(EntryTarget), "entry")]
[JsonDerivedType(typeof(JournalLineTarget), "line")]
[JsonDerivedType(typeof(DocumentTarget), "document")]
public abstract record ExplainTarget;

/// <summary>
/// A balance: the sum of the journal lines on an account, of a party, or of a party on an account,
/// optionally within posting dates. E.g. the receivables balance of customer C is
/// <c>new BalanceTarget("1200", new PartyRef("customer", "C"))</c>.
/// </summary>
/// <param name="Account">The account, or null for every account (then <paramref name="Party"/> is required).</param>
/// <param name="Party">The party, or null for every party (then <paramref name="Account"/> is required).</param>
/// <param name="From">The first posting date included, or null for no lower bound.</param>
/// <param name="To">The last posting date included (the "as of" date), or null for no upper bound.</param>
/// <param name="Stock">The stock reference (item and location), or null for every line; with it, only the lines that carry it count.</param>
/// <param name="CostObject">
/// The cost object (e.g. a production order's reference), or null for every line; with it, only the lines that carry it
/// count, and the kernel reads that object's lines only (ADR 0039).
/// </param>
/// <param name="CommandId">
/// The command, or null for every entry; with it, only the entries that command posted count, read through the journal's
/// command index (erratum E86, ADR 0039): e.g. what one command posted to an account.
/// </param>
/// <param name="ClosingEntries">Which entries count by their closing mark (docs/specs/year-end-close.md); every entry by default.</param>
/// <param name="WithoutCostObject">When true, only lines with no cost object count (#538; cannot be combined with <paramref name="CostObject"/>).</param>
public sealed record BalanceTarget(
    string? Account = null, PartyRef? Party = null, DateOnly? From = null, DateOnly? To = null, StockRef? Stock = null, CostObjectRef? CostObject = null, Guid? CommandId = null,
    ClosingEntries ClosingEntries = ClosingEntries.Include,
    bool WithoutCostObject = false)
    : ExplainTarget;

/// <summary>
/// An account's primary-ledger balance split into lines with a cost object and lines without one (#538), from an O(1)
/// balance source rather than a journal scan.
/// </summary>
/// <param name="Account">The account number.</param>
/// <param name="Referenced">The sum of primary-ledger lines on the account that carry a cost object.</param>
/// <param name="Unreferenced">The sum of primary-ledger lines on the account that carry no cost object.</param>
public sealed record AccountCostObjectBalance(string Account, decimal Referenced, decimal Unreferenced)
{
    /// <summary>The account's total primary-ledger balance (<see cref="Referenced"/> + <see cref="Unreferenced"/>).</summary>
    public decimal Total => Referenced + Unreferenced;
}

/// <summary>
/// An account's balance split by stock reference (docs/specs/inventory.md, ADR 0032 item 3): what an inventory account holds
/// per item and location, and the part no stock reference carries (a legacy balance from journals).
/// </summary>
/// <param name="Account">The account.</param>
/// <param name="ByStock">The balance per stock reference, item then location in ordinal order; references that net to zero are kept.</param>
/// <param name="Unreferenced">The balance of the account's lines without a stock reference.</param>
public sealed record StockBalances(string Account, IReadOnlyList<StockBalance> ByStock, decimal Unreferenced)
{
    /// <summary>Totals rows of (item, location, amount), where a null item is a line without a stock reference.</summary>
    /// <param name="account">The account.</param>
    /// <param name="rows">The rows; several rows of one reference add up.</param>
    public static StockBalances Of(string account, IEnumerable<(string? Item, string? Location, decimal Amount)> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var unreferenced = 0m;
        var byStock = new Dictionary<StockRef, decimal>();
        foreach (var (item, location, amount) in rows)
        {
            if (item is null || location is null)
            {
                unreferenced += amount;
            }
            else
            {
                var stock = new StockRef(item, location);
                byStock[stock] = byStock.GetValueOrDefault(stock) + amount;
            }
        }

        return new StockBalances(
            account,
            [.. byStock
                .OrderBy(b => b.Key.Item, StringComparer.Ordinal)
                .ThenBy(b => b.Key.Location, StringComparer.Ordinal)
                .Select(b => new StockBalance(b.Key, b.Value))],
            unreferenced);
    }
}

/// <summary>The balance of one stock reference on an account.</summary>
/// <param name="Stock">The item and location.</param>
/// <param name="Amount">The sum of the account's lines with it; debit positive.</param>
public sealed record StockBalance(StockRef Stock, decimal Amount);

/// <summary>One journal entry, by its sequence.</summary>
/// <param name="Sequence">The entry's <see cref="PostedEntry.Sequence"/>.</param>
public sealed record EntryTarget(long Sequence) : ExplainTarget;

/// <summary>One line of a journal entry.</summary>
/// <param name="Sequence">The entry's <see cref="PostedEntry.Sequence"/>.</param>
/// <param name="Line">The line's index within the entry, from 0.</param>
public sealed record JournalLineTarget(long Sequence, int Line) : ExplainTarget;

/// <summary>Every journal entry with a document number, e.g. an invoice and the entries posted for it.</summary>
/// <param name="DocumentNo">The document number, e.g. <c>SI-1</c>.</param>
public sealed record DocumentTarget(string DocumentNo) : ExplainTarget;

/// <summary>An explain request.</summary>
/// <param name="Target">What to explain.</param>
/// <param name="MaxEntries">The most entries to return in detail (1 to 1000); the amount and count always cover every entry.</param>
/// <param name="After">
/// For paging: list only entries with a sequence after this one (pass the last listed sequence of the
/// previous page). Null starts at the first entry. Every page carries the totals as of its own read,
/// so they change between pages only if entries matching the target were committed in between.
/// </param>
/// <param name="IncludeFreeText">
/// True to include free text that may come from outside: command reasons and the labels of source
/// references. Leave false for agents; the UI sets it for people.
/// </param>
public sealed record ExplainRequest(ExplainTarget Target, int MaxEntries = 200, long? After = null, bool IncludeFreeText = false)
{
    /// <summary>The largest <see cref="MaxEntries"/> allowed.</summary>
    public const int MaxEntriesLimit = 1000;

    /// <summary>
    /// False when the caller wants only the amount or the lines' numbers (a balance for a list or record): the
    /// service then skips reading account names (ADR 0013). Not part of the wire request; REST and MCP always name.
    /// </summary>
    [JsonIgnore]
    public bool NameAccounts { get; init; } = true;
}

/// <summary>
/// The explanation of a number: the amount, and the entries behind it with their lines, commands,
/// actors and evidence.
/// </summary>
/// <param name="Target">What was explained.</param>
/// <param name="Amount">The number explained: the sum of the explained lines over every matching entry (every page), in the accounting currency (debit positive). Only lines of the primary ledger count, except for a line target, whose amount is that line's.</param>
/// <param name="Currency">The accounting currency code, or null when no line matched.</param>
/// <param name="EntryCount">How many entries match, over every page.</param>
/// <param name="Truncated">True when more matching entries follow the last one listed; ask for the next page with <see cref="ExplainRequest.After"/>.</param>
/// <param name="Entries">The entries of this page, in journal order, each with only the lines that make up the number.</param>
public sealed record Explanation(
    ExplainTarget Target,
    decimal Amount,
    string? Currency,
    int EntryCount,
    bool Truncated,
    IReadOnlyList<ExplainedEntry> Entries);

/// <summary>A journal entry in an explanation.</summary>
/// <param name="Sequence">The entry's sequence.</param>
/// <param name="PostingDate">Its posting date.</param>
/// <param name="DocumentNo">Its source document's number, e.g. <c>SI-1</c>, or null.</param>
/// <param name="Description">Its text, or null.</param>
/// <param name="Amount">The sum of <see cref="Lines"/>.</param>
/// <param name="Lines">The entry's lines that make up the explained number (every primary-ledger line for an entry or document target; the one line for a line target).</param>
/// <param name="Command">The command that posted it, with actor, time and evidence.</param>
/// <param name="Closing">Whether the entry is a closing entry (<see cref="JournalEntry.Closing"/>; docs/specs/year-end-close.md YE84, erratum YEE6).</param>
/// <param name="Kind">The entry's kind (<see cref="JournalEntry.Kind"/>, ADR 0044), or null.</param>
public sealed record ExplainedEntry(
    long Sequence,
    DateOnly PostingDate,
    string? DocumentNo,
    string? Description,
    decimal Amount,
    IReadOnlyList<ExplainedLine> Lines,
    CommandTrace Command,
    bool Closing = false,
    string? Kind = null);

/// <summary>A journal line in an explanation, with the facts modules contributed about it.</summary>
/// <param name="Index">The line's index within its entry, from 0.</param>
/// <param name="Line">The line.</param>
/// <param name="Facts">Facts from <see cref="ILineExplainer"/>s, in module registration order; empty when none apply.</param>
/// <param name="AccountName">
/// The account's name as the account stood when the entry was posted (ADR 0013), or null when no installed module
/// names accounts or the account has no record. The ledger keeps the number only; the name is read beside it.
/// </param>
/// <param name="Closing">True when the line's entry is a closing entry (docs/specs/year-end-close.md).</param>
public sealed record ExplainedLine(int Index, JournalLine Line, IReadOnlyList<ExplainFact> Facts, string? AccountName = null, bool Closing = false);

/// <summary>
/// How a journal line's text is shown to people (ADR 0024, amending ADR 0009 item 4). The ledger stores a party line's
/// text without the party's name (e.g. <c>SI-1</c>) and names the party by its <see cref="PartyRef"/> only. The
/// surfaces that show journal lines to people (command and simulate results, explain, an account's lines) show
/// <c>{stored text} {party name}</c>, the name read at read time from the fact the modules' line explainers state about
/// the line (<see cref="PartyNameFact"/>) out of the posting command's events as they read now: after an erasure that
/// is the placeholder, never the plaintext. Display only: the name is never written into an entry, event or audit record.
/// </summary>
public static class JournalLineText
{
    /// <summary>The code of the fact that names a line's party (<c>party.name</c>), as line explainers state it.</summary>
    public const string PartyNameFact = "party.name";

    /// <summary>The party's name among a line's facts, or null when no fact names it.</summary>
    /// <param name="facts">The line's facts.</param>
    public static string? PartyName(IEnumerable<ExplainFact> facts)
    {
        ArgumentNullException.ThrowIfNull(facts);
        return facts.FirstOrDefault(f => string.Equals(f.Code, PartyNameFact, StringComparison.Ordinal))?.Value;
    }

    /// <summary>The text a line is shown with: its stored text, then its party's name from <paramref name="facts"/> when it has a party.</summary>
    /// <param name="line">The line.</param>
    /// <param name="facts">The facts stated about it.</param>
    public static string? Display(JournalLine line, IEnumerable<ExplainFact> facts)
    {
        ArgumentNullException.ThrowIfNull(line);
        return line.Party is null ? line.Description : Display(line.Description, PartyName(facts));
    }

    /// <summary>The stored text followed by the party's name; either alone when the other is missing.</summary>
    /// <param name="text">The stored line text, or null.</param>
    /// <param name="partyName">The party's name as read now, or null.</param>
    public static string? Display(string? text, string? partyName) =>
        string.IsNullOrEmpty(partyName) ? text
        : string.IsNullOrEmpty(text) ? partyName
        : $"{text} {partyName}";
}

/// <summary>The command behind an entry, from its audit record.</summary>
/// <param name="CommandId">The command's id.</param>
/// <param name="CommandName">Its contract name.</param>
/// <param name="PlanId">The plan it committed in.</param>
/// <param name="Actor">Who issued it.</param>
/// <param name="OnBehalfOf">For whom, or null.</param>
/// <param name="CommittedAt">When it committed (UTC).</param>
/// <param name="Reason">The reason given with it; null when none was given or free text was not requested.</param>
/// <param name="Sources">The inputs it came from (evidence), from its provenance; labels are null unless free text was requested.</param>
/// <param name="PolicyDecisions">The policy decisions recorded with it.</param>
/// <param name="Reads">What its decision read.</param>
/// <param name="Events">The events it appended, in order.</param>
public sealed record CommandTrace(
    Guid CommandId,
    string CommandName,
    Guid PlanId,
    Actor Actor,
    Actor? OnBehalfOf,
    DateTimeOffset CommittedAt,
    string? Reason,
    IReadOnlyList<SourceReference> Sources,
    IReadOnlyList<PolicyDecisionRecord> PolicyDecisions,
    IReadOnlyList<AuditRead> Reads,
    IReadOnlyList<EventRef> Events)
{
    /// <summary>The warnings the command was accepted with, from its audit record (spec docs/specs/command-warnings.md decision 8).</summary>
    public IReadOnlyList<TypedError> Warnings { get; init; } = [];
}

/// <summary>A reference to a committed event.</summary>
/// <param name="Stream">Its stream.</param>
/// <param name="Version">Its version in the stream.</param>
/// <param name="ContractName">Its contract name.</param>
public sealed record EventRef(StreamId Stream, long Version, string ContractName);

/// <summary>
/// A fact a module states about a journal line, e.g. <c>tax.category = STANDARD</c>,
/// <c>tax.rate = 24</c> from the rate table valid from a date, <c>tax.base = 350.00</c>.
/// </summary>
/// <param name="Code">Stable code, lowercase dotted, owned by the module, e.g. <c>tax.rate</c>.</param>
/// <param name="Label">Display label in English.</param>
/// <param name="Value">The value as invariant-culture text.</param>
/// <param name="Source">The record the value comes from (e.g. the rate table's stream), or null.</param>
public sealed record ExplainFact(string Code, string Label, string Value, StreamId? Source = null);

/// <summary>
/// Adds facts about journal lines a module posted, e.g. the tax engine explaining a tax line by its
/// category, the dated rate it used and the base. Registered with
/// <see cref="IModuleBuilder.Explain(ILineExplainer)"/>. Pure: it sees the entry, the audit record of
/// the command that posted it and that command's events, and returns facts; no I/O. Every registered
/// explainer is asked about every explained line and returns nothing for lines it does not know.
/// <para>
/// Explainers also run on steps that are not committed yet (simulate, and the result of an execution), to name a line's
/// party in command results (<see cref="JournalLineText"/>, ADR 0024). There the context is temporary: the entry's
/// <see cref="PostedEntry.Sequence"/> is 0, the audit record's <see cref="AuditRecord.CommittedAt"/> is <c>default</c>,
/// its <see cref="AuditRecord.Provenance"/> is <see cref="Provenance.None"/> with no reads or policy decisions, and the
/// events' versions, positions and commit times are placeholders. So an explainer must not derive
/// <see cref="JournalLineText.PartyNameFact"/> from those fields: only from the company, the command, the entry, the
/// line and the events' contents. A failure there leaves the line with its stored text instead of failing the result.
/// </para>
/// </summary>
public interface ILineExplainer
{
    /// <summary>Returns facts about the line, or nothing.</summary>
    /// <param name="context">The line and what is known about how it was posted.</param>
    IEnumerable<ExplainFact> Explain(LineExplainContext context);
}

/// <summary>What an <see cref="ILineExplainer"/> gets.</summary>
/// <param name="Entry">The posted entry.</param>
/// <param name="LineIndex">The line's index within the entry.</param>
/// <param name="Audit">The audit record of the command that posted the entry (command payload, reads, numbers).</param>
/// <param name="Events">The events that command appended, in order.</param>
public sealed record LineExplainContext(PostedEntry Entry, int LineIndex, AuditRecord Audit, IReadOnlyList<RecordedEvent> Events)
{
    /// <summary>The line being explained.</summary>
    public JournalLine Line => Entry.Entry.Lines[LineIndex];

    /// <summary>
    /// Describes a provider slot as the installed catalog knows it, e.g. the titles of a decision rule's providers, so a
    /// fact can name the provider that answered a rule by its title (docs/specs/reservation-due-date-numbering-rules.md
    /// Model §2); null when the explain runs without a catalog. Pure: reads no state.
    /// </summary>
    public Func<string, SlotDescription?>? DescribeSlot { get; init; }

    /// <summary>
    /// The English title of <paramref name="provider"/> of the rule <paramref name="slot"/>, or the raw name when the
    /// provider is not installed or the explain runs without a catalog.
    /// </summary>
    /// <param name="slot">The rule's slot name.</param>
    /// <param name="provider">The provider's name.</param>
    public string RuleProviderTitle(string slot, string provider) =>
        DescribeSlot?.Invoke(slot)?.RuleProviderTitles?.GetValueOrDefault(provider)?.GetValueOrDefault("en") ?? provider;
}

/// <summary>A record's history.</summary>
/// <param name="Record">The record's stream.</param>
/// <param name="Version">The record's current version (0 when it has no events).</param>
/// <param name="Changes">The changes, oldest first.</param>
public sealed record RecordHistory(StreamId Record, long Version, IReadOnlyList<RecordChange> Changes);

/// <summary>
/// One change of a record: the events one command appended to the record's stream, with the state
/// before and after. Data given without a command (a migration seed) has an empty command id and no
/// command name or actor.
/// </summary>
/// <param name="FromVersion">The version before the change (0 for the creation).</param>
/// <param name="ToVersion">The version after the change.</param>
/// <param name="CommandId">The command that made the change; <see cref="Guid.Empty"/> when none.</param>
/// <param name="CommandName">Its contract name, or null when there is no command.</param>
/// <param name="Actor">Who issued it, or null when there is no command.</param>
/// <param name="OnBehalfOf">For whom, or null.</param>
/// <param name="Reason">The reason given with the command; null when none was given or free text was not requested.</param>
/// <param name="At">When it committed (UTC).</param>
/// <param name="Events">The contract names of the events appended, in order.</param>
/// <param name="Before">The state before (null for the creation), as folded by the record's projection.</param>
/// <param name="After">The state after.</param>
/// <param name="Fields">The fields that differ between <paramref name="Before"/> and <paramref name="After"/>, in property order.</param>
public sealed record RecordChange(
    long FromVersion,
    long ToVersion,
    Guid CommandId,
    string? CommandName,
    Actor? Actor,
    Actor? OnBehalfOf,
    string? Reason,
    DateTimeOffset At,
    IReadOnlyList<string> Events,
    object? Before,
    object? After,
    IReadOnlyList<FieldChange> Fields)
{
    /// <summary>
    /// The warnings the change's command was accepted with, from its audit record; empty for data given without a command
    /// (spec docs/specs/command-warnings.md decision 8).
    /// </summary>
    public IReadOnlyList<TypedError> Warnings { get; init; } = [];
}

/// <summary>
/// One field that changed. Field names are the JSON (camelCase) property paths of the state, e.g.
/// <c>name</c> or <c>address.city</c>; nested objects are followed, an array is compared as one value.
/// Values are canonical JSON text (a string value without quotes, decimals without trailing zeros), null
/// when the field was absent or null.
/// </summary>
/// <param name="Field">The field path.</param>
/// <param name="Before">The value before, or null.</param>
/// <param name="After">The value after, or null.</param>
public sealed record FieldChange(string Field, string? Before, string? After);
