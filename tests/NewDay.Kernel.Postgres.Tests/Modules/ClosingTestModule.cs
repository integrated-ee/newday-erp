namespace NewDay.Kernel.Postgres.Tests;

// The test module of docs/specs/year-end-close.md section 8 (#71, increment A): increment A has no year-end command, so
// this module registers test.close as a closing command (IModuleBuilder.ClosingEntries) and posts exactly the lines it
// is given with the closing mark. test.post posts ordinary entries, and can mark one closing to prove the kernel refuses
// it. test.read-balances and test.close-from-balances are handlers that read IReadContext.LedgerBalances: the first
// emits what it read (so a test sees the handler's view, overlay included), the second is a miniature year-end close
// (every 3xxx and 4xxx key's net negated, the rest to a result account) for the phase-2 scenarios.

/// <summary>A registered closing command: posts each entry marked closing (or, with <paramref name="Reverse"/>, its <see cref="JournalEntry.Reverse"/> on the same date).</summary>
[ContractName("test.close")]
public sealed record TestClose(Guid CommandId, IReadOnlyList<BalanceEntryInput> Entries, bool Reverse = false) : Command(CommandId);

/// <summary>Not a closing command: posts each entry, marked closing when <paramref name="Closing"/> (which the kernel must refuse).</summary>
[ContractName("test.post")]
public sealed record TestPost(Guid CommandId, IReadOnlyList<BalanceEntryInput> Entries, bool Closing = false, bool Reverse = false) : Command(CommandId);

/// <summary>Reads <see cref="IReadContext.LedgerBalances"/> and emits the rows it saw.</summary>
[ContractName("test.read-balances")]
public sealed record TestReadBalances(Guid CommandId, DateOnly From, DateOnly To, ClosingEntries Mode) : Command(CommandId);

/// <summary>
/// A registered closing command that decides its lines from <see cref="IReadContext.LedgerBalances"/> over [From, To]
/// (Include): every key of an account starting with 3 or 4 negated (slots verbatim, set id 0), the sum to
/// <paramref name="ResultAccount"/>, dated <paramref name="To"/>, closing. Posts nothing when every such net is zero.
/// </summary>
[ContractName("test.close-from-balances")]
public sealed record TestCloseFromBalances(Guid CommandId, DateOnly From, DateOnly To, string ResultAccount, string DocumentNo) : Command(CommandId);

[ContractName("test.ran")]
public sealed record TestRan(int Entries) : Event;

[ContractName("test.balances-read")]
public sealed record TestBalancesRead(DateOnly From, DateOnly To, ClosingEntries Mode, IReadOnlyList<LedgerBalanceRow> Rows) : Event;

public sealed record TestRun(int Events);

public sealed class ClosingTestModule : IModule
{
    public const string Category = "test.run";

    public const string CloseName = "test.close";

    public const string PostName = "test.post";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "test";

    /// <summary>The entry of <paramref name="input"/>, marked closing when asked.</summary>
    public static JournalEntry EntryOf(BalanceEntryInput input, bool closing)
    {
        ArgumentNullException.ThrowIfNull(input);
        return new JournalEntry(
            input.PostingDate,
            [.. input.Lines.Select(l => new JournalLine(
                l.Account,
                new Money(l.Amount, Eur),
                l.Dim1 is null && l.Dim2 is null ? Dimensions.None : new Dimensions(Global1: l.Dim1, Global2: l.Dim2),
                Ledger: l.Ledger))],
            input.DocumentNo,
            "Entry " + input.DocumentNo,
            closing);
    }

    private static StreamId Run(Guid commandId) => StreamId.For(Category, commandId.ToString("D"));

    private static Decision Post(Guid commandId, IReadOnlyList<BalanceEntryInput> entries, bool closing, bool reverse)
    {
        var decision = Decision.Emit(Run(commandId), new TestRan(entries.Count));
        foreach (var input in entries)
        {
            var entry = EntryOf(input, closing);
            decision = decision.AndPost(reverse ? entry.Reverse(input.PostingDate) : entry);
        }

        return decision;
    }

    private static Decision CloseFromBalances(TestCloseFromBalances c, IReadContext reads)
    {
        var rows = reads.LedgerBalances(c.From, c.To, ClosingEntries.Include).Rows
            .Where(r => r.Account.StartsWith('3') || r.Account.StartsWith('4'))
            .ToList();
        var decision = Decision.Emit(Run(c.CommandId), new TestRan(rows.Count == 0 ? 0 : 1));
        if (rows.Count == 0)
        {
            return decision;
        }

        var lines = rows
            .Select(r => new JournalLine(r.Account, new Money(-r.Net, Eur), new Dimensions(r.Global1, r.Global2, r.Global3, r.Global4, 0)))
            .ToList();
        var sum = lines.Sum(l => l.Amount.Amount);
        if (sum != 0m)
        {
            lines.Add(new JournalLine(c.ResultAccount, new Money(-sum, Eur), Dimensions.None));
        }

        return decision.AndPost(new JournalEntry(c.To, lines, c.DocumentNo, "Test close " + c.DocumentNo, closing: true));
    }

    public void Register(IModuleBuilder builder) => builder
        .Event<TestRan>()
        .Event<TestBalancesRead>()
        .Projection<TestRun>(Category, (state, e) => e is TestRan or TestBalancesRead ? new TestRun((state?.Events ?? 0) + 1) : state)
        .Handle<TestClose>((c, _) => Post(c.CommandId, c.Entries, closing: true, c.Reverse))
        .Handle<TestPost>((c, _) => Post(c.CommandId, c.Entries, c.Closing, c.Reverse))
        .Handle<TestReadBalances>((c, reads) => Decision.Emit(Run(c.CommandId), new TestBalancesRead(c.From, c.To, c.Mode, reads.LedgerBalances(c.From, c.To, c.Mode).Rows)))
        .Handle<TestCloseFromBalances>(CloseFromBalances)
        .ClosingEntries<TestClose>()
        .ClosingEntries<TestCloseFromBalances>();
}
