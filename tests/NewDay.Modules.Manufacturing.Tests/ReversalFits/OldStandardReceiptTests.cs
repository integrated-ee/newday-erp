using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

/// <summary>
/// #922 beyond INV110–INV117 (docs/specs/inventory.md, "Reversal", erratum of 22 Dec 2026, points 3 and 5): standard goods that came in
/// before the posted line said what it moved into stock. Needs Docker.
/// </summary>
public sealed class OldStandardReceiptTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    [Theory]
    [InlineData(Kind.Receipt)]
    [InlineData(Kind.OpeningReceipt)]
    [InlineData(Kind.SalesReturn)]
    public async Task Standard_goods_that_came_in_before_the_change_at_the_limit_go_back_only_with_a_raised_one(Kind kind)
    {
        const int items = 6;
        var doc = new Doc(kind, new Ware(ItemTracking.None, CostingMethod.Standard), new Size(items, 1, 2));
        var database = await postgres.CreateDatabaseAsync();
        string holdings;
        Command reversal;
        int posting, reversed, reversedOld;
        await using (var kernel = await OpenAsync(database, 1_000_000))
        {
            foreach (var command in Givens().Concat(Before(doc)))
            {
                await OkAsync(kernel, command);
            }

            holdings = await HoldingsAsync(kernel);
            var before = await kernel.StreamsAsync(Ct);
            var posted = await OkAsync(kernel, Posting(doc));
            posting = Names(kernel.Catalog, before, posted).Count;
            reversal = Reversal(doc, posted);
            reversed = await NeededAsync(kernel, reversal);
        }

        await LeaveOutWhatWasMovedAsync(database);
        await using (var kernel = await OpenAsync(database, 1_000_000))
        {
            reversedOld = await NeededAsync(kernel, reversal);
        }

        // One movement row for each item, so the old document no longer fits under the limit that its posting just fits under.
        Assert.Equal(reversed + items, reversedOld);
        Assert.InRange(posting, reversed, reversedOld - 1);
        await using (var kernel = await OpenAsync(database, posting))
        {
            var (log, held) = ((await kernel.ReadLogAsync(Ct)).Count, await HoldingsAsync(kernel));
            var refused = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(reversal), Ct);
            Assert.False(refused.Committed);
            Assert.Equal(KernelErrorCodes.PlanTooLarge, Assert.Single(refused.Errors).Code);
            Assert.Equal((log, held), ((await kernel.ReadLogAsync(Ct)).Count, await HoldingsAsync(kernel)));
        }

        // The kernel may read one name for an order's document that its result does not list.
        await using var raised = await OpenAsync(database, reversedOld + 1);
        await OkAsync(raised, reversal);
        Assert.Equal(holdings, await HoldingsAsync(raised));
    }

    private static async Task<int> NeededAsync(PostgresKernel kernel, Command command)
    {
        var simulated = await kernel.SimulateAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        return Names(kernel.Catalog, await kernel.StreamsAsync(Ct), simulated).Count;
    }

    /// <summary>Gives every stored document the shape it had before the change: lines without the value they moved, in the event and in the state.</summary>
    private static async Task LeaveOutWhatWasMovedAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        foreach (var (table, column) in new[] { ("event", "data"), ("stream", "state") })
        {
            // The append-only tables refuse an update unless the triggers are off.
            await using var update = new NpgsqlCommand(
                $"""
                SET session_replication_role = replica;
                UPDATE {table} SET {column} = regexp_replace({column}::text, ', "movedValue": [0-9.]+', '', 'g')::jsonb WHERE {column}::text LIKE '%"movedValue"%';
                SET session_replication_role = origin;
                """,
                connection);
            Assert.True(await update.ExecuteNonQueryAsync(Ct) > 0, $"No {table} says what its lines moved.");
        }
    }
}
