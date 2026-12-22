using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReversedOutput;

/// <summary>
/// #910, MF364 on random histories (<see cref="ReversedOutputHistory"/>): the workers come to rest within a bounded number of
/// rounds whatever was reversed, and what must hold then holds.
/// </summary>
public sealed class ReversedOutputPropertyTests(ITestOutputHelper output)
{
    private const int Histories = 100;

    [Fact]
    public void Property_the_workers_come_to_rest_after_every_history_and_the_balances_add_up()
    {
        // [PROPERTY] MF364 in memory. After each step both workers rest within 10 rounds, 2 more for each transfer and each
        // reversed shipment, consumption and output so far. At the end every order is closed: every entry sums to zero, stock
        // accounts equal the layers, WIP is 0.00, 4059 holds per order what its reversals' units cost less what was posted, and
        // a second run commits nothing.
        var (took, differs, back, rounds, events) = (0, 0, 0, 0, 0);

        ReversedOutputHistory.Steps.Sample(
            steps =>
            {
                var memory = new CostWorld.Memory();
                var history = new ReversedOutputHistory(memory).Run(steps);
                var seen = history.AssertAtRest();
                history.AssertASecondRunPostsNothing();
                ReplayAssert.RebuildsIdenticalState(memory.Kernel);
                took += seen.FromGoodKits ? 1 : 0;
                differs += seen.Difference ? 1 : 0;
                back += seen.LaterCostBack ? 1 : 0;
                rounds = Math.Max(rounds, history.MostRounds);
                events = Math.Max(events, memory.MostEvents);
            },
            iter: Histories,
            threads: 1,
            print: Print);

        output.WriteLine($"Of {Histories}: {took} reversed an output from kits of a good one, {differs} ended with a cost difference, {back} got kits back with a later cost; at most {rounds} rounds and {events} events.");

        // Not vacuous, with room to spare: of 100 histories 72 took from good kits, 71 ended with a difference and 45 got kits back
        // with a later cost (#911) when these limits were set.
        Assert.True(took >= Histories * 4 / 10, $"Only {took} histories reversed an output from the kits of a good one.");
        Assert.True(differs >= Histories * 3 / 10, $"Only {differs} histories ended with a cost difference.");
        Assert.True(back >= Histories * 2 / 10, $"Only {back} histories got kits back with a later cost.");
    }

    [Fact]
    public void Property_a_production_worker_that_was_behind_ends_with_the_same_balances()
    {
        // [PROPERTY] MF364, independence of timing: the production worker works off everything at the end, or never stops.
        ReversedOutputHistory.Steps.Sample(
            all =>
            {
                KitStep[] steps = [.. all.Where(s => s.Op != KitOp.ToggleProduction)];
                var never = new ReversedOutputHistory(new CostWorld.Memory()).Run(steps);
                var behind = new ReversedOutputHistory(new CostWorld.Memory()).Run([new KitStep(KitOp.ToggleProduction, 0, 0, 0), .. steps]);

                behind.AssertAtRest();
                Assert.Equal(never.Balances(), behind.Balances());
            },
            iter: 40,
            threads: 1,
            print: Print);
    }

    private static string Print(KitStep[] steps) => string.Join("\n", steps.Select(s => s.ToString()));

    /// <summary>The same on PostgreSQL 17. Every history makes its own database. Needs Docker.</summary>
    public sealed class OnPostgres(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
    {
        [Fact]
        public void Property_on_PostgreSQL_the_workers_come_to_rest_with_the_balances_of_the_memory_kernel()
        {
            // [PROPERTY] MF364 on PostgreSQL, against the same history in memory.
            ReversedOutputHistory.Steps.Sample(
                steps =>
                {
                    var pg = PostgresKernel.CreateAsync(postgres.CreateDatabaseAsync().GetAwaiter().GetResult(), TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct).GetAwaiter().GetResult();
                    try
                    {
                        var stored = new ReversedOutputHistory(new CostWorld.Postgres(pg)).Run(steps);
                        stored.AssertAtRest();
                        stored.AssertASecondRunPostsNothing();
                        Assert.Equal(new ReversedOutputHistory(new CostWorld.Memory()).Run(steps).Balances(), stored.Balances());
                    }
                    finally
                    {
                        pg.DisposeAsync().AsTask().GetAwaiter().GetResult();
                    }
                },
                iter: 6,
                threads: 1,
                print: Print);
        }
    }
}
