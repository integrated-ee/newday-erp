using System.Globalization;
using System.IO.Compression;
using System.Text;
using NewDay.Architecture.Tests;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// PX106b (docs/specs/planning-extensions.md X3, errata PXE34 and PXE39): PX106 on the resize path. With no binding record,
/// the plans of <see cref="X3ResizeWorld"/> seeds 1–300, where the material's own sale joins a supply the cut step created
/// (PE32(o)) and a co-product material's order multiple does not line up with its output per batch, are byte-identical to
/// the planner before X3 and to a planner that calls each slot's initial function directly.
/// <para>
/// The golden data <c>Golden/px106b-resize-pre-x3.txt.gz</c> was produced by origin/main at 8fa0e99d (no X3), in a separate
/// worktree with this file and <see cref="X3ResizeWorld"/> copied in, every slot unbound; the test author never read the
/// implementation. REGENERATING: only on a pre-X3 tree,
/// <c>NEWDAY_UPDATE_PX106B_GOLDEN=1 dotnet test tests/NewDay.Modules.Planning.Tests --filter PX106b_golden</c>; it refuses
/// once Planning declares a fifth slot. CI never sets the variable.
/// </para>
/// </summary>
public sealed class CutRuleResizeGoldenTests
{
    public const string UpdateVariable = "NEWDAY_UPDATE_PX106B_GOLDEN";

    public const int Seeds = 300;

    private static string GoldenPath => Path.Combine(Repo.Root, "tests", "NewDay.Modules.Planning.Tests", "CutRules", "Golden", "px106b-resize-pre-x3.txt.gz");

    private static string Canonical(InMemoryKernel kernel, X3ResizeWorld world, bool session) =>
        KernelJson.Canonical(PlanningReads.PlanAsync(
            session ? RuleScope(kernel) : ScopeOf(kernel, AsOf),
            new PlanRequest(Plant, world.Items.Split(','), AsOf),
            PlanningKit.Ct).GetAwaiter().GetResult());

    private static Dictionary<int, string> Golden()
    {
        Assert.True(File.Exists(GoldenPath), $"The PX106b golden data is missing: {GoldenPath}.");
        var golden = new Dictionary<int, string>();
        using var file = File.OpenRead(GoldenPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var tab = line.IndexOf('\t', StringComparison.Ordinal);
            golden.Add(int.Parse(line[..tab], CultureInfo.InvariantCulture), line[(tab + 1)..]);
        }

        return golden;
    }

    [Fact]
    public void PX106b_golden_with_no_binding_every_resize_plan_is_byte_identical_to_the_pre_X3_planner_and_to_the_direct_initial_functions()
    {
        // [INVARIANT] PX106 (b) on the resize path (PXE39), 300 fixed seeds, and (a) on each.
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Regenerate();
        }

        var golden = Golden();
        Assert.Equal(Seeds, golden.Count);
        var failures = new List<string>();
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = X3ResizeWorld.Generate(seed);
            var kernel = world.Kernel();
            var direct = Canonical(kernel, world, session: false);
            var session = Canonical(kernel, world, session: true);
            if (direct != golden[seed])
            {
                failures.Add($"Seed {seed} {world.Numbers}, no session: {Diff(golden[seed], direct)}");
            }

            if (session != direct)
            {
                failures.Add($"Seed {seed} {world.Numbers}, session vs direct: {Diff(direct, session)}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} differences from the pre-X3 planner (PX106b):\n" + string.Join("\n", failures.Take(10)));
    }

    [Fact]
    public void PX106b_golden_the_generator_resizes_cut_supplies_and_mixes_multiples_with_co_product_batches()
    {
        // [INVARIANT] PX106b's generator requirements, so the golden comparison is never vacuous: a supply the cut step
        // created is joined by the material's own sale (a resize, PE32(o)) in many worlds, for produced co-product supplies
        // whose multiple does not line up with the output per batch and for purchased ones.
        var golden = Golden();
        int joined = 0, joinedProduced = 0, misaligned = 0, joinedPurchased = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = X3ResizeWorld.Generate(seed);
            var n = world.Numbers;
            if (!n.MaterialPurchased && n.Multiple > 0m && n.Multiple % n.OutputPerBatch != 0m)
            {
                misaligned++;
            }

            var plan = System.Text.Json.Nodes.JsonNode.Parse(golden[seed])!.AsObject();
            var proposals = Arr(plan, "proposals");
            var drawn = proposals.SelectMany(p => Arr(p, "cuts")).Select(c => Opt(c, "proposalId")).Where(id => id is not null).ToHashSet(StringComparer.Ordinal);
            var resized = proposals.Where(p => drawn.Contains(Txt(p, "id")) && Arr(p, "pegging").Any(g => Txt(g, "document").StartsWith("SO-", StringComparison.Ordinal))).ToArray();
            if (resized.Length > 0)
            {
                joined++;
            }

            if (resized.Any(p => Txt(p, "kind") == "production"))
            {
                joinedProduced++;
            }

            if (resized.Any(p => Txt(p, "kind") == "purchase"))
            {
                joinedPurchased++;
            }
        }

        Assert.True(joined >= Seeds / 3, $"A cut supply joined by the material's own sale in {joined} of {Seeds} worlds.");
        Assert.True(joinedProduced >= Seeds / 5, $"A produced cut supply joined in {joinedProduced} of {Seeds} worlds.");
        Assert.True(joinedPurchased >= Seeds / 20, $"A purchased cut supply joined in {joinedPurchased} of {Seeds} worlds.");
        Assert.True(misaligned >= Seeds / 4, $"A co-product multiple not lining up with the output per batch in {misaligned} of {Seeds} worlds.");
    }

    [Fact]
    public async Task PX106b_unbound_a_co_product_cut_supply_joined_by_its_own_sale_is_250_as_before_X3()
    {
        // [SCENARIO] PXE39's numbers: RZ-M produced, 25 per batch, multiple 60, coil 60; CZ Z1 with ℓ 35, n 1, 3 pieces.
        // Creation: 3 coils (180) → multiple 180 → 8 batches, 200; 105 cut, 95 left. RZ-M's own sale of 100 on the cut's
        // start joins: 205 served → 4 coils (240) → multiple 240 → 10 batches, 250. The pre-X3 planner gives the same.
        var world = X3ResizeWorld.Of(0, new X3ResizeNumbers(25m, 60m, 60m, null, 35m, 1, 5, 3m, 100m, 0));
        var k = world.Kernel();

        var plan = await CutPlanAsync(k, world.Items);

        Assert.Equal(
        [
            "P-1 production RZ-M 1 q=250 batches=10 excess=45 start 2026-12-18 due 2026-12-20 for [P-2/1 105, SO-2/1 100]",
            "P-2 production CZ Z1 q=3 batches=3 excess=0 start 2026-12-20 due 2026-12-21 for [SO-1/1 3]",
            "P-3 purchase RAW-R Tarnija OÜ 4 EUR q=10 excess=0 order 2026-12-15 due 2026-12-18 for [P-1/1 10]",
        ], plan.AllProposals);
        Assert.Equal(["P-1 purchase b=3 used=105 left=95"], plan.Proposals.SelectMany(Cuts).Select(CutLeftText));
        Assert.Equal(KernelJson.Canonical(await PlanningReads.PlanAsync(ScopeOf(k, AsOf), new PlanRequest(Plant, world.Items.Split(','), AsOf), PlanningKit.Ct)), Canonical(k, world, session: true));
    }

    private static string Diff(string expected, string actual)
    {
        var i = 0;
        while (i < expected.Length && i < actual.Length && expected[i] == actual[i])
        {
            i++;
        }

        var from = Math.Max(0, i - 80);
        return $"first difference at {i}:\n  expected …{expected[from..Math.Min(expected.Length, i + 120)]}\n  actual   …{actual[from..Math.Min(actual.Length, i + 120)]}";
    }

    private static void Regenerate()
    {
        Assert.True(
            PlanningRules.Slots.Count == 4,
            "PX106b's golden data is the pre-X3 planner's output. Planning now declares more than four slots, so regenerating would record the implementation under test. Generate it on a pre-X3 tree instead.");
        var text = new StringBuilder();
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = X3ResizeWorld.Generate(seed);
            var first = Canonical(world.Kernel(), world, session: false);
            var again = Canonical(X3ResizeWorld.Generate(seed).Kernel(), world, session: false);
            Assert.True(first == again, $"Seed {seed} is not deterministic across kernels: {Diff(first, again)}");
            text.Append(seed.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(first).Append('\n');
        }

        Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
        using var file = File.Create(GoldenPath);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(new UTF8Encoding(false).GetBytes(text.ToString()));
    }
}
