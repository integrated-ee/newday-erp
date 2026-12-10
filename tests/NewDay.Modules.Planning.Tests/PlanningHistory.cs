using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>What a random history left, as the test counts it: lots on hand, open purchase lines and open production outputs.</summary>
public sealed class HistoryModel
{
    /// <summary>On hand per lot (the untracked RAW3 under "").</summary>
    public Dictionary<string, decimal> OnHand { get; } = new(StringComparer.Ordinal);

    /// <summary>The item of each lot.</summary>
    public Dictionary<string, string> LotItem { get; } = new(StringComparer.Ordinal);

    /// <summary>Per purchase order (one line each): item, quantity, received, open (draft or issued).</summary>
    public Dictionary<string, (string Item, decimal Quantity, decimal Received, bool Open)> PurchaseLines { get; } = new(StringComparer.Ordinal);

    /// <summary>Per production order (one output line each): planned quantity, open (draft or released).</summary>
    public Dictionary<string, (decimal Quantity, bool Open)> Outputs { get; } = new(StringComparer.Ordinal);

    /// <summary>How many commands committed and were refused (a history that commits nothing proves nothing).</summary>
    public int Committed { get; set; }

    public int Refused { get; set; }
}

/// <summary>
/// MRP42's random histories: 6 items in 3 levels (FG1: SUB 2, RAW3 1; FG2: SUB 1, RAW1 3; SUB: RAW1 2, RAW2 1), with
/// receipts and issues of lots, sales orders (draft or released), production orders (draft, released, cancelled),
/// purchase orders (draft, issued, partly received, closed, cancelled), lot reservations on released orders after their
/// no-lot reservations, changes of the planning parameters and new sourcing versions. A history is a seed; it runs on any kernel through <c>execute</c>.
/// </summary>
public static class PlanningHistory
{
    public const string Fg1 = "FG1";
    public const string Fg2 = "FG2";
    public const string Sub = "SUB";
    public const string Raw1 = "RAW1";
    public const string Raw2 = "RAW2";
    public const string Raw3 = "RAW3";

    public static readonly string[] Items = [Fg1, Fg2, Sub, Raw1, Raw2, Raw3];

    /// <summary>The items, their BOMs and routings and first parameters (on top of <see cref="PlanningKit.PlanningBase"/>).</summary>
    public static Command[] HistoryMasterData() =>
    [
        Item(Fg1, "Finished 1", "PCS", Products, CostingMethod.Fifo),
        Item(Fg2, "Finished 2", "PCS", Products, CostingMethod.Fifo),
        Item(Sub, "Subassembly", "PCS", Products, CostingMethod.Fifo),
        Item(Raw1, "Raw 1", "PCS", Goods, CostingMethod.Fifo, ItemTracking.Lot),
        Item(Raw2, "Raw 2", "PCS", Goods, CostingMethod.Fifo, ItemTracking.Lot),
        Item(Raw3, "Raw 3", "PCS", Goods, CostingMethod.Fifo),
        Bom(Sub, V1Code, Oct(1), Line(Raw1, 2m), Line(Raw2, 1m)),
        Certify(Sub, V1Code),
        Bom(Fg1, V1Code, Oct(1), Line(Sub, 2m), Line(Raw3, 1m)),
        Certify(Fg1, V1Code),
        Bom(Fg2, V1Code, Oct(1), Line(Sub, 1m), Line(Raw1, 3m)),
        Certify(Fg2, V1Code),
        .. new[] { Fg1, Fg2, Sub }.SelectMany(i => new Command[]
        {
            Routing(i, V1Code, Oct(1), 1m, new RoutingOperation(10, Assy, "Assembly", RunHours: 0.1m)),
            CertifyRouting(i, V1Code),
        }),
        Params(Fg1, PlanningReplenishment.Production, lead: 1),
        Params(Fg2, PlanningReplenishment.Production, lead: 2, window: 2),
        Params(Sub, PlanningReplenishment.Production, lead: 1, window: 3),
        Params(Raw1, PlanningReplenishment.Purchase, lead: 5),
        Params(Raw2, PlanningReplenishment.Purchase, lead: 3, minimum: 10m, multiple: 5m),
        Params(Raw3, PlanningReplenishment.Purchase, lead: 2),
        Sourcing(Raw1, V1, 4.00m, "EUR", 4, 10m, 10m),
        Sourcing(Raw1, V2, 4.20m, Usd, 9, 0m, 0m),
    ];

    /// <summary>Runs the history of <paramref name="seed"/>; refusals are allowed and leave the model as it was.</summary>
    public static async Task<HistoryModel> RunAsync(int seed, Func<Command, Task<ExecutionResult>> execute, int steps = 24)
    {
        var random = new Random(seed);
        var model = new HistoryModel();
        var lots = 0;
        var sourcingFrom = Dec(1);
        var salesOrders = new List<string>();
        var released = new Dictionary<string, (string Item, decimal Quantity)>(StringComparer.Ordinal);
        var expiries = new Dictionary<string, DateOnly?>(StringComparer.Ordinal);
        DateOnly Day(int from, int to) => Dec(1).AddDays(random.Next(from, to + 1));
        T Pick<T>(IReadOnlyList<T> list) => list[random.Next(list.Count)];

        async Task<ExecutionResult?> Try(Command command)
        {
            var result = await execute(command);
            if (result.Committed && result.Succeeded)
            {
                model.Committed++;
                return result;
            }

            model.Refused++;
            return null;
        }

        for (var step = 0; step < steps; step++)
        {
            switch (random.Next(13))
            {
                case 0:
                {
                    // A receipt of a lot of RAW1 or RAW2, with or without an expiry date.
                    var item = random.Next(2) == 0 ? Raw1 : Raw2;
                    var lot = $"L-{++lots:00}";
                    var quantity = random.Next(1, 16);
                    DateOnly? expiry = random.Next(3) == 0 ? null : Day(20, 80);
                    if (await Try(StockIn(Dec(2), Plant, new StockReceiptLine(item, quantity, 5.00m, Lot: lot, LotExpiry: expiry))) is not null)
                    {
                        model.OnHand[lot] = quantity;
                        model.LotItem[lot] = item;
                        expiries[lot] = expiry;
                    }

                    break;
                }

                case 1:
                {
                    var quantity = random.Next(1, 30);
                    if (await Try(StockIn(Dec(2), Plant, RLine(Raw3, quantity, 2.00m))) is not null)
                    {
                        model.OnHand[""] = model.OnHand.GetValueOrDefault("") + quantity;
                    }

                    break;
                }

                case 2:
                {
                    // An issue of part of a lot.
                    var withStock = model.OnHand.Where(l => l.Key.Length > 0 && l.Value > 0m).Select(l => l.Key).Order(StringComparer.Ordinal).ToList();
                    if (withStock.Count == 0)
                    {
                        break;
                    }

                    var lot = Pick(withStock);
                    var quantity = random.Next(1, (int)model.OnHand[lot] + 1);
                    var item = model.LotItem[lot];
                    if (await Try(StockOut(Dec(4), Plant, ILine(item, quantity, lot))) is not null)
                    {
                        model.OnHand[lot] -= quantity;
                    }

                    break;
                }

                case 3:
                {
                    var item = Pick(new[] { Fg1, Fg2, Sub, Raw1 });
                    DateOnly? requested = random.Next(5) == 0 ? null : Day(0, 89);
                    var created = await Try(new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(item, random.Next(1, 11), 50.00m)], RequestedDate: requested));
                    if (created is not null)
                    {
                        var so = No(created, "SO");
                        salesOrders.Add(so);
                        if (random.Next(10) < 7)
                        {
                            await Try(new ReleaseSalesOrder(Id(), so));
                        }
                    }

                    break;
                }

                case 4:
                {
                    var item = Pick(new[] { Fg1, Fg2, Sub });
                    var quantity = random.Next(1, 6);
                    var start = Day(0, 60);
                    var created = await Try(new CreateProductionOrder(Id(), item, Plant, start, quantity, DueDate: start.AddDays(random.Next(0, 4))));
                    if (created is not null)
                    {
                        var mo = OrderNo(created);
                        model.Outputs[mo] = (quantity, true);
                        if (random.Next(2) == 0 && await Try(Release(mo, Dec(3))) is not null)
                        {
                            released[mo] = (item, quantity);
                        }
                    }

                    break;
                }

                case 5:
                {
                    var open = model.Outputs.Where(o => o.Value.Open).Select(o => o.Key).Order(StringComparer.Ordinal).ToList();
                    if (open.Count > 0)
                    {
                        var mo = Pick(open);
                        if (await Try(new CancelProductionOrder(Id(), mo)) is not null)
                        {
                            model.Outputs[mo] = model.Outputs[mo] with { Open = false };
                            released.Remove(mo);
                        }
                    }

                    break;
                }

                case 6:
                {
                    var item = Pick(new[] { Raw1, Raw2, Raw3 });
                    var quantity = random.Next(5, 61);
                    DateOnly? expected = random.Next(4) == 0 ? null : Day(5, 70);
                    var created = await Try(Po(V1, Day(0, 5), Plant, PoLine(item, quantity, 4.00m) with { ExpectedDate = expected }));
                    if (created is not null)
                    {
                        var po = No(created, "PO");
                        model.PurchaseLines[po] = (item, quantity, 0m, true);
                        if (random.Next(10) < 7)
                        {
                            await Try(IssuePo(po));
                        }
                    }

                    break;
                }

                case 7:
                {
                    // A partial receipt of an open purchase line (refused, and so not counted, when the order is a draft).
                    var open = model.PurchaseLines.Where(p => p.Value.Open && p.Value.Quantity - p.Value.Received >= 1m).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
                    if (open.Count == 0)
                    {
                        break;
                    }

                    var po = Pick(open);
                    var line = model.PurchaseLines[po];
                    var quantity = random.Next(1, (int)(line.Quantity - line.Received) + 1);
                    var lot = line.Item == Raw3 ? null : $"L-{++lots:00}";
                    if (await Try(Receive(po, Dec(6), RcLine(1, quantity, lot))) is not null)
                    {
                        model.PurchaseLines[po] = line with { Received = line.Received + quantity };
                        model.OnHand[lot ?? ""] = model.OnHand.GetValueOrDefault(lot ?? "") + quantity;
                        if (lot is not null)
                        {
                            model.LotItem[lot] = line.Item;
                        }
                    }

                    break;
                }

                case 8:
                {
                    var open = model.PurchaseLines.Where(p => p.Value.Open).Select(p => p.Key).Order(StringComparer.Ordinal).ToList();
                    if (open.Count == 0)
                    {
                        break;
                    }

                    var po = Pick(open);
                    if (await Try(new ClosePurchaseOrder(Id(), po)) is not null || await Try(new CancelPurchaseOrder(Id(), po)) is not null)
                    {
                        model.PurchaseLines[po] = model.PurchaseLines[po] with { Open = false };
                    }

                    break;
                }

                case 9:
                {
                    var item = Pick(Items);
                    var production = item is Fg1 or Fg2 or Sub;
                    await Try(Params(
                        item,
                        production ? PlanningReplenishment.Production : random.Next(6) == 0 ? PlanningReplenishment.None : PlanningReplenishment.Purchase,
                        lead: random.Next(0, 8),
                        window: random.Next(0, 4),
                        safetyStock: random.Next(4) == 0 ? random.Next(1, 6) : 0m,
                        minimum: random.Next(3) == 0 ? random.Next(1, 20) : 0m,
                        multiple: random.Next(3) == 0 ? random.Next(1, 7) : 0m));
                    break;
                }

                case 10:
                case 11:
                {
                    // A lot reservation after a no-lot reservation (the review of #492): a SUB order is released (its
                    // release reserves RAW1 and RAW2 for no lot when there is stock), then a second SUB order is released
                    // and reserves the first RAW1 or RAW2 lot in lot order (expiry, then lot no.), as much of it as its
                    // line needs. The first order's no-lot part must not take the same lot quantity (AssertWithinSupply).
                    var (lineNo, raw) = random.Next(2) == 0 ? (1, Raw1) : (2, Raw2);
                    var withStock = model.OnHand.Where(l => l.Key.Length > 0 && l.Value > 0m && model.LotItem[l.Key] == raw).Select(l => l.Key).ToList();
                    if (withStock.Count == 0)
                    {
                        break;
                    }

                    var lot = withStock.OrderBy(l => expiries.GetValueOrDefault(l) ?? DateOnly.MaxValue).ThenBy(l => l, StringComparer.Ordinal).First();
                    var orders = new List<(string No, decimal Quantity)>();
                    foreach (var quantity in new[] { random.Next(1, 4), random.Next(2, 9) })
                    {
                        var start = Day(5, 30);
                        var created = await Try(new CreateProductionOrder(Id(), Sub, Plant, start, quantity, DueDate: start.AddDays(1)));
                        if (created is null)
                        {
                            break;
                        }

                        var mo = OrderNo(created);
                        model.Outputs[mo] = (quantity, true);
                        if (await Try(Release(mo, Dec(3))) is null)
                        {
                            break;
                        }

                        released[mo] = (Sub, quantity);
                        orders.Add((mo, quantity));
                    }

                    if (orders.Count == 2)
                    {
                        var (second, quantity) = orders[1];
                        var per = raw == Raw1 ? 2m : 1m;
                        await Try(new ReserveProductionMaterial(Id(), second, lineNo, Math.Min(model.OnHand[lot], quantity * per), Lot: lot));
                    }

                    break;
                }

                default:
                {
                    sourcingFrom = sourcingFrom.AddDays(random.Next(1, 15));
                    var item = random.Next(2) == 0 ? Raw1 : Raw2;
                    var (vendor, currency) = random.Next(2) == 0 ? (V1, "EUR") : (V2, Usd);
                    await Try(Sourcing(item, vendor, 3.00m + random.Next(0, 300) / 100m, currency, random.Next(0, 15), random.Next(0, 3) * 5m, random.Next(0, 3) * 5m, from: sourcingFrom, blocked: random.Next(8) == 0));
                    break;
                }
            }
        }

        return model;
    }
}
