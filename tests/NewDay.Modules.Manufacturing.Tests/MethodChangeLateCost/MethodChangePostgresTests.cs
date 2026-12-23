using CsCheck;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost.MethodChangeKit;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.MethodChangeLateCost;

/// <summary>#932 on PostgreSQL 17: the workers over the committed log, and books that the code before the fix wrote. Needs Docker.</summary>
public sealed class MethodChangePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    internal const string BooksFile = "f2506c3-late-cost-after-change.json.gz";
    private const int Histories = 6;

    [Theory]
    [InlineData("1 nothing else")]
    [InlineData("2 one issued before the change")]
    [InlineData("3 two issued at PLANT, then freight")]
    [InlineData("4 freight, then sent back")]
    [InlineData("5 freight credited")]
    [InlineData("6 rule 1, price difference")]
    [InlineData("7 other stock, issued before and after")]
    [InlineData("8 freight, then issue reversed")]
    [InlineData("9 fifo")]
    [InlineData("10 fifo")]
    [InlineData("11 fifo, some came back before the change")]
    [InlineData("12 fifo, two transfers")]
    [InlineData("13 freight, then sent back after some were issued")]
    public async Task On_PostgreSQL_the_worked_cases_have_their_amounts_whether_costing_kept_up_or_not(string name)
    {
        // [SCENARIO] COST124 and COST125 on PostgreSQL: costed after each booking, and all after the change at the end by a new server.
        foreach (var keepsUp in new[] { true, false })
        {
            var x = MethodChangeKit.Of(name);
            var after = Array.FindIndex(x.Bookings, b => b is ChangeCostingMethod) + 1;
            var database = await postgres.CreateDatabaseAsync();
            await using var server = await Server.StartAsync(database);
            await server.RunAsync([.. Givens(), .. GStockM2(), .. MethodChangeKit.GivensOf(name)]);
            var before = await server.JournalAsync();
            await server.RunAsync(keepsUp ? x.Bookings : x.Bookings[..after]);
            if (!keepsUp)
            {
                foreach (var command in x.Bookings[after..])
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
        // [SCENARIO] COST124, concurrency: two app servers cost PLANT's freight and SHOP's part of it at the same time.
        var x = MethodChangeKit.Of("2 one issued before the change");
        var database = await postgres.CreateDatabaseAsync();
        await using var one = await Server.StartAsync(database);
        await one.RunAsync([.. Givens(), .. GStockM2(), .. MethodChangeKit.GivensOf("2 one issued before the change")]);
        var before = await one.JournalAsync();
        await one.RunAsync(x.Bookings[..^1]);
        await one.PostAsync(x.Bookings[^1]);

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
        // [PROPERTY] COST133 on PostgreSQL: the histories of MethodChangePropertyTests, costing stopping where they say. The balances are
        // those of a company in memory that never stopped, which that property holds to the rule.
        await MethodChangePropertyTests.AnyHistory.SampleAsync(
            async history =>
            {
                var (never, lines) = MethodChangePropertyTests.Book(history);
                var database = await postgres.CreateDatabaseAsync();
                await using var server = await Server.StartAsync(database);
                await server.RunAsync([.. Givens(), .. GStockM2(), .. Widgets()]);
                var costing = true;
                foreach (var line in lines)
                {
                    costing = line.Command is null ? line.Starts : costing;
                    if (line.Command is { } command)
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
            print: MethodChangePropertyTests.Text);
    }

    // --- books of before the fix (COST130) --------------------------------------------------------------------------------------

    /// <summary>Case 1 as the code before the fix left it, all 10.00 of the freight on 4020, and a second freight that nothing has costed.</summary>
    internal static Command[] BooksOfBefore() => [.. Widgets(), Move(Plant, Shop, Nov(28), 2m), ToFifo(Nov(29)), Freight(Dec(5))];

    internal static Command NotCostedBefore() => Freight(Dec(9), "F-2");

    [Fact]
    public async Task COST130_an_old_late_cost_stays_on_4020_and_a_person_corrects_what_its_credit_takes_out_of_the_stock()
    {
        // [SCENARIO] COST130. <c>Fixtures/f2506c3-late-cost-after-change.json.gz</c> holds every kernel table after
        // <see cref="BooksOfBefore"/>, costed, and <see cref="NotCostedBefore"/>, not costed, ran at f2506c3 (schema 21).
        var database = await LoadAsync(postgres, Path.Combine("MethodChangeLateCost", "Fixtures", BooksFile));
        await using var server = await Server.StartAsync(database);
        async Task<decimal[]> BooksAsync() =>
            [await server.BalanceAsync(InventoryAccount, new StockRef(W, Plant)), await server.BalanceAsync(InventoryAccount, new StockRef(W, Shop)), await server.BalanceAsync(PriceDifference)];
        Assert.Equal([64.00m, 16.00m, 20.00m], await BooksAsync());

        // New workers get every event again. Only the second freight is costed, by the new rule.
        await server.CostAsync();
        Assert.Equal([72.00m, 18.00m, 10.00m], await BooksAsync());
        await AssertSettledAsync(server, database);

        // The credit of the first freight is shared by the new rule, although that freight never reached the stock: 10.00 too low.
        await server.RunAsync(FreightCredit(Dec(12)));
        Assert.Equal([64.00m, 16.00m, 10.00m], await BooksAsync());

        // A person issues the units and receives them at the 9.00 they should cost, both against 4020.
        foreach (var (location, pieces) in new[] { (Plant, 8m), (Shop, 2m) })
        {
            await server.RunAsync(
                StockOut(Dec(13), location, new StockIssueLine(W, pieces, OffsetAccount: PriceDifference)), StockIn(Dec(13), location, RLine(W, pieces, 9.00m, offset: PriceDifference)));
        }

        Assert.Equal([72.00m, 18.00m, 0m], await BooksAsync());
        await AssertSettledAsync(server, database);
    }
}
