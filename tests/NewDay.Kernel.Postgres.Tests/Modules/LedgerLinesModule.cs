namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Posts one journal entry with the given lines (several may share an account; a line may be in a parallel ledger),
/// so the account history reads (balances, newest-first entries, account lines) can be compared across kernels
/// (ADR 0013). Its accounts have names: <c>ledger-test.account</c> streams, renamed by <see cref="NameLedgerAccount"/>.
/// </summary>
[ContractName("ledger-test.post")]
public sealed record PostLedgerLines(Guid CommandId, string DocumentNo, DateOnly PostingDate, IReadOnlyList<LedgerLineInput> Lines) : Command(CommandId);

/// <summary>One line of <see cref="PostLedgerLines"/>.</summary>
public sealed record LedgerLineInput(string Account, decimal Amount, string? Ledger = null);

/// <summary>Sets the name of an account of the company.</summary>
[ContractName("ledger-test.name-account")]
public sealed record NameLedgerAccount(Guid CommandId, string Account, string Name) : Command(CommandId);

[ContractName("ledger-test.posted")]
public sealed record LedgerLinesPosted(string DocumentNo) : Event;

[ContractName("ledger-test.account-named")]
public sealed record LedgerAccountNamed(string Account, string Name) : Event;

public sealed record LedgerPosting(string DocumentNo);

public sealed record LedgerAccountState(string Account, string Name);

public sealed class LedgerLinesModule : IModule
{
    public const string PostingCategory = "ledger-test.posting";

    public const string AccountCategory = "ledger-test.account";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "ledger-test";

    public static StreamId AccountStream(CompanyId company, string account) => StreamId.For(AccountCategory, company.Value.ToString("D") + ":" + account);

    public void Register(IModuleBuilder builder) => builder
        .Event<LedgerLinesPosted>()
        .Event<LedgerAccountNamed>()
        .Projection<LedgerPosting>(PostingCategory, (state, e) => e is LedgerLinesPosted p ? new LedgerPosting(p.DocumentNo) : state)
        .Projection<LedgerAccountState>(AccountCategory, (state, e) => e is LedgerAccountNamed n ? new LedgerAccountState(n.Account, n.Name) : state)
        .AccountNames<LedgerAccountState>(AccountCategory, (company, account) => company.Value.ToString("D") + ":" + account, a => a.Name)
        .Handle<NameLedgerAccount>((c, reads) => Decision.Emit(AccountStream(reads.Context.Company, c.Account), new LedgerAccountNamed(c.Account, c.Name)))
        .Handle<PostLedgerLines>((c, _) => Decision
            .Emit(StreamId.For(PostingCategory, c.CommandId.ToString("D")), new LedgerLinesPosted(c.DocumentNo))
            .AndPost(new JournalEntry(
                c.PostingDate,
                [.. c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, Eur), Dimensions.None, Ledger: l.Ledger))],
                c.DocumentNo,
                "Entry " + c.DocumentNo)));
}
