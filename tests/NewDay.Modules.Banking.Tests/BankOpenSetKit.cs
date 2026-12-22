using System.Globalization;
using NewDay.Kernel;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// #773 helpers for the bank close warning's open set: the warning exactly as BW70 gives it today (text, args,
/// suggestion), the full-scan oracle (a fold over every logged event), the open-set rows (<see cref="BankOpenEntries"/>),
/// what a close read and its footprint as the kernel counts it (period-close decision 17).
/// </summary>
public static class BankOpenSetKit
{
    /// <summary>The suggestion's reason BW70 gives today.</summary>
    public const string NotClearedReason = "Match each entry to its payment, or post it to an account.";

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The <c>bank-entry.not-cleared</c> warning for one bank account, word for word as the close gives it before #773.</summary>
    public static TypedError Warning(string bankAccount, int count, DateOnly firstDate) =>
        new(
            BankErrors.EntryNotCleared,
            string.Create(CultureInfo.InvariantCulture, $"Bank account {bankAccount} has {count} entries in the period that are neither matched nor posted, the first on {Day(firstDate)}."),
            "start",
            "bank-entries-cleared",
            new SuggestedCommand("bank-entry.post-to-account", NotClearedReason),
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["bankAccount"] = bankAccount,
                ["count"] = count.ToString(CultureInfo.InvariantCulture),
                ["firstDate"] = Day(firstDate),
            });

    /// <summary>An entry as the oracle knows it: from its import, with the status every later event of its stream gave it.</summary>
    public sealed record OracleEntry(Guid EntryId, string BankAccount, DateOnly BookingDate, BankEntryStatus Status);

    /// <summary>
    /// The full scan, as a fold over every logged event (independent of the module's folds): an import opens an entry
    /// (a duplicate stays duplicate), a match, a posting and a void take it out, an unmatch and a posting's reversal open
    /// it again; a rejected proposal or an outside proposal change nothing the warning reads.
    /// </summary>
    public static IReadOnlyDictionary<Guid, OracleEntry> Fold(IEnumerable<RecordedEvent> log)
    {
        var entries = new Dictionary<Guid, OracleEntry>();
        void Set(Guid id, BankEntryStatus status) => entries[id] = entries[id] with { Status = status };
        foreach (var recorded in log)
        {
            switch (recorded.Event)
            {
                case BankEntryImported e:
                    entries[e.EntryId] = new OracleEntry(e.EntryId, e.BankAccount, e.BookingDate, e.DuplicateOf is null ? BankEntryStatus.Open : BankEntryStatus.Duplicate);
                    break;
                case BankEntryMatched e:
                    Set(e.EntryId, BankEntryStatus.Matched);
                    break;
                case BankEntryUnmatched e:
                    Set(e.EntryId, BankEntryStatus.Open);
                    break;
                case BankEntryVoided e:
                    Set(e.EntryId, BankEntryStatus.Void);
                    break;
                case BankEntryPostedToAccount e:
                    Set(e.EntryId, BankEntryStatus.Posted);
                    break;
                case BankEntryPostingReversed e:
                    Set(e.EntryId, BankEntryStatus.Open);
                    break;
            }
        }

        return entries;
    }

    /// <summary>The warnings the full scan gives for [start, end]: one per bank account with open entries booked in it, in bank account order.</summary>
    public static TypedError[] Expected(IEnumerable<OracleEntry> entries, DateOnly start, DateOnly end) =>
        [.. entries
            .Where(e => e.Status == BankEntryStatus.Open && e.BookingDate >= start && e.BookingDate <= end)
            .GroupBy(e => e.BankAccount, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => Warning(g.Key, g.Count(), g.Min(e => e.BookingDate)))];

    /// <summary>The bank warnings the close slot gives for [start, end] over committed state, in the kernel's order (code, then subject).</summary>
    public static async Task<TypedError[]> SlotAsync(ICommittedReads kernel, CommandContext context, DateOnly start, DateOnly end)
    {
        var blockers = await kernel.ReadCommittedAsync(context, r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(context.Company, start, end)), Ct);
        var bank = blockers.Where(b => b.Error.Code == BankErrors.EntryNotCleared).OrderBy(b => b.Subject, StringComparer.Ordinal).ToArray();
        Assert.All(bank, b => Assert.Equal((CloseBlockerSeverity.Warning, b.Error.Args!["bankAccount"]), (b.Severity, b.Subject)));
        return [.. bank.Select(b => b.Error)];
    }

    /// <summary>The bank warnings a close recorded (null when it recorded none), from its <see cref="PeriodClosed"/>.</summary>
    public static TypedError[]? ClosedWarnings(ExecutionResult result)
    {
        var closed = Assert.Single(result.Events.Select(e => e.Event).OfType<PeriodClosed>());
        return closed.Warnings is null ? null : [.. closed.Warnings.Where(w => w.Code == BankErrors.EntryNotCleared)];
    }

    /// <summary>The distinct streams the plan's steps read.</summary>
    public static HashSet<StreamId> Reads(ExecutionResult result) => [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.Stream)];

    /// <summary>
    /// The distinct names a result's steps touched as the kernel counts them for the footprint limit (period-close
    /// decision 17, as <c>PlanFootprintScenarios.Names</c>): streams read, appended to and saved, plus the company's
    /// period calendar when a step posted.
    /// </summary>
    public static HashSet<StreamId> Names(ExecutionResult result, CompanyId company)
    {
        var names = new HashSet<StreamId>();
        foreach (var step in result.Steps)
        {
            names.UnionWith(step.Reads.Select(r => r.Stream));
            names.UnionWith(step.Events.Select(e => e.Stream));
            names.UnionWith(step.Records.Select(r => r.Record));
            if (step.JournalEntries.Count > 0)
            {
                names.Add(Periods.Calendar(company));
            }
        }

        return names;
    }

    /// <summary>Fails when the result read the stream of any of these entries.</summary>
    public static void AssertNotRead(ExecutionResult result, IEnumerable<Guid> entries, string why)
    {
        var reads = Reads(result);
        var read = entries.Where(id => reads.Contains(BankStreams.Entry(Company, id))).ToArray();
        Assert.True(read.Length == 0, $"The close read {read.Length} bank entries that are {why} (#773: it reads the open set, not every entry of the period): {string.Join(", ", read.Take(5))}");
    }

    /// <summary>The open-set rows (key, version, state) in key order, as text: for comparing a kernel with its rebuild or replay.</summary>
    public static string Rows(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .Where(s => s.Key.Category == BankOpenEntries.Category)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Key = s.Key.ToString(), s.Value.Version, s.Value.State })
        .ToArray());

    /// <summary>
    /// (key, version) of every open-set row: what must not move when no entry enters or leaves the set. The key comes from
    /// the entry's stream and the event (ADR 0017), and an event that cannot move an entry gives none. The one exception is
    /// the void of a duplicate entry: the event does not say the entry was never open, so it keys the row without changing it.
    /// </summary>
    public static string RowVersions(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) => Json(streams
        .Where(s => s.Key.Category == BankOpenEntries.Category)
        .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
        .Select(s => new { Key = s.Key.ToString(), s.Value.Version })
        .ToArray());

    /// <summary>
    /// What the open-set row holds (#867): how many open entries each bank account has on each booking date, sorted; fails
    /// when a bank account and date are held twice, or with a count below one (a count never goes negative, and a date
    /// without open entries leaves the row).
    /// </summary>
    public static (string BankAccount, DateOnly BookingDate, int Count)[] OpenSet(IReadOnlyDictionary<StreamId, StreamSnapshot> streams)
    {
        var held = streams
            .Where(s => s.Key.Category == BankOpenEntries.Category && s.Value.State is not null)
            .SelectMany(s => Assert.IsType<BankOpenCountsRow>(s.Value.State).Counts)
            .Select(c => (c.BankAccount, c.BookingDate, c.Count))
            .ToArray();
        var twice = held.GroupBy(c => (c.BankAccount, c.BookingDate)).Where(g => g.Count() > 1).Select(g => g.Key).ToArray();
        Assert.True(twice.Length == 0, $"A bank account and booking date are held more than once: {string.Join(", ", twice)}");
        var belowOne = held.Where(c => c.Count < 1).ToArray();
        Assert.True(belowOne.Length == 0, $"The open-set row holds counts below one: {string.Join(", ", belowOne)}");
        return Sorted(held);
    }

    /// <summary>The oracle's open entries, counted in the same shape as <see cref="OpenSet"/>.</summary>
    public static (string BankAccount, DateOnly BookingDate, int Count)[] OpenOf(IEnumerable<OracleEntry> entries) =>
        Sorted(entries
            .Where(e => e.Status == BankEntryStatus.Open)
            .GroupBy(e => (e.BankAccount, e.BookingDate))
            .Select(g => (g.Key.BankAccount, g.Key.BookingDate, g.Count())));

    private static (string BankAccount, DateOnly BookingDate, int Count)[] Sorted(IEnumerable<(string BankAccount, DateOnly BookingDate, int Count)> counts) =>
        [.. counts.OrderBy(c => c.BankAccount, StringComparer.Ordinal).ThenBy(c => c.BookingDate)];

    /// <summary>A statement of <paramref name="bankAccount"/> over 1 Oct - 31 Dec whose closing balance is opening + lines.</summary>
    public static ImportBankStatement QuarterStatement(string bankAccount, string iban, string statementId, decimal opening, params BankStatementLine[] lines) =>
        new(Id(), bankAccount, iban, statementId, new DateOnly(2026, 10, 1), new DateOnly(2026, 12, 31), Eur, opening, opening + lines.Sum(l => l.Amount), lines);

    /// <summary><paramref name="count"/> debit lines of 1.00, booked on 2 Nov to 29 Nov in turn, each with its own bank reference.</summary>
    public static BankStatementLine[] Fees(string prefix, int count) =>
        [.. Enumerable.Range(1, count).Select(i => Debit(1.00m, bankRef: string.Create(CultureInfo.InvariantCulture, $"{prefix}-{i}"), date: new DateOnly(2026, 11, 2 + (i % 28))))];
}
