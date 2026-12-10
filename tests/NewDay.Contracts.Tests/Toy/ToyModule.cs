using NewDay.Kernel;

namespace NewDay.Contracts.Tests.Toy;

// A tiny deposit-account module carrying the contract metadata attributes, so the generated
// schemas, tools and UI metadata have something real to describe. It covers: labels in two
// languages (and a third, German, on one event), hints, [Scale] on top-level and nested decimals, a
// nullable optional member, an enum, a DateOnly, a nested list of records, a balanced posting, a
// refusal with field/rule/suggestion and a number series.
// Accounts: 1000 cash, 1100 receivables, 2000 customer deposits, 3000 revenue.

/// <summary>The kind of a toy account; "SavingsPlus" checks the kebab-case-lower enum names.</summary>
public enum AccountKind
{
    /// <summary>A current account.</summary>
    Current,

    /// <summary>A savings account; on the wire "savings-plus".</summary>
    SavingsPlus,
}

// No English label on purpose: the title falls back to the humanized type name "Open account".
[ContractName("toy.open-account")]
[Label("et", "Ava konto")]
public sealed record OpenAccount(
    Guid CommandId,
    [Label("en", "Account no."), Label("et", "Konto nr")] string AccountNo,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    AccountKind Kind) : Command(CommandId);

[ContractName("toy.deposit")]
[Label("en", "Deposit"), Label("et", "Sissemakse")]
[Hint("en", "Deposits money into an account.")]
public sealed record Deposit(
    Guid CommandId,
    [Label("en", "Account no."), Label("et", "Konto nr")] string AccountNo,
    [Scale(2)] decimal Amount,
    [Hint("en", "Shown on the statement."), Hint("et", "Kuvatakse väljavõttel.")] string? Note = null) : Command(CommandId);

[ContractName("toy.issue-invoice")]
[Label("en", "Issue invoice"), Label("et", "Arve väljastamine")]
[Hint("en", "Issues an invoice numbered from the toy-invoice series.")]
public sealed record IssueInvoice(
    Guid CommandId,
    [Label("en", "Account no."), Label("et", "Konto nr")] string AccountNo,
    DateOnly InvoiceDate,
    IReadOnlyList<InvoiceLine> Lines) : Command(CommandId);

// Labels on the property (not the parameter) prove both attribute targets are read.
public sealed record InvoiceLine(
    [property: Label("en", "Line text"), Label("et", "Rea tekst")] string Description,
    [Scale(3)] decimal Quantity,
    [Scale(2)] decimal UnitPrice);

[ContractName("toy.account-opened")]
public sealed record AccountOpened(string AccountNo, string Name, AccountKind Kind) : Event;

[ContractName("toy.deposited")]
[Label("en", "Deposited"), Label("de", "Eingezahlt")]
public sealed record Deposited(string AccountNo, decimal Amount, string? Note) : Event;

[ContractName("toy.invoice-issued")]
public sealed record InvoiceIssued(string InvoiceNo, string AccountNo, DateOnly InvoiceDate, decimal Total) : Event;

public sealed record ToyAccount(string AccountNo, string Name, AccountKind Kind, decimal Balance);

public sealed record ToyInvoice(string InvoiceNo, string AccountNo, decimal Total);

public sealed class ToyModule : IModule
{
    public const string InvoiceSeries = "toy-invoice";

    public static readonly Currency Eur = new("EUR", 2);

    public static readonly DateOnly DepositDate = new(2026, 11, 5);

    public string Name => "toy";

    public static StreamId Account(string no) => StreamId.For("toy.account", no);

    public static StreamId Invoice(string no) => StreamId.For("toy.invoice", no);

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<AccountOpened>()
            .Event<Deposited>()
            .Event<InvoiceIssued>()
            .Projection<ToyAccount>("toy.account", (state, e) => e switch
            {
                AccountOpened o => new ToyAccount(o.AccountNo, o.Name, o.Kind, 0m),
                Deposited d => state! with { Balance = state.Balance + d.Amount },
                _ => state,
            })
            .Projection<ToyInvoice>("toy.invoice", (state, e) => e is InvoiceIssued i ? new ToyInvoice(i.InvoiceNo, i.AccountNo, i.Total) : state)
            .Handle<OpenAccount>(Open)
            .Handle<Deposit>(DepositMoney)
            .Handle<IssueInvoice>(Issue);

    public static TypedError NotFound(string field, string no) =>
        new("toy.account-not-found", $"Account {no} does not exist.", field, "account-exists",
            new SuggestedCommand("toy.open-account", "Open the account first."));

    private static Decision Open(OpenAccount c, IReadContext reads) =>
        reads.Get<ToyAccount>(Account(c.AccountNo)) is not null
            ? Decision.Refuse(new TypedError("toy.account-exists", $"Account {c.AccountNo} already exists.", "accountNo", "account-unique"))
            : Decision.Emit(Account(c.AccountNo), new AccountOpened(c.AccountNo, c.Name, c.Kind));

    private static Decision DepositMoney(Deposit c, IReadContext reads)
    {
        if (reads.Get<ToyAccount>(Account(c.AccountNo)) is null)
        {
            return Decision.Refuse(NotFound("accountNo", c.AccountNo));
        }

        var entry = new JournalEntryBuilder(DepositDate, Eur)
            .Debit("1000", c.Amount)
            .Credit("2000", c.Amount, new Dimensions(Global1: c.AccountNo))
            .Build();
        return Decision.Emit(Account(c.AccountNo), new Deposited(c.AccountNo, c.Amount, c.Note)).AndPost(entry);
    }

    private static Decision Issue(IssueInvoice c, IReadContext reads)
    {
        if (reads.Get<ToyAccount>(Account(c.AccountNo)) is null)
        {
            return Decision.Refuse(NotFound("accountNo", c.AccountNo));
        }

        if (c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError("toy.invoice-without-lines", "An invoice needs at least one line.", "lines", "lines-required"));
        }

        var total = Money.Round(c.Lines.Sum(l => l.Quantity * l.UnitPrice), Eur).Amount;
        return Decision.WithNumber(InvoiceSeries, no =>
            Decision.Emit(Invoice(no.Value), new InvoiceIssued(no.Value, c.AccountNo, c.InvoiceDate, total))
                .AndPost(new JournalEntryBuilder(c.InvoiceDate, Eur)
                    .DocumentNo(no.Value)
                    .Credit("3000", total)
                    .BalanceTo("1100")
                    .Build()));
    }
}
