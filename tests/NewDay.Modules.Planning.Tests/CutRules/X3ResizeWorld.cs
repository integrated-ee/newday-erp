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

/// <summary>
/// The numbers of one resize world: the produced co-product material RZ-M (output per batch, order multiple, nominal coil
/// length, remnant length), the cut item CZ's alternative Z1 on it (ℓ = <see cref="QuantityPer"/>, n), and the sales: CZ's,
/// and RZ-M's own sale <see cref="MaterialOffset"/> days after CZ's cut starts. <see cref="Purchased"/> adds the purchased
/// material RZ-P (sourcing minimum and multiple) as CZ's alternative Z2, with its own sale too.
/// <see cref="MaterialPurchased"/> makes RZ-M itself purchased (sourcing minimum and multiple) instead of produced.
/// </summary>
public sealed record X3ResizeNumbers(
    decimal OutputPerBatch,
    decimal Multiple,
    decimal? CoilLength,
    decimal? Remnant,
    decimal QuantityPer,
    int Count,
    int Window,
    decimal CutSale,
    decimal MaterialSale,
    int MaterialOffset,
    bool Purchased = false,
    decimal PurchaseMinimum = 0m,
    decimal PurchaseMultiple = 0m,
    decimal PurchaseSale = 0m,
    decimal Minimum = 0m,
    bool MaterialPurchased = false);

/// <summary>
/// PX106b's worlds (docs/specs/planning-extensions.md X3, erratum PXE39): states where a supply the cut step created is
/// resized when the material's own later demand joins it (PE32(o)). The material RZ-M is produced on a co-product BOM
/// version (RZ-M and its co-product RZ-B) whose output per batch does not line up with RZ-M's order multiple, so the
/// resize's rounding to multiples and to whole batches can fall below the supply's current quantity (the floor). RZ-M has
/// its own sale inside its batching window after the cut's start, so it joins the cut supply. Sometimes the purchased
/// material RZ-P is a second alternative, with a sourcing minimum or multiple and its own sale.
/// A world is a seed: the same seed is the same commands, on any kernel; every command must commit.
/// </summary>
public sealed class X3ResizeWorld
{
    public const string Material = "RZ-M";
    public const string CoProduct = "RZ-B";
    public const string Raw = "RAW-R";
    public const string Purchased = "RZ-P";
    public const string CutItem = "CZ";

    /// <summary>CZ is requested on this date; its cut starts one day earlier (lead 1).</summary>
    public static readonly DateOnly CutRequested = new(2026, 12, 21);

    public required int Seed { get; init; }

    public required X3ResizeNumbers Numbers { get; init; }

    public required Command[] Master { get; init; }

    public required (string Item, decimal Quantity, DateOnly Requested)[] Sales { get; init; }

    /// <summary>The items the read plans.</summary>
    public string Items => Numbers.Purchased ? $"{CutItem},{Material},{Purchased}" : $"{CutItem},{Material}";

    /// <summary>The random numbers of <paramref name="seed"/>.</summary>
    public static X3ResizeWorld Generate(int seed)
    {
        var random = new Random(seed);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        var purchased = random.Next(3) == 0;
        var materialPurchased = random.Next(4) == 0;
        return Of(seed, new X3ResizeNumbers(
            OutputPerBatch: Pick(25m, 20m, 40m, 7m),
            Multiple: Pick(60m, 50m, 0m, 45m),
            CoilLength: Pick<decimal?>(60m, 60m, 50m, 100m, null),
            Remnant: Pick<decimal?>(null, 30m, 30m, 10m),
            QuantityPer: Pick(35m, 22m, 18m, 9.5m),
            Count: Pick(1, 2, 3),
            Window: Pick(3, 5, 7),
            CutSale: random.Next(1, 12),
            MaterialSale: Pick(5m, 10m, 20m, 40m, 75m, 130m),
            MaterialOffset: random.Next(0, 9),
            Purchased: purchased,
            PurchaseMinimum: Pick(0m, 50m, 120m),
            PurchaseMultiple: Pick(0m, 40m, 60m),
            PurchaseSale: Pick(0m, 10m, 50m),
            Minimum: Pick(0m, 0m, 70m),
            MaterialPurchased: materialPurchased));
    }

    /// <summary>The world of <paramref name="numbers"/>.</summary>
    public static X3ResizeWorld Of(int seed, X3ResizeNumbers numbers)
    {
        var n = numbers;
        var area = new BomAllocation(AllocationMethod.Physical);
        var master = new List<Command>
        {
            Item(Material, "Coil RZ-M", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true),
        };
        if (n.MaterialPurchased)
        {
            master.Add(Params(Material, PlanningReplenishment.Purchase, lead: 5, window: n.Window, nominalLength: n.CoilLength, nominalWidth: 1250m, remnantLength: n.Remnant));
            master.Add(Sourcing(Material, V1, 9.00m, "EUR", 5, n.PurchaseMinimum, n.PurchaseMultiple));
        }
        else
        {
            master.AddRange(
            [
                Item(CoProduct, "Edge strip RZ-B", "M", Goods, CostingMethod.Fifo),
                Item(Raw, "Steel slab", "M", Goods, CostingMethod.Fifo),
                CoBom(Material, V1Code, Oct(1), [Line(Raw, 1m)], [new BomOutput(Material, n.OutputPerBatch, Weight: 1m), new BomOutput(CoProduct, 5m, Weight: 1m)], area),
                Certify(Material, V1Code),
                Routing(Material, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Slitting", RunHours: 0.2m)),
                CertifyRouting(Material, V1Code),
                Params(Material, PlanningReplenishment.Production, lead: 2, window: n.Window, nominalLength: n.CoilLength, nominalWidth: 1250m, remnantLength: n.Remnant, minimum: n.Minimum, multiple: n.Multiple),
                Params(Raw, PlanningReplenishment.Purchase, lead: 3),
                Sourcing(Raw, V1, 4.00m, "EUR", 3, 0m, 0m),
            ]);
        }

        master.AddRange(
        [
            Item(CutItem, "Cut Z", "PCS", Products, CostingMethod.Fifo).WithDefaultBomAlternative("Z1"),
            CoBom(CutItem, V1Code, Oct(1), [Line(Material, n.QuantityPer)], [new BomOutput(CutItem, n.Count, Weight: 1m)], area, alternative: "Z1"),
            Certify(CutItem, V1Code).WithAlternative("Z1"),
            Pattern(CutItem, "Z1", (CutItem, 300m, n.Count)),
            Routing(CutItem, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)),
            CertifyRouting(CutItem, V1Code),
            Params(CutItem, PlanningReplenishment.Production, lead: 1, window: 2),
        ]);

        var cutStart = CutRequested.AddDays(-1);
        var sales = new List<(string, decimal, DateOnly)> { (CutItem, n.CutSale, CutRequested), (Material, n.MaterialSale, cutStart.AddDays(n.MaterialOffset)) };
        if (n.Purchased)
        {
            master.Add(Item(Purchased, "Coil RZ-P", "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true));
            master.Add(Params(Purchased, PlanningReplenishment.Purchase, lead: 5, window: n.Window, nominalLength: n.CoilLength, nominalWidth: 1250m, remnantLength: n.Remnant));
            master.Add(Sourcing(Purchased, V1, 9.00m, "EUR", 5, n.PurchaseMinimum, n.PurchaseMultiple));
            master.Add(CoBom(CutItem, V1Code, Oct(1), [Line(Purchased, n.QuantityPer)], [new BomOutput(CutItem, n.Count, Weight: 1m)], area, alternative: "Z2"));
            master.Add(Certify(CutItem, V1Code).WithAlternative("Z2"));
            master.Add(Pattern(CutItem, "Z2", (CutItem, 300m, n.Count)));
            if (n.PurchaseSale > 0m)
            {
                sales.Add((Purchased, n.PurchaseSale, cutStart.AddDays(n.MaterialOffset)));
            }
        }

        return new X3ResizeWorld { Seed = seed, Numbers = n, Master = [.. master], Sales = [.. sales] };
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
