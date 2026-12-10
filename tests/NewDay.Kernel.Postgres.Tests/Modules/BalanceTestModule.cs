namespace NewDay.Kernel.Postgres.Tests;

// A posting module for the balance projection scenarios (docs/specs/balance-projection.md): one command posts any
// number of balanced entries, each on its own date, with lines on any account, any two global dimension values and,
// when asked, a parallel ledger. So a scenario controls every line, date, key and the size of a commit.

/// <summary>Posts the given entries in one command (one commit).</summary>
[ContractName("balance-test.post")]
public sealed record PostBalanceEntries(Guid CommandId, IReadOnlyList<BalanceEntryInput> Entries) : Command(CommandId);

/// <summary>One entry of <see cref="PostBalanceEntries"/>; its lines must balance per ledger.</summary>
public sealed record BalanceEntryInput(DateOnly PostingDate, string DocumentNo, IReadOnlyList<BalanceLineInput> Lines);

/// <summary>One line: debit positive; <paramref name="Dim1"/> and <paramref name="Dim2"/> go to global dimensions 1 and 2.</summary>
public sealed record BalanceLineInput(string Account, decimal Amount, string? Dim1 = null, string? Dim2 = null, string? Ledger = null);

[ContractName("balance-test.posted")]
public sealed record BalanceEntriesPosted(int Entries) : Event;

public sealed record BalancePosting(int Entries);

public sealed class BalanceTestModule : IModule
{
    public const string Category = "balance-test.posting";

    public const string PostName = "balance-test.post";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "balance-test";

    public static JournalEntry EntryOf(BalanceEntryInput input)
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
            "Entry " + input.DocumentNo);
    }

    public void Register(IModuleBuilder builder) => builder
        .Event<BalanceEntriesPosted>()
        .Projection<BalancePosting>(Category, (state, e) => e is BalanceEntriesPosted p ? new BalancePosting(p.Entries) : state)
        .Handle<PostBalanceEntries>((c, _) =>
        {
            var decision = Decision.Emit(StreamId.For(Category, c.CommandId.ToString("D")), new BalanceEntriesPosted(c.Entries.Count));
            foreach (var entry in c.Entries)
            {
                decision = decision.AndPost(EntryOf(entry));
            }

            return decision;
        });
}
