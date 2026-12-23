using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// #923 on PostgreSQL 17: the workers over the committed log, and books that the code before the fix wrote. Every test makes its own
/// database. Needs Docker.
/// </summary>
public sealed class AverageLateCostPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int Histories = 6;

    [Theory]
    [InlineData("1 one issued")]
    [InlineData("2 other stock there")]
    [InlineData("3 both issued")]
    [InlineData("4 one moved on")]
    [InlineData("5 one consumed")]
    [InlineData("6 freight, then issue reversed")]
    [InlineData("7 freight, then transfer reversed")]
    [InlineData("8 freight credited")]
    [InlineData("10 returned output reversed")]
    public async Task On_PostgreSQL_the_worked_cases_have_their_amounts_whether_costing_kept_up_or_not(string name)
    {
        // [SCENARIO] COST100 and COST101 on PostgreSQL: costed after each booking, and all at the end by a new server.
        foreach (var keepsUp in new[] { true, false })
        {
            var x = Of(name);
            var database = await postgres.CreateDatabaseAsync();
            await using var server = await Server.StartAsync(database);
            await server.RunAsync([.. Givens(), .. GStockM2(), .. GivensOf(name)]);
            var before = await server.JournalAsync();
            if (keepsUp)
            {
                await server.RunAsync(x.Bookings);
            }
            else
            {
                foreach (var command in x.Bookings)
                {
                    await server.PostAsync(command);
                }

                await using var other = await Server.StartAsync(database);
                await other.CostAsync();
            }

            AssertCase(x, before, await server.JournalAsync());
            await AssertSettledAsync(server, database);
        }
    }

    [Fact]
    public async Task On_PostgreSQL_two_servers_share_a_late_cost_once()
    {
        // [SCENARIO] COST100, concurrency: two app servers cost case 4's move and its freight at the same time.
        var x = Of("4 one moved on");
        var database = await postgres.CreateDatabaseAsync();
        await using var one = await Server.StartAsync(database);
        await one.RunAsync([.. Givens(), .. GStockM2(), .. GivensOf("4 one moved on")]);
        var before = await one.JournalAsync();
        foreach (var command in x.Bookings)
        {
            await one.PostAsync(command);
        }

        await using var two = await Server.StartAsync(database);
        await Task.WhenAll(Task.Run(one.CostAsync, Ct), Task.Run(two.CostAsync, Ct));

        // What one of them left because the other was ahead comes with the events the other committed.
        await one.CostAsync();
        await two.CostAsync();
        AssertCase(x, before, await one.JournalAsync());
        await AssertSettledAsync(one, database);
    }

    [Fact]
    public async Task On_PostgreSQL_random_histories_have_the_balances_of_a_worker_that_kept_up()
    {
        // [PROPERTY] #923 on PostgreSQL: the histories of AverageLateCostPropertyTests, costing stopping where they say. The balances
        // are those of a company in memory that never stopped.
        var reached = 0;
        await AverageLateCostPropertyTests.AnyHistory.SampleAsync(
            async history =>
            {
                List<(Command? Command, bool Costing)> log = [];
                var (never, bookings) = AverageLateCostPropertyTests.Run(history, stops: false, log);
                reached += bookings.Reached ? 1 : 0;

                var database = await postgres.CreateDatabaseAsync();
                await using var server = await Server.StartAsync(database);
                await server.RunAsync([.. Givens(), .. GStockM2(), .. AverageLateCostPropertyTests.Bookings.Givens(history.OtherStock)]);
                var costing = true;
                foreach (var (command, starts) in log)
                {
                    if (command is null)
                    {
                        costing = starts;
                    }
                    else
                    {
                        await server.PostAsync(command);
                    }

                    if (costing)
                    {
                        await server.CostAsync();
                    }
                }

                await server.CostAsync();
                Assert.Equal(Balances(JournalOf(never)), Balances(await server.JournalAsync()));
                await AssertSettledAsync(server, database);
            },
            iter: Histories,
            threads: 1,
            print: AverageLateCostPropertyTests.Text);
        Assert.True(reached >= 1, "No history had goods leave and a late cost come while costing was behind.");
    }

    // --- books of before the fix (COST108) --------------------------------------------------------------------------------------

    /// <summary>
    /// A database exactly as the code before #923 left it: every kernel table after <see cref="BooksOfBefore"/>, costed, and
    /// <see cref="NotCostedBefore"/>, not costed, ran at 292d65e1 (schema 21).
    /// </summary>
    private Task<string> DatabaseOfBeforeAsync() => LoadAsync(postgres, Path.Combine("AverageLateCost", "Fixtures", "292d65e1-average-rests.json.gz"));

    [Fact]
    public async Task COST108_an_old_difference_stays_until_a_person_moves_it_and_later_costs_bring_only_their_own()
    {
        // [SCENARIO] COST108. 4000 has 24.00 for the 3 pieces issued (they cost 27.00): 1.00 of the rest is in SHOP, 2.00 in STORE.
        var database = await DatabaseOfBeforeAsync();
        await using var server = await Server.StartAsync(database);
        async Task<decimal[]> BooksAsync() =>
        [
            await server.BalanceAsync(InventoryAccount, new StockRef(W, Plant)), await server.BalanceAsync(InventoryAccount, new StockRef(W, Shop)),
            await server.BalanceAsync(InventoryAccount, new StockRef(W, Store)), await server.BalanceAsync(Adjustment),
        ];
        // PLANT has its 6.00 of the second freight from the invoice itself.
        var issued = await server.BalanceAsync(Adjustment);
        Assert.Equal([60.00m, 10.00m, 2.00m, issued], await BooksAsync());

        // New workers get every event again. Only the second freight is costed: SHOP's 2.00 is 1.00 for the piece there and 1.00
        // for the issued one; STORE's 2.00 is all for the two issued.
        await server.CostAsync();
        Assert.Equal([60.00m, 11.00m, 2.00m, issued + 3.00m], await BooksAsync());
        await AssertSettledAsync(server, database);

        // SHOP: the piece out at 11.00 and in again at the 10.00 it should cost. STORE: one piece in and out again, the rest goes along.
        await server.RunAsync(
            Issue(Dec(12), 1m), StockIn(Dec(12), Shop, RLine(W, 1m, 10.00m)), StockIn(Dec(12), Store, RLine(W, 1m, 10.00m)), Issue(Dec(12), 1m, Store));
        Assert.Equal([60.00m, 10.00m, 0m, issued + 6.00m], await BooksAsync());
        await AssertSettledAsync(server, database);
    }

    [Fact]
    public async Task COST108_an_old_value_without_stock_is_restated_by_a_method_change_and_given_back_by_its_reversal()
    {
        // [SCENARIO] COST108 and manufacturing.md E19, which now concerns old books only.
        var database = await DatabaseOfBeforeAsync();
        await using var server = await Server.StartAsync(database);
        await server.CostAsync();
        var store = new StockRef(W, Store);
        var issued = await server.BalanceAsync(Adjustment);

        await server.RunAsync(new ChangeCostingMethod(Id(), W, Dec(10), CostingMethod.Fifo, OpeningValueBasis.Carrying, null));
        Assert.Equal((0m, issued + 2.00m), (await server.BalanceAsync(InventoryAccount, store), await server.BalanceAsync(Adjustment)));

        await server.RunAsync(new ReverseCostingMethodChange(Id(), W, Dec(10)));
        Assert.Equal((2.00m, issued), (await server.BalanceAsync(InventoryAccount, store), await server.BalanceAsync(Adjustment)));
        await AssertSettledAsync(server, database);
    }
}
