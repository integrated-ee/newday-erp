using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.PiecesLeftKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>COST144 (#1069) on PostgreSQL 17, with the workers over the committed log. Every test makes its own database. Needs Docker.</summary>
public sealed class PiecesLeftPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    [Theory]
    [InlineData("1 transfer reversed, no stock left", false)]
    [InlineData("1 transfer reversed, no stock left", true)]
    [InlineData("3 transfer reversed, one piece left", false)]
    [InlineData("3 transfer reversed, one piece left", true)]
    [InlineData("9 one of two returns reversed, two pieces left", false)]
    [InlineData("9 one of two returns reversed, two pieces left", true)]
    public async Task On_PostgreSQL_the_cases_have_their_amounts_whether_costing_kept_up_or_not(string name, bool lateCostFirst)
    {
        // [SCENARIO] COST144 on PostgreSQL: costed after each booking, and all at the end by a new server.
        foreach (var keepsUp in new[] { true, false })
        {
            var x = Of(name, lateCostFirst, oneDay: false);
            var database = await postgres.CreateDatabaseAsync();
            await using var server = await Server.StartAsync(database);
            await server.RunAsync([.. Givens(), .. GStockM2(), .. x.Givens]);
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

            Assert.Equal(x.Result, AmountsOf(before, await server.JournalAsync()));
            await AssertSettledAsync(server, database);
        }
    }
}
