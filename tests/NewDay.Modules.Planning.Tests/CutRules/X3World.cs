using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary>One sourcing version of an X3 world: vendor, valid-from, price, currency, lead time, minimum and multiple.</summary>
public sealed record X3Version(string Item, Guid Vendor, DateOnly From, decimal Price, string Currency, int Lead, decimal Minimum, decimal Multiple);

/// <summary>An alternative of a cut item in an X3 world: its input, ℓ (with the BOM line's scrap), n and the pattern's width.</summary>
public sealed record X3Alternative(string Item, string Alternative, string Input, decimal QuantityPer, decimal ScrapPercent, int Count, decimal Width)
{
    /// <summary>ℓ with scrap (PE32 M2): round6(quantity per × (1 + scrap ÷ 100)).</summary>
    public decimal PieceLength => Math.Round(QuantityPer * (1m + (ScrapPercent / 100m)), 6, MidpointRounding.AwayFromZero);

    /// <summary>ℓ ÷ n.</summary>
    public decimal PieceLengthPerUnit => PieceLength / Count;
}

/// <summary>
/// PX106's random cut worlds (docs/specs/planning-extensions.md X3, "Invariants"): G-PATTERNS-like states made so that
/// the new-supply step of the cut step is exercised hard. Coil materials MAT-1 and MAT-2 are purchased, MAT-3 (sometimes)
/// is produced from RAW-S. Cut item CX has two or three alternatives on different materials, and sometimes CY a fourth.
/// Every alternative has ℓ ÷ n &lt; 0.5 (ℓ 0.7–1.3 m, sometimes with BOM-line scrap, n 3 or 4), so cut costs per unit are
/// divisions with six-decimal results that round6 can make equal. Every purchased material has several sourcing
/// versions (V1 in EUR and often V2 in USD, each often with a second, later version of another price and lead time),
/// including prices that tie exactly once converted (16.20 USD = 15.000000 EUR). Sales of a cut item come in clusters of
/// dates inside its batching window, so later requirements join earlier cut proposals, and versions with different lead
/// times give different joins and starts. A few lots and open receipts make the coils stage run too.
/// A world is a seed: the same seed is the same commands, on any kernel; every command must commit.
/// </summary>
public sealed class X3World
{
    public const string Mat1 = "MAT-1";
    public const string Mat2 = "MAT-2";
    public const string Mat3 = "MAT-3";
    public const string RawS = "RAW-S";
    public const string Cx = "CX";
    public const string Cy = "CY";

    public required int Seed { get; init; }

    public required Command[] Master { get; init; }

    public required X3Alternative[] Alternatives { get; init; }

    public required X3Version[] Versions { get; init; }

    public required Dictionary<string, int> Windows { get; init; }

    /// <summary>The CUT run hours per batch of each cut item (o = hours × 30.00).</summary>
    public required Dictionary<string, decimal> Hours { get; init; }

    /// <summary>The nominal width and length of each coil material.</summary>
    public required Dictionary<string, (decimal Width, decimal? Length)> Nominal { get; init; }

    /// <summary>The lots received: lot → (material, width, length = on hand).</summary>
    public required Dictionary<string, (string Material, decimal Width, decimal Length)> Lots { get; init; }

    public required (string Item, decimal Quantity, DateOnly Expected)[] Purchases { get; init; }

    public required (string Item, decimal Quantity, DateOnly Requested)[] Sales { get; init; }

    /// <summary>The cut items the read plans, comma-separated.</summary>
    public string Items => Alternatives.Any(a => a.Item == Cy) ? Cx + "," + Cy : Cx;

    public static X3World Generate(int seed)
    {
        var random = new Random(seed);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];

        var produced = random.Next(3) == 0;
        string[] materials = produced ? [Mat1, Mat2, Mat3] : [Mat1, Mat2];
        var nominalWidth = materials.ToDictionary(m => m, _ => Pick(1000m, 1250m, 1500m), StringComparer.Ordinal);
        var nominalLength = materials.ToDictionary(m => m, _ => Pick<decimal?>(null, 12m, 20m, 30m), StringComparer.Ordinal);

        var area = new BomAllocation(AllocationMethod.Physical);
        var master = new List<Command>();
        foreach (var m in materials)
        {
            master.Add(Item(m, "Coil " + m, "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true));
        }

        master.Add(Item(Cx, "Cut X", "PCS", Products, CostingMethod.Fifo).WithDefaultBomAlternative("X1"));

        var alternatives = new List<X3Alternative>();
        void Alternative(string item, string code, string input)
        {
            var count = Pick(3, 4);
            var width = Pick(200m, 250m, 300m);
            var alternative = new X3Alternative(item, code, input, Pick(0.7m, 0.9m, 1.1m, 1.3m), Pick(0m, 0m, 2.5m, 7m), count, width);
            BomOutput[] outputs = [new BomOutput(item, count, Weight: 1m)];
            master.Add(CoBom(item, V1Code, Oct(1), [Line(input, alternative.QuantityPer, alternative.ScrapPercent)], outputs, area, alternative: code));
            master.Add(Certify(item, V1Code).WithAlternative(code));
            master.Add(Pattern(item, code, (item, width, count)));
            alternatives.Add(alternative);
        }

        Alternative(Cx, "X1", Mat1);
        Alternative(Cx, "X2", Mat2);
        if (produced)
        {
            Alternative(Cx, "X3", Mat3);
        }

        var withCy = random.Next(3) == 0;
        if (withCy)
        {
            master.Add(Item(Cy, "Cut Y", "PCS", Products, CostingMethod.Fifo).WithDefaultBomAlternative("Y1"));
            Alternative(Cy, "Y1", Pick(Mat1, Mat2));
        }

        var windows = new Dictionary<string, int>(StringComparer.Ordinal);
        var hours = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var item in withCy ? new[] { Cx, Cy } : [Cx])
        {
            var window = Pick(2, 3, 5);
            windows[item] = window;
            hours[item] = Pick(0.1m, 0.07m, 0.13m);
            master.Add(Routing(item, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: hours[item])));
            master.Add(CertifyRouting(item, V1Code));
            master.Add(Params(item, PlanningReplenishment.Production, lead: Pick(1, 2), window: window));
        }

        var versions = new List<X3Version>();
        foreach (var m in materials.Where(m => m != Mat3))
        {
            master.Add(Params(m, PlanningReplenishment.Purchase, lead: Pick(5, 10), nominalLength: nominalLength[m], nominalWidth: nominalWidth[m], remnantLength: Pick<decimal?>(null, 3m)));
            void Versions(Guid vendor, string currency, decimal[] prices)
            {
                var first = new X3Version(m, vendor, Dec(1), Pick(prices), currency, Pick(3, 7, 14, 21), Pick(0m, 0m, 10m), Pick(0m, 0m, 6m));
                versions.Add(first);
                if (random.Next(3) != 0)
                {
                    versions.Add(first with { From = Pick(Dec(12), Dec(20), new DateOnly(2027, 1, 5)), Price = Pick(prices), Lead = Pick(3, 7, 14, 21) });
                }
            }

            Versions(V1, "EUR", [13.37m, 14.20m, 15.00m, 16.50m]);
            if (random.Next(5) != 0)
            {
                Versions(V2, Usd, [16.20m, 16.200001m, 15.43m, 17.01m, 14.44m]);
            }
        }

        foreach (var v in versions)
        {
            master.Add(Sourcing(v.Item, v.Vendor, v.Price, v.Currency, v.Lead, v.Minimum, v.Multiple, v.From));
        }

        if (produced)
        {
            master.Add(Item(RawS, "Steel slab", "M", Goods, CostingMethod.Fifo));
            master.Add(Bom(Mat3, V1Code, Oct(1), Line(RawS, 1m)));
            master.Add(Certify(Mat3, V1Code));
            master.Add(Routing(Mat3, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Slitting", RunHours: 0.01m)));
            master.Add(CertifyRouting(Mat3, V1Code));
            master.Add(Params(Mat3, PlanningReplenishment.Production, lead: Pick(1, 3), nominalLength: nominalLength[Mat3], nominalWidth: nominalWidth[Mat3]));
            master.Add(Params(RawS, PlanningReplenishment.Purchase, lead: 3));
            master.Add(Sourcing(RawS, V1, 4.00m, "EUR", 3, 0m, 0m));
        }

        // A few lots (some narrow, some short) and sometimes an open receipt, so the coils stage runs before new supply.
        var serial = 0;
        var lots = new Dictionary<string, (string, decimal, decimal)>(StringComparer.Ordinal);
        foreach (var m in materials)
        {
            for (var i = random.Next(0, 3); i > 0; i--)
            {
                var lot = $"L-{++serial:00}";
                var length = Pick(2m, 4m, 9m);
                var width = Pick(800m, nominalWidth[m]);
                master.Add(CoilIn(m, lot, width, length, 10m + (random.Next(0, 40) / 4m)));
                lots[lot] = (m, width, length);
            }
        }

        var purchases = Enumerable.Range(0, random.Next(0, 2))
            .Select(_ => (Pick(Mat1, Mat2), Pick(6m, 12m, 18m), Dec(1).AddDays(random.Next(8, 30))))
            .ToArray();

        // Clusters of sales inside the cut item's batching window: a first date, then more within the window.
        var sales = new List<(string, decimal, DateOnly)>();
        foreach (var item in windows.Keys)
        {
            for (var cluster = random.Next(1, 3); cluster > 0; cluster--)
            {
                var first = Dec(1).AddDays(random.Next(9, 50));
                sales.Add((item, random.Next(2, 30), first));
                for (var more = random.Next(0, 3); more > 0; more--)
                {
                    sales.Add((item, random.Next(1, 20), first.AddDays(random.Next(0, windows[item] + 1))));
                }
            }
        }

        return new X3World
        {
            Seed = seed,
            Master = [.. master],
            Alternatives = [.. alternatives],
            Versions = [.. versions],
            Windows = windows,
            Hours = hours,
            Nominal = materials.ToDictionary(m => m, m => (nominalWidth[m], nominalLength[m]), StringComparer.Ordinal),
            Lots = lots,
            Purchases = purchases,
            Sales = [.. sales],
        };
    }

    /// <summary>Runs the world on a kernel (after <see cref="PlanningKit.PlanningBase"/>); every command must commit.</summary>
    public async Task RunAsync(Func<Command, Task<ExecutionResult>> execute)
    {
        async Task<ExecutionResult> Ok(Command command)
        {
            var result = await execute(command);
            Assert.True(result.Committed && result.Succeeded, $"Seed {Seed}: {ContractNameAttribute.Of(command.GetType())} must commit: {Json(result.Errors)}");
            return result;
        }

        foreach (var command in Master)
        {
            await Ok(command);
        }

        foreach (var (item, quantity, expected) in Purchases)
        {
            var po = No(await Ok(Po(V1, Dec(3), Plant, PoLine(item, quantity, 14.00m) with { ExpectedDate = expected })), "PO");
            await Ok(IssuePo(po));
        }

        foreach (var (item, quantity, requested) in Sales)
        {
            var so = No(await Ok(new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(item, quantity, 50.00m)], RequestedDate: requested)), "SO");
            await Ok(new ReleaseSalesOrder(Id(), so));
        }
    }

    /// <summary>A kernel of the world on the planning base, with <paramref name="extra"/> modules (G-RULES).</summary>
    public InMemoryKernel Kernel(params IModule[] extra)
    {
        var k = BaseKernelWith(extra);
        RunAsync(c => Task.FromResult(k.Execute(TestContexts.Default, CommandPlan.Of(c)))).GetAwaiter().GetResult();
        return k;
    }
}
