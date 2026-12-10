using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>The uncleared entries (unmatched or proposed) of one company bank account.</summary>
/// <param name="BankAccount">The bank account's code.</param>
/// <param name="Count">How many of its entries are open now (unmatched or proposed).</param>
/// <param name="Proposed">How many of those have a standing proposal (the bank proposal list's rows); the rest are unmatched.</param>
public sealed record BankUnclearedCount(string BankAccount, int Count, int Proposed);

/// <summary>The open entries of a company, as the bank lists divide them.</summary>
/// <param name="Unmatched">The entries <c>bank-entry.list?status=unmatched</c> lists.</param>
/// <param name="Proposed">The entries <c>bank-proposal.list</c> lists.</param>
public sealed record BankOpenEntryCounts(int Unmatched, int Proposed);

/// <summary>
/// The uncleared entries of a company's bank accounts (synchronous projection <see cref="BankAccountFigures.UnclearedCategory"/>,
/// one row per company): kept in the commit of every change to an entry, so the home page's money card counts them
/// without reading the entries (spec docs/specs/home-key-figures.md, "Read cost").
/// </summary>
/// <param name="Accounts">Per bank account with open entries, by code (ordinal).</param>
public sealed record BankUnclearedState(IReadOnlyList<BankUnclearedCount> Accounts);

/// <summary>
/// What the home page's key figures read of the bank (spec docs/specs/home-key-figures.md): a bank account's uncleared
/// entries and its latest statement on or before a day, each a bounded read. Pure folds; the reads only read.
/// </summary>
public static class BankAccountFigures
{
    /// <summary>The projection's category: one row per company, <c>bank.account-uncleared/{company}</c>.</summary>
    public const string UnclearedCategory = "bank.account-uncleared";

    /// <summary>The events that change an entry.</summary>
    internal static IReadOnlyCollection<Type> EntryEvents { get; } =
    [
        typeof(BankEntryImported), typeof(BankEntryMatched), typeof(BankEntryUnmatched), typeof(BankEntryVoided),
        typeof(BankEntryPostedToAccount), typeof(BankEntryPostingReversed), typeof(BankEntryProposalRejected), typeof(BankEntryProposed),
    ];

    /// <summary>The row of a company.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Uncleared(CompanyId company) => StreamId.For(UnclearedCategory, company.Value.ToString("D"));

    /// <summary>The row key: the company part of the entry's stream key; null for an event on another category.</summary>
    internal static string? UnclearedKey(StreamId stream, Event e) =>
        stream.Category == BankStreams.EntryCategory ? BankStreams.CompanyOf(stream) : null;

    /// <summary>The fold: takes the entry out as it was before the event and puts it in as it is after.</summary>
    internal static BankUnclearedState? Uncleared(BankUnclearedState? row, SyncFoldInput input)
    {
        var before = input.Before as BankEntryState;
        var after = input.After as BankEntryState;
        if (before is null && after is null)
        {
            return row;
        }

        var counts = (row?.Accounts ?? []).ToDictionary(a => a.BankAccount, a => (a.Count, a.Proposed), StringComparer.Ordinal);
        Add(counts, before, -1);
        Add(counts, after, 1);
        return new BankUnclearedState([.. counts
            .Where(c => c.Value.Count != 0 || c.Value.Proposed != 0)
            .OrderBy(c => c.Key, StringComparer.Ordinal)
            .Select(c => new BankUnclearedCount(c.Key, c.Value.Count, c.Value.Proposed))]);
    }

    private static void Add(Dictionary<string, (int Count, int Proposed)> counts, BankEntryState? entry, int sign)
    {
        if (entry is { Status: BankEntryStatus.Open })
        {
            var (count, proposed) = counts.GetValueOrDefault(entry.Entry.BankAccount);
            counts[entry.Entry.BankAccount] = (count + sign, proposed + (BankReads.HasProposal(entry) ? sign : 0));
        }
    }

    /// <summary>The uncleared entries of each of the company's bank accounts now, by code; an account without any is left out.</summary>
    /// <param name="scope">The company's read scope.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<IReadOnlyDictionary<string, int>> UnclearedAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var row = (await scope.State.GetStateAsync(scope.Tenant, Uncleared(scope.Company), cancellationToken).ConfigureAwait(false))?.State as BankUnclearedState;
        return (row?.Accounts ?? []).ToDictionary(a => a.BankAccount, a => a.Count, StringComparer.Ordinal);
    }

    /// <summary>
    /// The company's open entries now, unmatched and proposed, from the same one row (the home page's work counts, spec
    /// home-key-figures "Work waiting"): the counts the two lists would page through, read without reading the entries.
    /// </summary>
    /// <param name="scope">The company's read scope.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<BankOpenEntryCounts> OpenEntriesAsync(ReadScope scope, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var row = (await scope.State.GetStateAsync(scope.Tenant, Uncleared(scope.Company), cancellationToken).ConfigureAwait(false))?.State as BankUnclearedState;
        var accounts = row?.Accounts ?? [];
        var proposed = accounts.Sum(a => a.Proposed);
        return new BankOpenEntryCounts(accounts.Sum(a => a.Count) - proposed, proposed);
    }

    /// <summary>
    /// The bank account's latest statement that is not void and ends on or before <paramref name="asOf"/>: by end date,
    /// then the one imported last (as the bank account list picks it, spec bank-web BW46); null when none. Reads the
    /// account's imported statements from that day down, at most a page.
    /// </summary>
    /// <param name="scope">The company's read scope.</param>
    /// <param name="bankAccount">The bank account's code.</param>
    /// <param name="asOf">The day.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    public static async Task<BankStatementImported?> LatestStatementAsync(ReadScope scope, string bankAccount, DateOnly asOf, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(bankAccount);

        // Sort keys are "{toDate}{separator}{id}", so every key of a day on or before asOf sorts below the next day alone.
        var partition = ListKeys.Filter(ListKeys.Filter(ListKeys.Company(scope.Company), "bankAccount", bankAccount), "status", BankReads.StatementImported);
        var below = asOf == DateOnly.MaxValue ? null : new ListIndexCursor(ListKeys.Date(asOf.AddDays(1)), string.Empty);
        var latest = await scope.State.ListIndexAsync(
            scope.Tenant,
            new ListIndexRead(BankReads.StatementIndex, partition, 20) { Descending = true, After = below },
            cancellationToken).ConfigureAwait(false);
        if (latest.Count == 0)
        {
            return null;
        }

        var newest = ((BankStatementState)latest[0].Row.State).Statement;
        var sameDay = latest.Select(r => ((BankStatementState)r.Row.State).Statement).Where(s => s.ToDate == newest.ToDate).ToArray();
        return sameDay.Length == 1 ? sameDay[0] : await BankReads.LastImportedAsync(scope, bankAccount, sameDay, cancellationToken).ConfigureAwait(false);
    }
}
