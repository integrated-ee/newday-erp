using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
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
        // Exact, except for a known fault, #1066: see AssertSameBalances. About 1 of 500 histories has it, so more than 2 of 40 would be something else.
        var cents = 0;
        ReversedOutputHistory.Steps.Sample(
            all =>
            {
                KitStep[] steps = [.. all.Where(s => s.Op != KitOp.ToggleProduction)];
                var world = new CostWorld.Memory();
                var never = new ReversedOutputHistory(new CostWorld.Memory()).Run(steps);
                var behind = new ReversedOutputHistory(world).Run([new KitStep(KitOp.ToggleProduction, 0, 0, 0), .. steps]);

                behind.AssertAtRest();
                AssertSameBalances(never.Balances(), behind.Balances(), PartOfACostlierLayerTaken(world));
                cents += never.Balances().SequenceEqual(behind.Balances()) ? 0 : 1;
            },
            iter: 40,
            threads: 1,
            print: Print);
        Assert.InRange(cents, 0, 2);
    }

    [Fact]
    public void The_cent_of_1066_is_the_only_difference_that_passes()
    {
        string[] never = ["1530  KIT/PLANT  4.80", "1530  KIT/SHOP  14.36", "4010   customer:C1 7.00"];
        string[] cent = ["1530  KIT/PLANT  4.79", "1530  KIT/SHOP  14.37", "4010   customer:C1 7.00"];
        AssertSameBalances(never, never, partTaken: false);
        AssertSameBalances(never, cent, partTaken: true);

        // The same cent where no part of a FIFO layer with a later cost was taken; two cents; a cent that is nowhere else.
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameBalances(never, cent, partTaken: false));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameBalances(never, ["1530  KIT/PLANT  4.78", "1530  KIT/SHOP  14.38", never[2]], partTaken: true));
        Assert.ThrowsAny<Xunit.Sdk.XunitException>(() => AssertSameBalances(never, [cent[0], .. never[1..]], partTaken: true));
    }

    /// <summary>
    /// The same balances. #1066, an open fault and no rule: a part taken from a FIFO layer with a later cost has its cost rounded in two pieces, before the
    /// later cost and for it, so a cent can depend on when costing ran. So, only if such a part was taken, a balance may differ by one cent, and what
    /// differs adds up to 0. To be exact again when #1066 is done.
    /// </summary>
    private static void AssertSameBalances(string[] never, string[] behind, bool partTaken)
    {
        if (!partTaken)
        {
            Assert.Equal(never, behind);
            return;
        }

        var (one, other) = (Amounts(never), Amounts(behind));
        var differences = one.Keys.Union(other.Keys).Select(k => (Key: k, Amount: other.GetValueOrDefault(k) - one.GetValueOrDefault(k))).Where(d => d.Amount != 0m).ToArray();
        Assert.All(differences, d => Assert.InRange(d.Amount, -0.01m, 0.01m));
        Assert.Equal(0m, differences.Sum(d => d.Amount));

        static Dictionary<string, decimal> Amounts(string[] balances) =>
            balances.ToDictionary(b => b[..b.LastIndexOf(' ')], b => decimal.Parse(b[(b.LastIndexOf(' ') + 1)..], System.Globalization.CultureInfo.InvariantCulture), StringComparer.Ordinal);
    }

    /// <summary>Whether something took a part, not all, of a layer that got a later cost.</summary>
    private static bool PartOfACostlierLayerTaken(CostWorld.Memory world)
    {
        var states = world.Streams().Values.Select(s => s.State).ToArray();
        var layers = states.OfType<CostLayerState>().Where(l => l.Revaluation != 0m).ToDictionary(l => (l.ItemNo, l.LocationCode, l.Version, l.Line));
        return states.OfType<CostTakeState>().Any(t => layers.TryGetValue((t.ItemNo, t.LocationCode, t.LayerVersion, t.LayerLine), out var layer) && t.Quantity < layer.QuantityIn);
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
