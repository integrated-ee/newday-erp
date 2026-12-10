using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

[ContractName("stockref-pg.post")]
public sealed record PostStockRefPg(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<StockRefPgLine> Lines) : Command(CommandId);

/// <summary>A test line: account, amount and stock reference (both null for none).</summary>
public sealed record StockRefPgLine(string Account, decimal Amount, string? Item = null, string? Location = null);

/// <summary>Posts exactly the lines given, with their stock references.</summary>
public sealed class StockRefPgModule : IModule
{
    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "stockref-pg";

    public void Register(IModuleBuilder builder) =>
        builder.Handle<PostStockRefPg>((c, _) => Decision.Post(new JournalEntry(
            c.PostingDate,
            c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, Eur), Dimensions.None, Stock: l.Item is null ? null : new StockRef(l.Item, l.Location!))),
            c.DocumentNo)));
}

/// <summary>
/// docs/specs/inventory.md "Stock reference on journal lines (kernel)" and ADR 0032 item 3, on PostgreSQL: the ledger
/// stores the reference in two new nullable columns of <c>journal_line</c>, reads it back, and explain totals by it as the
/// in-memory kernel does.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class StockReferencePostgresTests(PostgresServer server)
{
    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static PostStockRefPg Post(string no, params StockRefPgLine[] lines) => new(Guid.NewGuid(), Nov2, no, lines);

    private async Task<(PostgresKernel Kernel, string Connection)> KernelAsync(params PostStockRefPg[] commands)
    {
        var connection = await server.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(connection, [new StockRefPgModule()], new PostgresKernelOptions(), Ct);
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        }

        return (kernel, connection);
    }

    [Fact]
    public async Task The_journal_line_table_has_two_nullable_stock_columns()
    {
        var (kernel, connection) = await KernelAsync();
        await using var _ = kernel;
        await using var db = new NpgsqlConnection(connection);
        await db.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM information_schema.columns
             WHERE table_name = 'journal_line' AND is_nullable = 'YES' AND column_name LIKE 'stock%'
            """, db);
        Assert.Equal(2L, (long)(await command.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task A_stock_reference_is_stored_and_read_back_and_a_line_without_one_reads_back_without()
    {
        var (kernel, _) = await KernelAsync(Post("ST-1", new("1500", 125.00m, "WIDGET", "MAIN"), new("4000", -125.00m)));
        await using var __ = kernel;

        var entry = Assert.Single(await kernel.ReadJournalAsync(Ct)).Entry;
        Assert.Equal(new StockRef("WIDGET", "MAIN"), entry.Lines[0].Stock);
        Assert.Null(entry.Lines[1].Stock);
    }

    [Fact]
    public async Task Explain_by_stock_reference_on_postgres_gives_the_same_totals_and_the_unreferenced_part()
    {
        var (kernel, _) = await KernelAsync(
            Post("GJ-1", new("1500", 300.00m), new("2900", -300.00m)),
            Post("ST-1", new("1500", 125.00m, "W", "MAIN"), new("4000", -125.00m)),
            Post("ST-2", new("1500", 40.00m, "W", "SHOP"), new("1500", -40.00m, "W", "MAIN")));
        await using var __ = kernel;
        var explain = new ExplainService(kernel.Catalog, kernel);

        var balances = await explain.StockBalancesAsync(Ctx, "1500", Ct);
        Assert.Equal(
            new[] { (new StockRef("W", "MAIN"), 85.00m), (new StockRef("W", "SHOP"), 40.00m) },
            balances.ByStock.Select(b => (b.Stock, b.Amount)).OrderBy(b => b.Stock.Location, StringComparer.Ordinal));
        Assert.Equal(300.00m, balances.Unreferenced);

        var main = await explain.ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget("1500", Stock: new StockRef("W", "MAIN"))), Ct);
        Assert.Equal(85.00m, main!.Amount);
        Assert.Equal(2, main.EntryCount);
    }
}
