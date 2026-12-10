namespace NewDay.Kernel.Tests.Toy;

// A tiny deposit-account module that exercises every kernel feature the DSL must cover:
// state reads, value reads, typed errors, journal postings, number series and hooks.
// Accounts: 1000 cash, 1100 receivables, 2000 customer deposits, 3000 revenue, 4000 fee income.

[ContractName("toy.open-account")]
public sealed record OpenAccount(Guid CommandId, string AccountNo, string Name) : Command(CommandId);

[ContractName("toy.deposit")]
public sealed record Deposit(Guid CommandId, string AccountNo, decimal Amount) : Command(CommandId);

[ContractName("toy.transfer")]
public sealed record Transfer(Guid CommandId, string From, string To, decimal Amount) : Command(CommandId);

[ContractName("toy.issue-invoice")]
public sealed record IssueInvoice(Guid CommandId, string AccountNo, decimal Amount) : Command(CommandId);

[ContractName("toy.set-fee")]
public sealed record SetFee(Guid CommandId, decimal Fee) : Command(CommandId);

[ContractName("toy.account-opened")]
public sealed record AccountOpened(string AccountNo, string Name) : Event;

[ContractName("toy.deposited")]
public sealed record Deposited(string AccountNo, decimal Amount) : Event;

[ContractName("toy.withdrawn")]
public sealed record Withdrawn(string AccountNo, decimal Amount) : Event;

[ContractName("toy.invoice-issued")]
public sealed record InvoiceIssued(string InvoiceNo, string AccountNo, decimal Amount) : Event;

[ContractName("toy.fee-set")]
public sealed record FeeSet(decimal Fee) : Event;

public sealed record ToyAccount(string AccountNo, string Name, decimal Balance);

public sealed record ToySettings(decimal Fee);

public sealed record ToyInvoice(string InvoiceNo, string AccountNo, decimal Amount);

public sealed class ToyModule : IModule
{
    public const string InvoiceSeries = "toy-invoice";

    public static readonly Currency Eur = new("EUR", 2);

    public static readonly StreamId Settings = StreamId.For("toy.settings", "default");

    public string Name => "toy";

    public static StreamId Account(string no) => StreamId.For("toy.account", no);

    public static StreamId Invoice(string no) => StreamId.For("toy.invoice", no);

    public void Register(IModuleBuilder builder)
    {
        builder
            .Event<AccountOpened>()
            .Event<Deposited>()
            .Event<Withdrawn>()
            .Event<InvoiceIssued>()
            .Event<FeeSet>()
            .Projection<ToyAccount>("toy.account", (state, e) => e switch
            {
                AccountOpened o => new ToyAccount(o.AccountNo, o.Name, 0),
                Deposited d => state! with { Balance = state.Balance + d.Amount },
                Withdrawn w => state! with { Balance = state.Balance - w.Amount },
                _ => state,
            })
            .Projection<ToySettings>("toy.settings", (state, e) => e is FeeSet f ? new ToySettings(f.Fee) : state)
            .Projection<ToyInvoice>("toy.invoice", (state, e) => e is InvoiceIssued i ? new ToyInvoice(i.InvoiceNo, i.AccountNo, i.Amount) : state)
            .Handle<OpenAccount>(Open)
            .Handle<Deposit>(DepositMoney)
            .Handle<Transfer>(TransferMoney)
            .Handle<IssueInvoice>(Issue)
            .Handle<SetFee>((c, _) => Decision.Emit(Settings, new FeeSet(c.Fee)));
    }

    public static TypedError NotFound(string field, string no) =>
        new("toy.account-not-found", $"Account {no} does not exist.", field, "account-exists",
            new SuggestedCommand("toy.open-account", "Open the account first."));

    private static Decision Open(OpenAccount c, IReadContext reads) =>
        reads.Get<ToyAccount>(Account(c.AccountNo)) is not null
            ? Decision.Refuse(new TypedError("toy.account-exists", $"Account {c.AccountNo} already exists.", "accountNo", "account-unique"))
            : Decision.Emit(Account(c.AccountNo), new AccountOpened(c.AccountNo, c.Name));

    private static Decision DepositMoney(Deposit c, IReadContext reads)
    {
        if (reads.Get<ToyAccount>(Account(c.AccountNo)) is null)
        {
            return Decision.Refuse(NotFound("accountNo", c.AccountNo));
        }

        var entry = new JournalEntryBuilder(new DateOnly(2026, 11, 5), Eur)
            .Debit("1000", c.Amount)
            .Credit("2000", c.Amount, new Dimensions(Global1: c.AccountNo))
            .Build();
        return Decision.Emit(Account(c.AccountNo), new Deposited(c.AccountNo, c.Amount)).AndPost(entry);
    }

    private static Decision TransferMoney(Transfer c, IReadContext reads)
    {
        var from = reads.Get<ToyAccount>(Account(c.From));
        var to = reads.Get<ToyAccount>(Account(c.To));
        var fee = reads.Use<ToySettings, decimal>(Settings, s => s?.Fee ?? 0m);
        if (from is null)
        {
            return Decision.Refuse(NotFound("from", c.From));
        }

        if (to is null)
        {
            return Decision.Refuse(NotFound("to", c.To));
        }

        if (c.From == c.To)
        {
            return Decision.Refuse(new TypedError("toy.same-account", "Transfer to another account.", "to", "accounts-differ"));
        }

        if (from.Balance < c.Amount + fee)
        {
            return Decision.Refuse(new TypedError(
                "toy.insufficient-funds",
                $"Account {c.From} has {from.Balance}, needs {c.Amount + fee}.",
                "amount",
                "balance-covers-amount-and-fee",
                new SuggestedCommand("toy.deposit", "Deposit the difference first.")));
        }

        var decision = Decision
            .Emit(Account(c.From), new Withdrawn(c.From, c.Amount + fee))
            .AndEmit(Account(c.To), new Deposited(c.To, c.Amount));
        if (fee > 0)
        {
            decision = decision.AndPost(new JournalEntryBuilder(new DateOnly(2026, 11, 5), Eur)
                .Debit("2000", fee, new Dimensions(Global1: c.From))
                .Credit("4000", fee)
                .Build());
        }

        return decision;
    }

    private static Decision Issue(IssueInvoice c, IReadContext reads) =>
        reads.Get<ToyAccount>(Account(c.AccountNo)) is null
            ? Decision.Refuse(NotFound("accountNo", c.AccountNo))
            : Decision.WithNumber(InvoiceSeries, no =>
                Decision.Emit(Invoice(no.Value), new InvoiceIssued(no.Value, c.AccountNo, c.Amount))
                    .AndPost(new JournalEntryBuilder(new DateOnly(2026, 11, 5), Eur)
                        .DocumentNo(no.Value)
                        .Credit("3000", c.Amount)
                        .BalanceTo("1100")
                        .Build()));
}
