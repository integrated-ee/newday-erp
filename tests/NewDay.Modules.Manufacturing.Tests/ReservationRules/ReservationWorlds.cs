using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>One command a generated world ran: its index, the command and its result.</summary>
public sealed record WorldStep(int Index, Command Command, ExecutionResult Result);

/// <summary>
/// The random worlds of the reservation invariants (RDN200–RDN214, "production orders with planned lots, several lots per
/// item and location, releases, reopens, raising and lowering changes, consumptions"): G-COIL plus GOLD-P, a product whose
/// BOM has two component lines of COIL-1000 (1 m and 2 m) and one of COIL-1250 (1 m), so an order has several lines of one
/// item. A seed picks the orders (item, quantity, PLANT or SHOP, which has no coil: a zero-free location), planned lots
/// (which may repeat a lot on one line), and a sequence of releases, explicit reservations that take a whole lot, changes
/// up and down, consumptions, closes and reopens. Refused commands are part of the world. The same seed always gives the
/// same commands and, on the same code, the same results.
/// <para>
/// With <c>bindings</c> on (the property tests), the seed also binds the slot to toy providers and sets toy-priority
/// records between commands; that needs G-TOY-RES.
/// </para>
/// </summary>
public static class ReservationWorlds
{
    public const string GoldP = "GOLD-P";

    private static readonly Lazy<InMemoryKernel> BaseKernel = new(() =>
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(TestModules()), new FixedClock(ClockNow));
        foreach (var command in ReservationKit.CoilGivens(Company).Concat(GoldItem()))
        {
            Run(kernel, command);
        }

        return kernel;
    });

    private static readonly Lazy<InMemoryKernel> TwoCompanies = new(() =>
    {
        var kernel = BaseKernel.Value.Replay();
        var inB = TestContexts.Default with { Company = ReservationKit.CompanyB };
        foreach (var command in ReservationKit.CoilGivens(ReservationKit.CompanyB).Concat(GoldItem()))
        {
            Run(kernel, command, inB);
        }

        return kernel;
    });

    /// <summary>A fresh copy of the base world in companies A and B (G-CO) over the given modules.</summary>
    public static InMemoryKernel FreshTwo(IModule[]? modules = null) =>
        modules is null ? TwoCompanies.Value.Replay() : TwoCompanies.Value.Replay(ModuleCatalog.Build(modules));

    /// <summary>GOLD-P and its certified BOM.</summary>
    public static Command[] GoldItem() =>
    [
        Item(GoldP, "Gold panel", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot),
        Bom(GoldP, V1Code, Oct(1), Line(Coil1000, 1m), Line(Coil1000, 2m), Line(Coil1250, 1m)), Certify(GoldP, V1Code),
    ];

    /// <summary>A fresh copy of the base world (G-COIL and GOLD-P, no order) over the given modules.</summary>
    public static InMemoryKernel Fresh(IModule[]? modules = null) =>
        modules is null ? BaseKernel.Value.Replay() : BaseKernel.Value.Replay(ModuleCatalog.Build(modules));

    /// <summary>The lots a component item has at PLANT in G-COIL.</summary>
    private static string[] LotsOf(string item) => item switch
    {
        Coil1000 => ["K-2", "K-4"],
        Coil1250 => ["K-3"],
        Coil2000 => ["K-1"],
        _ => [],
    };

    private static readonly string[] Items = [BlankB, GoldP, Blank];

    /// <summary>Valid and invalid toy providers the property worlds bind (G-TOY-RES and the shipped one).</summary>
    public static readonly string[] Bindable =
    [
        RuleBindings.BuiltIn, PendingReservation.ReserveNone, ReservationToys.Priority, ReservationToys.LotsDesc,
        ReservationToys.OverOpen, ReservationToys.UnknownLot, ReservationToys.OverLot, ReservationToys.DupLot,
        ReservationToys.SevenDecimals, ReservationToys.Throws, ReservationToys.Null, ReservationToys.NullLots, ReservationToys.NullEntry,
    ];

    /// <summary>
    /// Plays seed <paramref name="seed"/> on <paramref name="kernel"/> as P in company A, calling <paramref name="observe"/>
    /// after each command. Commands are dated on non-decreasing days from 2 Dec.
    /// </summary>
    /// <param name="kernel">The kernel, with G-COIL and GOLD-P in the company.</param>
    /// <param name="seed">The seed.</param>
    /// <param name="bindings">Whether the seed binds the slot to toy providers between commands (needs G-TOY-RES).</param>
    /// <param name="company">The company; A unless given.</param>
    /// <param name="context">The context; P in A unless given.</param>
    /// <param name="observe">Called right after each command, before the next.</param>
    /// <param name="simulate">When set, each command is simulated first; the simulation must write nothing and agree with the execution, read set included (RDN212).</param>
    /// <param name="stopBefore">When set, the world stops before running the command of this index.</param>
    public static List<WorldStep> Play(
        InMemoryKernel kernel,
        int seed,
        bool bindings = false,
        CompanyId? company = null,
        CommandContext? context = null,
        Action<WorldStep>? observe = null,
        bool simulate = false,
        int? stopBefore = null)
    {
        var random = new Random(seed);
        var ctx = context ?? TestContexts.Default;
        var co = company ?? Company;
        var steps = new List<WorldStep>();
        var orders = new List<string>();
        var count = random.Next(10, 19);

        ExecutionResult Do(Command command)
        {
            if (steps.Count >= (stopBefore ?? int.MaxValue))
            {
                return new ExecutionResult(Guid.Empty, ExecutionMode.Simulate, false, false, []);
            }

            ExecutionResult? simulated = null;
            if (simulate)
            {
                var before = Footprint(kernel);
                simulated = kernel.Simulate(ctx, CommandPlan.Of(command));
                Assert.Equal(before, Footprint(kernel));
            }

            var result = kernel.Execute(ctx, CommandPlan.Of(command));
            if (simulated is not null)
            {
                Assert.Equal(ReservationKit.Outcome(simulated), ReservationKit.Outcome(result));
            }

            var step = new WorldStep(steps.Count, command, result);
            steps.Add(step);
            observe?.Invoke(step);
            return result;
        }

        ProductionOrderState? State(string no) => kernel.State<ProductionOrderState>(ProductionStreams.Order(co, no));

        string? Pick(ProductionOrderStatus status)
        {
            var candidates = orders.Where(o => State(o)?.Status == status).ToArray();
            return candidates.Length == 0 ? null : candidates[random.Next(candidates.Length)];
        }

        for (var i = 0; i < count && steps.Count < (stopBefore ?? int.MaxValue); i++)
        {
            var date = Dec(Math.Min(28, 2 + (i / 3)));
            if (bindings && random.Next(5) == 0)
            {
                Do(new SetRuleBinding(Id(), ReservationKit.Slot, Bindable[random.Next(Bindable.Length)]));
                if (orders.Count > 0 && random.Next(2) == 0)
                {
                    Do(new SetToyPriority(Id(), orders[random.Next(orders.Count)], random.Next(2) == 0));
                }
            }

            var roll = random.Next(100);
            if (orders.Count < 2 || roll < 18)
            {
                var item = Items[random.Next(Items.Length)];
                var location = random.Next(5) == 0 ? Shop : Plant;
                (int LineNo, string Item)[] lines = item == GoldP ? [(1, Coil1000), (2, Coil1000), (3, Coil1250)] : [(1, item == Blank ? Coil2000 : Coil1000)];
                List<ProductionPlannedLot>? planned = null;
                if (random.Next(5) < 2)
                {
                    planned = [];
                    for (var p = random.Next(1, 4); p > 0; p--)
                    {
                        var (lineNo, component) = lines[random.Next(lines.Length)];
                        var lots = LotsOf(component);
                        planned.Add(new ProductionPlannedLot(lineNo, lots[random.Next(lots.Length)], random.Next(1, 11)));
                    }
                }

                var created = Do(new CreateProductionOrder(Id(), item, location, Dec(2), random.Next(1, 13), PlannedLots: planned));
                if (created.Committed)
                {
                    orders.Add(No(created, MoSeries));
                }
            }
            else if (roll < 45 && Pick(ProductionOrderStatus.Draft) is { } draft)
            {
                Do(new ReleaseProductionOrder(Id(), draft, date));
            }
            else if (roll < 60 && Pick(ProductionOrderStatus.Released) is { } raised)
            {
                var quantity = State(raised)!.Quantity;
                var up = random.Next(3) > 0;
                var next = up ? quantity + random.Next(1, 6) : Math.Max(1m, quantity - random.Next(1, 6));
                Do(new ChangeProductionOrder(Id(), raised, date, Quantity: next));
            }
            else if (roll < 72 && Pick(ProductionOrderStatus.Released) is { } reserved)
            {
                var components = State(reserved)!.Components;
                var coil = components.Where(c => c.ItemNo == Coil1000 && c.ExpectedQuantity - c.ConsumedQuantity >= 2m).ToArray();
                if (coil.Length > 0 && random.Next(2) == 0)
                {
                    // A whole lot (K-4, 2 m) for this order, so a later release finds it held by another order.
                    Do(new ReserveProductionMaterial(Id(), reserved, coil[random.Next(coil.Length)].LineNo, 2m, Lot: "K-4"));
                }
                else
                {
                    var line = components[random.Next(components.Count)];
                    var lots = LotsOf(line.ItemNo);
                    var lot = random.Next(3) == 0 ? null : lots[random.Next(lots.Length)];
                    var quantity = lot == "K-4" ? 2m : random.Next(1, 31);
                    Do(new ReserveProductionMaterial(Id(), reserved, line.LineNo, quantity, Lot: lot));
                }
            }
            else if (roll < 76 && Pick(ProductionOrderStatus.Released) is { } freed)
            {
                Do(new ReleaseProductionReservation(Id(), freed, State(freed)!.Components[0].LineNo));
            }
            else if (roll < 85 && Pick(ProductionOrderStatus.Released) is { } consumed)
            {
                var line = State(consumed)!.Components[random.Next(State(consumed)!.Components.Count)];
                var lots = LotsOf(line.ItemNo);
                Do(Consume(consumed, date, Comp(line.LineNo, random.Next(1, 6), lot: lots[random.Next(lots.Length)])));
            }
            else if (roll < 92 && Pick(ProductionOrderStatus.Released) is { } closed)
            {
                Do(CloseOrder(closed, date));
            }
            else if (Pick(ProductionOrderStatus.Closed) is { } reopened)
            {
                Do(ReopenOrder(reopened, date));
            }
            else if (Pick(ProductionOrderStatus.Draft) is { } late)
            {
                Do(new ReleaseProductionOrder(Id(), late, date));
            }
        }

        return steps;
    }

    /// <summary>The commands whose reservation the rule decides (release, reopen, change).</summary>
    public static bool AsksRule(Command command) => command is ReleaseProductionOrder or ReopenProductionOrder or ChangeProductionOrder;

    /// <summary>I-M8 per stock stream: 0 ≤ reserved ≤ on hand, in total and per lot.</summary>
    public static IEnumerable<string> StockViolations(InMemoryKernel kernel)
    {
        foreach (var (stream, snapshot) in kernel.Streams())
        {
            if (stream.Category != InventoryStreams.StockCategory || snapshot.State is not StockState stock)
            {
                continue;
            }

            if (stock.Reserved < 0m || stock.Reserved > stock.Quantity)
            {
                yield return $"{stream}: reserved {stock.Reserved} of {stock.Quantity}";
            }

            foreach (var lot in stock.ReservedByLot.Where(l => l.Lot is not null))
            {
                var onHand = stock.Buckets.Where(b => b.Lot == lot.Lot).Sum(b => b.Quantity);
                if (lot.Quantity < 0m || lot.Quantity > onHand)
                {
                    yield return $"{stream}: lot {lot.Lot} reserved {lot.Quantity} of {onHand}";
                }
            }
        }
    }
}
