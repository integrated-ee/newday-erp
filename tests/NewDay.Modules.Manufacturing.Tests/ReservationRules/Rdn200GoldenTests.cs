using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// RDN200 (docs/specs/reservation-due-date-numbering-rules.md, Invariants): no binding, no change. With no binding record
/// and no refinement, every command of a generated world gives the same <c>production.material-reserved</c> and
/// <c>stock.reservation-changed</c> events, compared as canonical JSON after removing <c>rule</c> when null, the same
/// refusals, and for every release, reopen and change the same read set plus at most
/// <c>rule-binding/{company}:manufacturing.reserve-material@0</c>.
/// <para>
/// The oracle is golden data, not a copy of code (as BER100): the test author ran today's commands as a black box on
/// <see cref="ReservationWorlds"/> seeds 1–300 on the branch base (main 97c4ff59, before any Manufacturing change) and
/// committed one line per command in <c>Golden/rdn200-pre-549.txt.gz</c> (gzip): the seed, a tab, the command's index in
/// the world, a tab, the JSON record. The test author never read the reservation code; the commands made the data.
/// </para>
/// <para>
/// CULTURE (#828): a read set names the values a command read, and a record's <c>ToString()</c> writes dates and numbers in
/// the current culture. The file was recorded where dates are <c>dd.MM.yyyy</c>, so the comparison failed on every machine
/// that writes them otherwise. The text is now always in <see cref="TextCulture"/>. In the file only the period's
/// <c>Start</c> and <c>End</c> (943 of each) were rewritten, as <c>yyyy-MM-dd</c>; the rest is as recorded before #549.
/// </para>
/// <para>
/// REGENERATING: <c>NEWDAY_UPDATE_RDN200_GOLDEN=1 dotnet test tests/NewDay.Modules.Manufacturing.Tests --filter RDN200_golden</c>
/// rewrites the file. It refuses once Manufacturing declares <c>manufacturing.reserve-material</c>: from then on the golden
/// data is the reference, and regenerating it from the implementation under test would prove nothing. CI never sets the
/// variable.
/// </para>
/// </summary>
public sealed class Rdn200GoldenTests
{
    public const string UpdateVariable = "NEWDAY_UPDATE_RDN200_GOLDEN";

    public const int Seeds = 300;

    private const string Slot = PendingReservation.SlotName;

    private static readonly string[] Recorded = ["production.material-reserved", "stock.reservation-changed"];

    /// <summary>The culture of a read set's text (#828): the invariant one with ISO dates, whatever the machine's culture is.</summary>
    private static readonly CultureInfo TextCulture = new(string.Empty) { DateTimeFormat = { ShortDatePattern = "yyyy-MM-dd" } };

    private static string GoldenPath => Path.Combine(RepoRoot(), "tests", "NewDay.Modules.Manufacturing.Tests", "ReservationRules", "Golden", "rdn200-pre-549.txt.gz");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("The repository root (CLAUDE.md) was not found above " + AppContext.BaseDirectory);
    }

    /// <summary>
    /// The canonical record of one command: its contract name, whether it committed, its error codes and fields, its
    /// reservation events, and for a release, reopen or change its read set as sorted <c>stream@version</c>.
    /// </summary>
    internal static string Record(WorldStep step)
    {
        var result = step.Result;
        var events = new JsonArray();
        foreach (var e in result.Events)
        {
            var name = ContractNameAttribute.Of(e.Event.GetType());
            if (Recorded.Contains(name))
            {
                var node = JsonNode.Parse(Json(e.Event))!.AsObject();
                // Decision 11: rule is null unless a bound provider answered; compared after removing it when null.
                if (node.TryGetPropertyValue("rule", out var rule) && rule is null)
                {
                    node.Remove("rule");
                }

                events.Add(new JsonObject { ["contract"] = name, ["stream"] = e.Stream.ToString(), ["event"] = node });
            }
        }

        var record = new JsonObject
        {
            ["command"] = ContractNameAttribute.Of(step.Command.GetType()),
            ["committed"] = result.Committed,
            ["errors"] = new JsonArray([.. result.Errors.Select(e => (JsonNode)JsonValue.Create(e.Code + "|" + e.Field)!)]),
            ["events"] = events,
        };
        if (ReservationWorlds.AsksRule(step.Command))
        {
            record["reads"] = new JsonArray([.. ReadSet(result).Select(r => (JsonNode)JsonValue.Create(r)!)]);
        }

        return record.ToJsonString();
    }

    private static string[] ReadSet(ExecutionResult result)
    {
        // Only the text is written in TextCulture: the commands ran in the machine's culture, which must change nothing.
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = TextCulture;
        try
        {
            return [.. result.Steps.SelectMany(s => s.Reads).Select(r => r.ToString()!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    private static List<WorldStep> Run(int seed) => ReservationWorlds.Play(ReservationWorlds.Fresh(), seed);

    internal static IReadOnlyDictionary<(int Seed, int Index), string> Golden()
    {
        Assert.True(File.Exists(GoldenPath), $"The RDN200 golden data is missing: {GoldenPath}.");
        var golden = new Dictionary<(int, int), string>();
        using var file = File.OpenRead(GoldenPath);
        using var gzip = new GZipStream(file, CompressionMode.Decompress);
        using var reader = new StreamReader(gzip, Encoding.UTF8);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                continue;
            }

            var parts = line.Split('\t', 3);
            golden.Add((int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture)), parts[2]);
        }

        return golden;
    }

    [Fact]
    public void RDN200_golden_with_no_binding_every_command_gives_the_pre_549_reservations_and_read_set()
    {
        // [INVARIANT] RDN200 on 300 fixed seeds.
        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            Regenerate();
        }

        var golden = Golden();
        Assert.Equal(Seeds, golden.Keys.Select(k => k.Seed).Distinct().Count());
        var binding = RuleBindings.RecordOf(Company, Slot) + "@0";

        // The archive gate's value read of the context company (spec company-archive, Model).
        var archive = CompanyArchive.RecordOf(Company) + "=False";
        var failures = new List<string>();
        var compared = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = Run(seed);
            Assert.Equal(golden.Keys.Count(k => k.Seed == seed), world.Count);
            foreach (var step in world)
            {
                compared++;
                var expected = JsonNode.Parse(golden[(seed, step.Index)])!.AsObject();
                var actual = JsonNode.Parse(Record(step))!.AsObject();
                var expectedReads = expected["reads"]?.AsArray().Select(r => r!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                var actualReads = actual["reads"]?.AsArray().Select(r => r!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
                expected.Remove("reads");
                actual.Remove("reads");
                if (expected.ToJsonString() != actual.ToJsonString())
                {
                    failures.Add($"Seed {seed}, command {step.Index}: expected {expected.ToJsonString()}, got {actual.ToJsonString()}");
                }

                if (expectedReads is not null)
                {
                    var missing = expectedReads.Except(actualReads!).ToArray();
                    var extra = actualReads!.Except(expectedReads).Where(r => r != binding && r != archive).ToArray();
                    if (missing.Length > 0 || extra.Length > 0)
                    {
                        failures.Add($"Seed {seed}, command {step.Index}: read set lost [{string.Join(", ", missing)}], gained [{string.Join(", ", extra)}]");
                    }
                }
            }
        }

        Assert.Equal(golden.Count, compared);
        Assert.True(failures.Count == 0, $"{failures.Count} differences from the pre-#549 reservations (RDN200):\n" + string.Join("\n", failures.Take(15)));
    }

    [Fact]
    public void RDN200_golden_the_generator_makes_every_case_the_spec_requires()
    {
        // [INVARIANT] RDN200's generator requirements, so the comparison is never vacuous: several component lines of one
        // item, planned lots that repeat a lot, lots fully reserved by other orders, zero-free locations, and releases,
        // reopens, raising and lowering changes that reserve. Counted on the golden data's own records.
        var golden = Golden().Values.Select(v => JsonNode.Parse(v)!.AsObject()).ToArray();
        int releases = 0, reopens = 0, changes = 0, shortages = 0, lotted = 0, multiLine = 0, shopReleases = 0;
        foreach (var record in golden.Where(r => r["committed"]!.GetValue<bool>()))
        {
            var command = record["command"]!.GetValue<string>();
            var reserved = record["events"]!.AsArray().Select(e => e!.AsObject()).Where(e => e["contract"]!.GetValue<string>() == "production.material-reserved").ToArray();
            switch (command)
            {
                case "production.release-order" when reserved.Length > 0:
                    releases++;
                    break;
                case "production.reopen-order" when reserved.Length > 0:
                    reopens++;
                    break;
                case "production.change-order" when reserved.Length > 0:
                    changes++;
                    break;
            }

            shortages += reserved.Count(e => e["event"]!["shortage"]!.GetValue<decimal>() > 0m);
            lotted += reserved.Count(e => e["event"]!["lot"] is not null);
            if (reserved.Select(e => e["event"]!["componentLineNo"]!.GetValue<int>()).Distinct().Count() > 1
                && reserved.Select(e => e["event"]!["itemNo"]!.GetValue<string>()).Distinct().Count() < reserved.Length)
            {
                multiLine++;
            }

            if (command == "production.release-order" && reserved.Any(e => e["event"]!["locationCode"]!.GetValue<string>() == Shop))
            {
                shopReleases++;
            }
        }

        Assert.True(releases >= 300, $"releases that reserve: {releases}");
        Assert.True(reopens >= 10, $"reopens that reserve: {reopens}");
        Assert.True(changes >= 50, $"changes that reserve: {changes}");
        Assert.True(shortages >= 100, $"lines with a shortage: {shortages}");
        Assert.True(lotted >= 20, $"lines reserved to a single lot: {lotted}");
        Assert.True(multiLine >= 20, $"commands reserving several lines of one item: {multiLine}");
        Assert.True(shopReleases >= 10, $"releases at the zero-free location: {shopReleases}");
    }

    [Fact]
    public void RDN200_golden_the_worlds_repeat_planned_lots_and_reserve_whole_lots_for_other_orders()
    {
        // [INVARIANT] RDN200's generator: planned lots that repeat a lot on one line, and an explicit reservation of a whole
        // lot (K-4, 2 m) before another order's release, in at least thirty of the 300 worlds each.
        int repeated = 0, wholeLot = 0;
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = Run(seed);
            if (world.Any(s => s.Command is CreateProductionOrder { PlannedLots: { } p } && s.Result.Committed
                    && p.GroupBy(l => (l.ComponentLineNo, l.Lot)).Any(g => g.Count() > 1)))
            {
                repeated++;
            }

            var whole = world.FindIndex(s => s.Command is ReserveProductionMaterial { Lot: "K-4", Quantity: 2m } && s.Result.Committed);
            if (whole >= 0 && world.Skip(whole + 1).Any(s => s.Command is ReleaseProductionOrder && s.Result.Committed))
            {
                wholeLot++;
            }
        }

        Assert.True(repeated >= 30, $"worlds with a repeated planned lot: {repeated} of {Seeds}");
        Assert.True(wholeLot >= 30, $"worlds with a whole lot reserved before another release: {wholeLot} of {Seeds}");
    }

    private static void Regenerate()
    {
        var catalog = ModuleCatalog.Build(TestModules());
        Assert.True(
            catalog.DecisionRules.All(r => r.Point.Code != Slot),
            "RDN200's golden data is the pre-#549 reservations' output. Manufacturing now declares manufacturing.reserve-material, so regenerating would record the implementation under test. Restore the file from git instead.");
        var text = new StringBuilder();
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var world = Run(seed);
            var again = Run(seed);
            Assert.Equal(world.Count, again.Count);
            foreach (var step in world)
            {
                var record = Record(step);
                Assert.True(record == Record(again[step.Index]), $"Seed {seed}, command {step.Index} is not deterministic across kernels.");
                text.Append(seed.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(step.Index.ToString(CultureInfo.InvariantCulture)).Append('\t')
                    .Append(record).Append('\n');
            }
        }

        Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
        using var file = File.Create(GoldenPath);
        using var gzip = new GZipStream(file, CompressionLevel.SmallestSize);
        gzip.Write(new UTF8Encoding(false).GetBytes(text.ToString()));
    }
}
