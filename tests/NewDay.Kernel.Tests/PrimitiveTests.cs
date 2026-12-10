using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

public sealed class PostingTests
{
    private static readonly Currency Eur = new("EUR", 2);
    private static readonly DateOnly Day = new(2026, 11, 5);

    [Fact]
    public void BalanceTo_closes_an_entry_with_one_line()
    {
        var entry = new JournalEntryBuilder(Day, Eur).Credit("3000", 100m).Credit("2400", 22m).BalanceTo("1200").Build();

        Assert.Equal(3, entry.Lines.Count);
        Assert.Equal(new Money(122m, Eur), entry.Lines[2].Amount);
        Assert.Equal(0m, entry.Lines.Sum(l => l.Amount.Amount));
    }

    [Fact]
    public void An_unbalanced_entry_cannot_be_built() =>
        Assert.Throws<UnbalancedEntryException>(() => new JournalEntryBuilder(Day, Eur).Debit("1000", 10m).Credit("2000", 9.99m).Build());

    [Fact]
    public void An_empty_entry_cannot_be_built() =>
        Assert.Throws<UnbalancedEntryException>(() => new JournalEntryBuilder(Day, Eur).Build());

    [Fact]
    public void An_entry_cannot_mix_accounting_currencies() =>
        Assert.Throws<UnbalancedEntryException>(() => new JournalEntry(Day,
        [
            new JournalLine("1000", new Money(10m, Eur), Dimensions.None),
            new JournalLine("2000", new Money(-10m, new Currency("USD", 2)), Dimensions.None),
        ]));

    [Fact]
    public void Each_ledger_must_balance_on_its_own() =>
        Assert.Throws<UnbalancedEntryException>(() => new JournalEntry(Day,
        [
            new JournalLine("1000", new Money(10m, Eur), Dimensions.None),
            new JournalLine("2000", new Money(-10m, Eur), Dimensions.None, Ledger: "second"),
        ]));

    [Fact]
    public void Money_refuses_more_decimals_than_the_currency_has()
    {
        Assert.Throws<ArgumentException>(() => new Money(1.005m, Eur));
        Assert.Throws<ArgumentException>(() => new Money(1.5m, new Currency("JPY", 0)));
        Assert.Equal(1.01m, Money.Round(1.005m, Eur).Amount);
    }

    [Fact]
    public void Debits_and_credits_take_positive_amounts() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new JournalEntryBuilder(Day, Eur).Debit("1000", -1m));

    [Theory]
    [InlineData("eur")]
    [InlineData("EURO")]
    [InlineData("")]
    public void Currency_codes_are_three_uppercase_letters(string code) =>
        Assert.Throws<ArgumentException>(() => new Currency(code, 2));
}

public sealed class ContractTests
{
    [Theory]
    [InlineData("sales.post-invoice", true)]
    [InlineData("finance.vat.return-filed", true)]
    [InlineData("post-invoice", false)]
    [InlineData("Sales.PostInvoice", false)]
    [InlineData("sales..post", false)]
    public void Contract_names_are_lowercase_dotted(string name, bool valid) =>
        Assert.Equal(valid, ContractNameAttribute.IsValid(name));

    [Fact]
    public void Typed_error_codes_are_validated()
    {
        Assert.Throws<ArgumentException>(() => new TypedError("NotACode", "x"));
        Assert.Throws<ArgumentException>(() => new TypedError("sales.ok", " "));
        var error = new TypedError("sales.customer-blocked", "Blocked.", "customerId", "customer-active", new SuggestedCommand("sales.unblock-customer", "Unblock first."));
        Assert.Equal("customerId", error.Field);
    }

    [Fact]
    public void Stream_ids_round_trip_through_text()
    {
        var id = StreamId.For("finance.account", "1200");
        Assert.Equal("finance.account/1200", id.ToString());
        Assert.Equal(id, StreamId.Parse("finance.account/1200"));
        Assert.Throws<ArgumentException>(() => StreamId.For("Finance", "x"));
        Assert.Throws<ArgumentException>(() => StreamId.For("finance", "a/b"));
    }

    [Fact]
    public void Commands_and_events_serialize_with_their_contract_name() =>
        Assert.Equal(
            """[{"$type":"toy.deposited","accountNo":"A1","amount":5}]""",
            KernelJson.Serialize(new Event[] { new Deposited("A1", 5m) }));

    [Fact]
    public void A_pending_number_decision_cannot_be_extended() =>
        Assert.Throws<InvalidOperationException>(() =>
            Decision.WithNumber("s", _ => Decision.None).AndEmit(StreamId.For("x", "1"), new FeeSet(1m)));

    [Fact]
    public void A_number_continuation_cannot_ask_for_more_numbers() =>
        Assert.Throws<InvalidOperationException>(() =>
            Decision.WithNumber("s", _ => Decision.WithNumber("t", _ => Decision.None)).Resolve([new DrawnNumber("s", 1, "1")]));

    [Fact]
    public void A_plan_needs_distinct_command_ids()
    {
        var id = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => CommandPlan.Of(new SetFee(id, 1m), new SetFee(id, 2m)));
    }
}

public sealed class CatalogTests
{
    [Fact]
    public void A_command_without_a_contract_name_is_refused_at_startup()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new Inline(b => b.Handle<Unnamed>((_, _) => Decision.None))]));
        Assert.Contains(failure.Problems, p => p.Contains("[ContractName]", StringComparison.Ordinal));
    }

    [Fact]
    public void Two_handlers_for_one_command_are_refused_at_startup() =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new ToyModule(), new Inline(b => b.Handle<Deposit>((_, _) => Decision.None))]));

    [Fact]
    public void Two_projections_for_one_category_are_refused_at_startup() =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new ToyModule(), new Inline(b => b.Projection<ToyAccount>("toy.account", (s, _) => s))]));

    [Fact]
    public void A_country_pack_needs_its_dependencies_installed()
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new Inline(b => b.CountryPack(new CountryPack("XA", "Test country", ["XG"])))]));
        Assert.Contains(failure.Problems, p => p.Contains("'XG'", StringComparison.Ordinal));
    }

    [Fact]
    public void The_catalog_lists_modules_commands_events_and_packs()
    {
        var catalog = ModuleCatalog.Build([new ToyModule(), new Inline(b => b.CountryPack(new CountryPack("XG", "Test group", [])))]);

        Assert.Equal(["toy", "inline"], catalog.Modules);
        Assert.Equal("toy.deposit", catalog.CommandName(typeof(Deposit)));
        Assert.Equal(typeof(Deposited), catalog.EventType("toy.deposited"));
        Assert.Equal(typeof(ToyAccount), catalog.StateType("toy.account"));
        Assert.Equal("XG", Assert.Single(catalog.CountryPacks).Code);
    }

    private sealed record Unnamed(Guid CommandId) : Command(CommandId);

    private sealed class Inline(Action<IModuleBuilder> register) : IModule
    {
        public string Name => "inline";

        public void Register(IModuleBuilder builder) => register(builder);
    }
}
