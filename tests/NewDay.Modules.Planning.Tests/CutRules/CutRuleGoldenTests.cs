using System.Globalization;
using System.IO.Compression;
using System.Text;
using NewDay.Architecture.Tests;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>
/// PX106 (docs/specs/planning-extensions.md X3, "Invariants"): no binding, no change, cut plans included. With no binding
/// record the read returns byte-identical rows, proposals, cuts, warnings and basis (a) to a planner that calls each
/// slot's initial function directly (a read scope without a rule session) and (b) to the planner before X3.
/// <para>
/// The oracle of (b) is golden data, not a copy of code (erratum PXE34): the canonical JSON of the plan of
/// <see cref="X3World"/> seeds 1–300, produced by the pre-X3 planner (the branch base 606fb58f, with
/// <c>planning.cut-candidate-order</c> not yet declared) and committed in <c>Golden/px106-pre-x3.txt.gz</c> (gzip; 2.3 MB as text), one
/// line per seed: the seed, a tab, the canonical JSON. The test author never read the implementation; the planner made the data.
/// </para>
/// <para>
/// REGENERATING: <c>NEWDAY_UPDATE_PX106_GOLDEN=1 dotnet test tests/NewDay.Modules.Planning.Tests --filter PX106_golden</c>
/// rewrites the file. It refuses once Planning declares a fifth slot (X3 is in): from then on the golden data is the
/// reference, and regenerating it from the implementation under test would make the test prove nothing. CI never sets
/// the variable.
/// </para>
/// </summary>
public sealed class CutRuleGoldenTests
{
    public const string UpdateVariable = "NEWDAY_UPDATE_PX106_GOLDEN";

    public const int Seeds = 300;

    private static string GoldenPath => Path.Combine(Repo.Root, "tests", "NewDay.Modules.Planning.Tests", "CutRules", "Golden", "px106-pre-x3.txt.gz");

    /// <summary>The canonical plan of a world's cut items, read with or without the company's rule session.</summary>
    internal static string Canonical(InMemoryKernel kernel, X3World world, bool session) =>
        KernelJson.Canonical(PlanningReads.PlanAsync(
            session ? RuleScope(kernel) : ScopeOf(kernel, AsOf),
            new PlanRequest(Plant, world.Items.Split(','), AsOf),
            PlanningKit.Ct).GetAwaiter().GetResult());

    internal static IReadOnlyDictionary<int, string> Golden()
    {
        Assert.True(File.Exists(GoldenPath), $"The PX106 golden data is missing: {GoldenPath}.");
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
    public void PX106_golden_with_no_binding_every_cut_plan_is_byte_identical_to_the_pre_X3_planner_and_to_the_direct_initial_functions()
    {
        // [INVARIANT] PX106 (b) on 300 fixed seeds, and (a) on each: without a session (each slot's initial function) and
        // with the company's session and no binding record.
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Regenerate();
        }

        var golden = Golden();
        Assert.Equal(Seeds, golden.Count);
        var failures = new List<string>();
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = X3World.Generate(seed);
            var kernel = world.Kernel();
            var direct = Canonical(kernel, world, session: false);
            var session = Canonical(kernel, world, session: true);
            if (direct != golden[seed])
            {
                failures.Add($"Seed {seed}, no session: {Diff(golden[seed], direct)}");
            }

            if (session != direct)
            {
                failures.Add($"Seed {seed}, session vs direct: {Diff(direct, session)}");
            }
        }

        Assert.True(failures.Count == 0, $"{failures.Count} differences from the pre-X3 planner (PX106):\n" + string.Join("\n", failures.Take(10)));
    }

    [Fact]
    public void PX106_golden_the_generator_makes_joins_several_versions_per_alternative_and_short_pieces_with_round6_ties()
    {
        // [INVARIANT] PX106's generator requirements, so the golden comparison is never vacuous: ℓ ÷ n < 0.5 everywhere;
        // several sourcing versions per alternative; cut-step purchases in most worlds; joins inside the batching window
        // (a cut proposal serving two or more demands); and worlds where two different version costs give the same
        // six-decimal cost per unit.
        var golden = Golden();
        int severalVersions = 0, ties = 0, joins = 0, cutPurchases = 0, produced = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = X3World.Generate(seed);
            Assert.All(world.Alternatives, a => Assert.True(a.PieceLengthPerUnit < 0.5m, $"Seed {seed}: {a} has ℓ ÷ n ≥ 0.5."));
            if (world.Alternatives.Any(a => world.Versions.Count(v => v.Item == a.Input) >= 2))
            {
                severalVersions++;
            }

            if (HasRound6Tie(world))
            {
                ties++;
            }

            var plan = System.Text.Json.Nodes.JsonNode.Parse(golden[seed])!.AsObject();
            var proposals = Arr(plan, "proposals");
            if (proposals.Any(p => Arr(p, "cuts").Length > 0 && Arr(p, "pegging").Length >= 2))
            {
                joins++;
            }

            if (proposals.Any(p => Txt(p, "kind") == "purchase" && Txt(p, "itemNo").StartsWith("MAT-", StringComparison.Ordinal)))
            {
                cutPurchases++;
            }

            if (proposals.Any(p => Txt(p, "kind") == "production" && Txt(p, "itemNo") == X3World.Mat3))
            {
                produced++;
            }
        }

        Assert.True(severalVersions >= Seeds * 9 / 10, $"Several versions per alternative in {severalVersions} of {Seeds} worlds.");
        Assert.True(ties >= Seeds / 20, $"Round6 ties of different costs in {ties} of {Seeds} worlds.");
        Assert.True(joins >= Seeds / 5, $"Joins inside the batching window in {joins} of {Seeds} worlds.");
        Assert.True(cutPurchases >= Seeds / 2, $"Cut-step purchases in {cutPurchases} of {Seeds} worlds.");
        Assert.True(produced >= 1, $"Cut-step production supply in {produced} of {Seeds} worlds.");
    }

    /// <summary>Two versions of an alternative's input with different costs whose round6 cost per unit is the same.</summary>
    private static bool HasRound6Tie(X3World world)
    {
        static decimal R6(decimal x) => Math.Round(x, 6, MidpointRounding.AwayFromZero);
        foreach (var a in world.Alternatives)
        {
            var o = world.Hours[a.Item] * 30.00m;
            var costs = world.Versions.Where(v => v.Item == a.Input)
                .Select(v => v.Currency == "EUR" ? R6(v.Price) : R6(v.Price * UsdDec1))
                .Distinct().ToArray();
            var perUnit = costs.Select(c => R6(((c * a.PieceLength) + o) / a.Count)).ToArray();
            if (perUnit.Distinct().Count() < costs.Length)
            {
                return true;
            }
        }

        return false;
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
            "PX106's golden data is the pre-X3 planner's output. Planning now declares more than four slots, so regenerating would record the implementation under test. Restore the file from git instead.");
        var text = new StringBuilder();
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = X3World.Generate(seed);
            var kernel = world.Kernel();
            var first = Canonical(kernel, world, session: false);
            var again = Canonical(X3World.Generate(seed).Kernel(), world, session: false);
            Assert.True(first == again, $"Seed {seed} is not deterministic across kernels: {Diff(first, again)}");
            text.Append(seed.ToString(CultureInfo.InvariantCulture)).Append('\t').Append(first).Append('\n');
        }

        Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
        using var file = File.Create(GoldenPath);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(new UTF8Encoding(false).GetBytes(text.ToString()));
    }
}
