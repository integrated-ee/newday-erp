using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests;

// docs/specs/inventory.md "Stock reference on journal lines (kernel)" and ADR 0032 item 3: JournalLine gets an optional
// Stock, a StockRef(item, location); explain totals an account's balance by it, with the unreferenced part apart.

[ContractName("stockref-test.post")]
public sealed record PostStockRefTest(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<StockRefTestLine> Lines) : Command(CommandId);

/// <summary>A test line: account, amount, and the stock reference (both null for none).</summary>
public sealed record StockRefTestLine(string Account, decimal Amount, string? Item = null, string? Location = null);

/// <summary>Posts exactly the lines it is given; the stock reference goes on the journal line.</summary>
public sealed class StockRefTestModule : IModule
{
    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "stockref-test";

    public void Register(IModuleBuilder builder) =>
        builder.Handle<PostStockRefTest>((c, _) => Decision.Post(new JournalEntry(
            c.PostingDate,
            c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, Eur), Dimensions.None, Stock: l.Item is null ? null : new StockRef(l.Item, l.Location!))),
            c.DocumentNo)));
}

public sealed class StockReferenceTests
{
    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryKernel Kernel(params PostStockRefTest[] commands)
    {
        var kernel = new InMemoryKernel(new StockRefTestModule());
        foreach (var command in commands)
        {
            var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }

        return kernel;
    }

    private static PostStockRefTest Post(string no, params StockRefTestLine[] lines) => new(Guid.NewGuid(), Nov2, no, lines);

    [Fact]
    public void A_journal_line_has_no_stock_reference_by_default_and_keeps_one_when_given()
    {
        var plain = new JournalLine("4000", new Money(1m, StockRefTestModule.Eur), Dimensions.None);
        Assert.Null(plain.Stock);

        var referenced = plain with { Stock = new StockRef("WIDGET", "MAIN") };
        Assert.Equal(("WIDGET", "MAIN"), (referenced.Stock!.Item, referenced.Stock.Location));
        Assert.NotEqual(plain, referenced);
        Assert.Equal(new StockRef("WIDGET", "MAIN"), new StockRef("WIDGET", "MAIN"));
    }

    [Fact]
    public void Reversing_an_entry_keeps_each_lines_stock_reference()
    {
        var entry = new JournalEntry(Nov2,
            [new JournalLine("1500", new Money(10m, StockRefTestModule.Eur), Dimensions.None, Stock: new StockRef("W", "MAIN")), new JournalLine("4000", new Money(-10m, StockRefTestModule.Eur), Dimensions.None)],
            "ST-1");

        var reversal = entry.Reverse(new DateOnly(2026, 11, 3));

        Assert.Equal(new StockRef("W", "MAIN"), reversal.Lines[0].Stock);
        Assert.Null(reversal.Lines[1].Stock);
        Assert.Equal(-10m, reversal.Lines[0].Amount.Amount);
    }

    [Fact]
    public void The_builder_puts_a_stock_reference_on_debit_and_credit_lines()
    {
        var entry = new JournalEntryBuilder(Nov2, StockRefTestModule.Eur)
            .Debit("1500", 125.00m, stock: new StockRef("W", "MAIN"))
            .Credit("1500", 25.00m, stock: new StockRef("W", "SHOP"))
            .BalanceTo("4000")
            .Build();

        Assert.Equal(new[] { new StockRef("W", "MAIN"), new StockRef("W", "SHOP"), null }, entry.Lines.Select(l => l.Stock));
    }

    [Fact]
    public void The_stock_reference_survives_the_round_trip_through_the_kernels_json()
    {
        var line = new JournalLine("1500", new Money(10m, StockRefTestModule.Eur), Dimensions.None, Stock: new StockRef("W", "MAIN"));
        var back = System.Text.Json.JsonSerializer.Deserialize<JournalLine>(KernelJson.Serialize(line), KernelJson.Options);
        Assert.Equal(line.Stock, back!.Stock);
    }

    [Fact]
    public void A_posted_entry_keeps_the_stock_reference_and_replay_keeps_it()
    {
        var kernel = Kernel(Post("ST-1", new("1500", 125.00m, "W", "MAIN"), new("4000", -125.00m)));

        var lines = Assert.Single(kernel.Journal).Entry.Lines;
        Assert.Equal(new StockRef("W", "MAIN"), lines[0].Stock);
        Assert.Null(lines[1].Stock);
        LedgerAssert.Balanced(kernel);
    }

    [Fact]
    public async Task Explain_totals_an_accounts_balance_by_stock_reference_with_the_unreferenced_part_apart()
    {
        var kernel = Kernel(
            Post("GJ-1", new("1500", 300.00m), new("2900", -300.00m)),
            Post("ST-1", new("1500", 125.00m, "W", "MAIN"), new("4000", -125.00m)),
            Post("ST-2", new("1500", 40.00m, "W", "SHOP"), new("1500", -40.00m, "W", "MAIN")),
            Post("ST-3", new("1500", 300.00m, "P", "MAIN"), new("1500", -300.00m)));

        var balances = await kernel.Explainer().StockBalancesAsync(TestContexts.Default, "1500", Ct);

        Assert.Equal("1500", balances.Account);
        Assert.Equal(
            new[] { (new StockRef("P", "MAIN"), 300.00m), (new StockRef("W", "MAIN"), 85.00m), (new StockRef("W", "SHOP"), 40.00m) },
            balances.ByStock.Select(b => (b.Stock, b.Amount)).OrderBy(b => b.Stock.Item, StringComparer.Ordinal).ThenBy(b => b.Stock.Location, StringComparer.Ordinal));
        Assert.Equal(0.00m, balances.Unreferenced);
    }

    [Fact]
    public async Task A_balance_target_with_a_stock_reference_explains_only_that_stocks_lines()
    {
        var kernel = Kernel(
            Post("GJ-1", new("1500", 300.00m), new("2900", -300.00m)),
            Post("ST-1", new("1500", 125.00m, "W", "MAIN"), new("4000", -125.00m)),
            Post("ST-2", new("1500", 40.00m, "W", "SHOP"), new("1500", -40.00m, "W", "MAIN")));

        var main = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget("1500", Stock: new StockRef("W", "MAIN"))), Ct);
        Assert.NotNull(main);
        Assert.Equal(85.00m, main.Amount);
        Assert.Equal(new[] { "ST-1", "ST-2" }, main.Entries.Select(e => e.DocumentNo));
        Assert.All(main.Entries.SelectMany(e => e.Lines), l => Assert.Equal(new StockRef("W", "MAIN"), l.Line.Stock));

        var all = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new BalanceTarget("1500")), Ct);
        Assert.Equal(425.00m, all!.Amount);
        var balances = await kernel.Explainer().StockBalancesAsync(TestContexts.Default, "1500", Ct);
        Assert.Equal(300.00m, balances.Unreferenced);
        Assert.Equal(all.Amount, balances.Unreferenced + balances.ByStock.Sum(b => b.Amount));
    }

    [Fact]
    public async Task An_account_without_lines_has_no_stock_balances()
    {
        var kernel = Kernel();
        var balances = await kernel.Explainer().StockBalancesAsync(TestContexts.Default, "1500", Ct);
        Assert.Empty(balances.ByStock);
        Assert.Equal(0m, balances.Unreferenced);
    }

    [Fact]
    public async Task Stock_balances_are_per_company()
    {
        var kernel = Kernel(Post("ST-1", new("1500", 125.00m, "W", "MAIN"), new("4000", -125.00m)));
        var other = TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };
        var balances = await kernel.Explainer().StockBalancesAsync(other, "1500", Ct);
        Assert.Empty(balances.ByStock);
    }
}
