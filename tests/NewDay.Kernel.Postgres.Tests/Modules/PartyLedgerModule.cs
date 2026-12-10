namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Posts a sale: debit 1200 receivables (with the customer as party when given), credit 3000 revenue
/// (no party). With <paramref name="ParallelParty"/> it also posts two lines in ledger X, 1200 for that
/// party and 9999, which must never count in primary-ledger totals.
/// </summary>
[ContractName("party-test.post-sale")]
public sealed record PostSale(Guid CommandId, string DocumentNo, string? Customer, DateOnly PostingDate, decimal Amount, string? ParallelParty = null) : Command(CommandId);

[ContractName("party-test.sale-posted")]
public sealed record SalePosted(string DocumentNo, string? Customer, decimal Amount) : Event;

public sealed record Sale(string DocumentNo, string? Customer, decimal Amount);

public sealed class PartyLedgerModule : IModule
{
    public const string Category = "party-test.sale";

    public const decimal ParallelAmount = 999m;

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "party-test";

    public static StreamId SaleStream(string documentNo) => StreamId.For(Category, documentNo);

    public static PartyRef Customer(string id) => new("customer", id);

    public void Register(IModuleBuilder builder) => builder
        .Event<SalePosted>()
        .Projection<Sale>(Category, (state, e) => e is SalePosted s ? new Sale(s.DocumentNo, s.Customer, s.Amount) : state)
        .Handle<PostSale>((c, _) => Decision
            .Emit(SaleStream(c.DocumentNo), new SalePosted(c.DocumentNo, c.Customer, c.Amount))
            .AndPost(EntryOf(c)));

    public static JournalEntry EntryOf(PostSale c)
    {
        List<JournalLine> lines =
        [
            new("1200", new Money(c.Amount, Eur), Dimensions.None, Party: c.Customer is null ? null : Customer(c.Customer)),
            new("3000", new Money(-c.Amount, Eur), Dimensions.None),
        ];
        if (c.ParallelParty is not null)
        {
            lines.Add(new("1200", new Money(ParallelAmount, Eur), Dimensions.None, Ledger: "X", Party: Customer(c.ParallelParty)));
            lines.Add(new("9999", new Money(-ParallelAmount, Eur), Dimensions.None, Ledger: "X"));
        }

        return new JournalEntry(c.PostingDate, lines, c.DocumentNo, "Sale " + c.DocumentNo);
    }
}
