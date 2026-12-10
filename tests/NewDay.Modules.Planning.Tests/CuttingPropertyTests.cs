using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>
/// MRP61 and the cut invariants of docs/specs/planning.md ("Invariants": Same state same plan, Conservation, Cut
/// feasibility, Priority, Pieces) over random cutting worlds (<see cref="CuttingWorld"/>): random lots, patterns of 1–3
/// pieces (a second scope item beside the planned one), demands and sourcing. The PostgreSQL form is
/// <see cref="CuttingPostgresTests"/>.
/// </summary>
public sealed class CuttingPropertyTests
{
    private const long Iterations = 60;

    internal static readonly string[] Read = [CuttingWorld.Cx, CuttingWorld.Cy];

    internal static InMemoryKernel WorldKernel(CuttingWorld world)
    {
        var k = BaseKernel();
        world.RunAsync(c => Task.FromResult(k.Execute(TestContexts.Default, CommandPlan.Of(c)))).GetAwaiter().GetResult();
        return k;
    }

    [Fact]
    public void MRP61_every_cut_fits_uses_whole_batches_never_spans_two_coils_and_respects_the_class_order()
    {
        // [SCENARIO] MRP61: the cut properties, and conservation (CutPlanAsync), on every world. Every world has demand of a
        // cut item, so some cut is made in each (the properties are never vacuous).
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var world = CuttingWorld.Generate(seed);
                var k = WorldKernel(world);
                var plan = CutPlanAsync(k, string.Join(',', Read)).GetAwaiter().GetResult();
                world.AssertCuts(plan);
                Assert.True(plan.Proposals.Any(p => Cuts(p).Length > 0) || plan.Rows.All(r => Num(r, "proposed") == 0m), $"Seed {seed}: a cut item is short but nothing is cut.\n{plan.CutWhole()}");
            },
            iter: Iterations);
    }

    [Fact]
    public void MRP61_the_replayed_kernel_gives_the_same_plan_cuts_and_basis()
    {
        // [SCENARIO] MRP61: "The replayed and PostgreSQL kernels give the same plan" (replay here; PostgreSQL in
        // CuttingPostgresTests). Same state, same plan: reading twice gives the same plan too.
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var world = CuttingWorld.Generate(seed);
                var k = WorldKernel(world);
                var live = CutPlanAsync(k, string.Join(',', Read)).GetAwaiter().GetResult();
                var again = CutPlanAsync(k, string.Join(',', Read)).GetAwaiter().GetResult();
                var replayed = CutPlanAsync(k.Replay(), string.Join(',', Read)).GetAwaiter().GetResult();
                Assert.Equal(live.Basis, again.Basis);
                Assert.Equal(live.CutWhole(), again.CutWhole());
                Assert.Equal(live.Basis, replayed.Basis);
                Assert.Equal(live.CutWhole(), replayed.CutWhole());
            },
            iter: 20);
    }

    [Fact]
    public void MRP61_reading_one_item_cuts_the_same_way_whatever_the_order_of_the_top_items()
    {
        // Decision 7: the planning order is fixed (longest ℓ, then item number), not the order of itemNo in the read.
        Gen.Int[1, int.MaxValue].Sample(
            seed =>
            {
                var world = CuttingWorld.Generate(seed);
                var k = WorldKernel(world);
                var forward = CutPlanAsync(k, $"{CuttingWorld.Cx},{CuttingWorld.Cy}").GetAwaiter().GetResult();
                var backward = CutPlanAsync(k, $"{CuttingWorld.Cy},{CuttingWorld.Cx}").GetAwaiter().GetResult();
                Assert.Equal(forward.CutWhole(), backward.CutWhole());
            },
            iter: 20);
    }

    [Fact]
    public async Task MRP61_a_read_writes_nothing()
    {
        // "No writes": a plan with cuts leaves the log, the journal and every state as they were.
        var world = CuttingWorld.Generate(61);
        var k = WorldKernel(world);
        var log = k.Log.Count;
        var journal = k.Journal.Count;
        var streams = k.Streams().ToDictionary(s => s.Key.ToString(), s => s.Value.Version, StringComparer.Ordinal);

        await CutPlanAsync(k, string.Join(',', Read));
        await QueryAllAsync(k, PlanningReadNames.Proposals, Filters(string.Join(',', Read), AsOf));

        Assert.Equal(log, k.Log.Count);
        Assert.Equal(journal, k.Journal.Count);
        Assert.Equal(streams, k.Streams().ToDictionary(s => s.Key.ToString(), s => s.Value.Version, StringComparer.Ordinal));
    }

    [Theory]
    [InlineData("15", null, "3", 5)]
    [InlineData("60", 30, "4", 14)]
    [InlineData("52.5", 30, "2.1", 24)]
    [InlineData("40", 25, "2.5", 16)]
    [InlineData("20", 25, "3", 6)]
    public void MRP61_the_virtual_coil_bound_of_the_test_is_per_coil(string quantity, int? nominal, string ell, int expected)
    {
        // The test's own arithmetic: coils of the nominal length, the last one shorter; batches are counted per coil.
        Assert.Equal(expected, CuttingWorld.VirtualBatches(Num(quantity), nominal, Num(ell)));
    }
}
