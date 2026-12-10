using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Manufacturing.Tests;
using NewDay.Modules.Orders;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.CuttingKit;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests;

/// <summary>A coil material of a cutting world: its piece length ℓ (shared by every pattern on it) and its parameters.</summary>
public sealed record WorldMaterial(string Item, decimal PieceLength, decimal? NominalLength, decimal NominalWidth, decimal? RemnantLength);

/// <summary>A lot as received and as left after the issues: width, received length L and on hand r.</summary>
public sealed record WorldLot(string Lot, string Material, decimal Width, decimal Received, decimal OnHand, decimal CostPerMetre);

/// <summary>A pattern: its input, used width u, ℓ, the planned item's width and count, and the other pieces.</summary>
public sealed record WorldPattern(string Item, string Alternative, string Input, decimal UsedWidth, decimal PieceLength, decimal ItemWidth, int ItemCount, (string Item, decimal Width, int Count)[] Others);

/// <summary>
/// MRP61's random cutting worlds: coil materials MAT-1 and MAT-2 (random ℓ, nominal length and width, remnant length),
/// cut items CX (alternative X1 on MAT-1, sometimes with a CY piece beside it, and sometimes X2 on MAT-2) and CY (Y1 on
/// MAT-2 or MAT-1), random lots (widths, received lengths, issued down to remnants and opened coils), open purchase
/// lines of the materials (incoming virtual coils), sourcing for every material, and released sales orders of CX and CY.
/// A world is a seed; it runs on any kernel through <c>execute</c>, and every command of it must commit.
/// </summary>
public sealed class CuttingWorld
{
    public const string Mat1 = "MAT-1";
    public const string Mat2 = "MAT-2";
    public const string Cx = "CX";
    public const string Cy = "CY";

    public required int Seed { get; init; }

    public required Command[] Master { get; init; }

    public required Dictionary<string, WorldMaterial> Materials { get; init; }

    public required Dictionary<string, WorldLot> Lots { get; init; }

    public required Dictionary<(string Item, string Alternative), WorldPattern> Patterns { get; init; }

    public required (string Item, decimal Quantity, DateOnly Expected)[] Purchases { get; init; }

    public required (string Item, decimal Quantity, DateOnly Requested)[] Sales { get; init; }

    /// <summary>The open purchase lines once run: order no. → (material, outstanding).</summary>
    public Dictionary<string, (string Item, decimal Outstanding)> Orders { get; } = new(StringComparer.Ordinal);

    public static CuttingWorld Generate(int seed)
    {
        var random = new Random(seed);
        T Pick<T>(params T[] values) => values[random.Next(values.Length)];
        DateOnly Day(int from, int to) => Dec(1).AddDays(random.Next(from, to + 1));

        var materials = new[] { Mat1, Mat2 }.ToDictionary(
            m => m,
            m => new WorldMaterial(m, Pick(2.5m, 3m, 4m), Pick<decimal?>(null, 20m, 25m, 30m), Pick(1000m, 1250m, 1500m), Pick<decimal?>(null, 5m, 8m)),
            StringComparer.Ordinal);

        var area = new BomAllocation(AllocationMethod.Physical);
        var master = new List<Command>();
        foreach (var m in materials.Values)
        {
            master.Add(Item(m.Item, "Coil " + m.Item, "M", Goods, CostingMethod.Specific, ItemTracking.Lot).WithLotAttributes(CoilAttributes, lengthIsQuantity: true));
        }

        master.Add(Item(Cx, "Cut X", "PCS", Products, CostingMethod.Fifo).WithDefaultBomAlternative("X1"));
        master.Add(Item(Cy, "Cut Y", "PCS", Products, CostingMethod.Fifo).WithDefaultBomAlternative("Y1"));

        var patterns = new Dictionary<(string, string), WorldPattern>();
        void Alternative(string item, string alternative, string input, decimal width, int count, (string Item, decimal Width, int Count)[] others)
        {
            var ell = materials[input].PieceLength;
            BomOutput[] outputs = [new BomOutput(item, count, Weight: 1m), .. others.Select(o => new BomOutput(o.Item, o.Count, Weight: 1m))];
            master.Add(CoBom(item, V1Code, Oct(1), [Line(input, ell)], outputs, area, alternative: alternative));
            master.Add(Certify(item, V1Code).WithAlternative(alternative));
            master.Add(Pattern(item, alternative, [(item, width, count), .. others]));
            patterns[(item, alternative)] = new WorldPattern(item, alternative, input, width * count + others.Sum(o => o.Width * o.Count), ell, width, count, others);
        }

        var wx = Pick(400m, 500m, 600m);
        var wy = Pick(300m, 450m);
        Alternative(Cx, "X1", Mat1, wx, random.Next(1, 3), random.Next(3) == 0 ? [(Cy, wy, 1)] : []);
        if (random.Next(2) == 0)
        {
            Alternative(Cx, "X2", Mat2, wx, 1, []);
        }

        Alternative(Cy, "Y1", random.Next(3) == 0 ? Mat1 : Mat2, wy, random.Next(1, 3), []);
        foreach (var item in new[] { Cx, Cy })
        {
            master.Add(Routing(item, V1Code, Oct(1), 1m, new RoutingOperation(10, Cut, "Cutting", RunHours: 0.1m)));
            master.Add(CertifyRouting(item, V1Code));
            master.Add(Params(item, PlanningReplenishment.Production, lead: random.Next(0, 3), window: Pick(0, 2)));
        }

        foreach (var m in materials.Values)
        {
            master.Add(Params(m.Item, PlanningReplenishment.Purchase, lead: random.Next(3, 11), nominalLength: m.NominalLength, nominalWidth: m.NominalWidth, remnantLength: m.RemnantLength));
            master.Add(Sourcing(m.Item, V1, 10m + random.Next(0, 40) / 2m, "EUR", random.Next(3, 15), Pick(0m, 20m), Pick(0m, 10m)));
            if (random.Next(2) == 0)
            {
                master.Add(Sourcing(m.Item, V2, 10m + random.Next(0, 40) / 2m, Usd, random.Next(3, 22), 0m, 0m));
            }
        }

        var lots = new Dictionary<string, WorldLot>(StringComparer.Ordinal);
        var issues = new List<Command>();
        var serial = 0;
        foreach (var m in materials.Values)
        {
            for (var i = random.Next(0, 5); i > 0; i--)
            {
                var lot = $"L-{++serial:00}";
                var width = Pick(800m, 1000m, 1250m, 1500m, 2000m);
                var received = Pick(6m, 12m, 20m, 30m);
                var cost = 10m + random.Next(0, 60) / 2m;
                master.Add(CoilIn(m.Item, lot, width, received, cost));
                var onHand = received;
                if (random.Next(2) == 0)
                {
                    var issued = random.Next(1, (int)received);
                    issues.Add(StockOut(Dec(2), Plant, ILine(m.Item, issued, lot)));
                    onHand -= issued;
                }

                lots[lot] = new WorldLot(lot, m.Item, width, received, onHand, cost);
            }
        }

        master.AddRange(issues);
        var purchases = Enumerable.Range(0, random.Next(0, 3))
            .Select(_ => (Pick(Mat1, Mat2), Pick(15m, 22.5m, 40m, 52.5m, 60m), Day(4, 45)))
            .ToArray();
        var sales = Enumerable.Range(0, random.Next(1, 5))
            .Select(_ => (Pick(Cx, Cy), (decimal)random.Next(1, 16), Day(7, 60)))
            .ToArray();

        return new CuttingWorld
        {
            Seed = seed,
            Master = [.. master],
            Materials = materials,
            Lots = lots,
            Patterns = patterns,
            Purchases = purchases,
            Sales = sales,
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
            var po = No(await Ok(Po(V1, Dec(3), Plant, PoLine(item, quantity, 12.00m) with { ExpectedDate = expected })), "PO");
            await Ok(IssuePo(po));
            Orders[po] = (item, quantity);
        }

        foreach (var (item, quantity, requested) in Sales)
        {
            var so = No(await Ok(new CreateSalesOrder(Id(), C1, Dec(3), Plant, [new SalesOrderLineInput(item, quantity, 50.00m)], RequestedDate: requested)), "SO");
            await Ok(new ReleaseSalesOrder(Id(), so));
        }
    }

    /// <summary>The class rank of a lot (decision 8): remnant 1, opened 2, new 3.</summary>
    public int Rank(WorldLot lot)
    {
        var m = Materials[lot.Material];
        if ((m.RemnantLength is { } rl && lot.OnHand < rl) || lot.Width < m.NominalWidth)
        {
            return 1;
        }

        return lot.OnHand < lot.Received ? 2 : 3;
    }

    public static int Rank(string @class) => @class switch
    {
        "remnant" => 1,
        "opened" => 2,
        "new" => 3,
        "incoming" => 4,
        "purchase" => 5,
        _ => throw new Xunit.Sdk.XunitException($"Unknown lot class '{@class}'."),
    };

    public static string ClassOf(int rank) => rank switch { 1 => "remnant", 2 => "opened", _ => "new" };

    /// <summary>How many whole batches of ℓ the virtual coils of <paramref name="quantity"/> give (split at the nominal length).</summary>
    public static decimal VirtualBatches(decimal quantity, decimal? nominalLength, decimal ell)
    {
        if (nominalLength is not { } n || n <= 0m)
        {
            return decimal.Floor(quantity / ell);
        }

        var whole = decimal.Floor(quantity / n);
        return (whole * decimal.Floor(n / ell)) + decimal.Floor((quantity - (whole * n)) / ell);
    }

    private static decimal R3(decimal x) => Math.Round(x, 3, MidpointRounding.AwayFromZero);

    /// <summary>
    /// MRP61's properties of one plan (spec "Invariants": Cut feasibility, Priority, Conservation, Pieces), against what
    /// the world put in: every cut fits by width and length, uses whole batches, never spans two coils (a lot is one coil;
    /// a virtual source gives at most Σ ⌊coil ÷ ℓ⌋ batches), its areas and percentages are the rounded exact products, its
    /// class is its lot's class, and no cut takes a candidate while a fitting lot of a lower class still has a batch's
    /// length after the whole plan. With <paramref name="priority"/> false that last property is left out: it holds only for
    /// the built-in cut order (planning-extensions X3, PX107).
    /// </summary>
    public void AssertCuts(Plan plan, bool priority = true)
    {
        var context = $"Seed {Seed}:\n{plan.CutWhole()}";

        // For a cut item, step 3 of phase 2 is the cut step: every proposal of CX or CY is a cut proposal.
        foreach (var proposal in plan.Proposals.Where(p => Txt(p, "itemNo") is Cx or Cy))
        {
            Assert.True(Txt(proposal, "kind") == "production" && Cuts(proposal).Length > 0, $"{ProposalText(proposal)} of a cut item has no cuts. {context}");
        }
        var usedOnLot = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var batchesOn = new Dictionary<string, (decimal Batches, decimal Length, string Input)>(StringComparer.Ordinal);
        var taken = new List<(string Item, int Rank)>();

        foreach (var proposal in plan.Proposals.Where(p => Cuts(p).Length > 0))
        {
            var id = Txt(proposal, "id");
            var item = Txt(proposal, "itemNo");
            Assert.True(Patterns.TryGetValue((item, Opt(proposal, "alternative") ?? ""), out var pattern), $"{id}: no pattern {item} {Opt(proposal, "alternative")}. {context}");
            var batches = Cuts(proposal).Sum(c => Num(c, "batches"));
            Assert.True(Num(proposal, "quantity") == batches * pattern!.ItemCount, $"{id}: quantity ≠ batches × n. {context}");
            Assert.True(Num(proposal, "operationCost") == Math.Round(batches * 3.00m, 2, MidpointRounding.AwayFromZero), $"{id}: operations ≠ batches × 0.1 h × 30.00. {context}");

            foreach (var cut in Cuts(proposal))
            {
                var k = Num(cut, "batches");
                var cls = Txt(cut, "class");
                Assert.True(Num(cut, "lengthUsed") == k * pattern.PieceLength, $"{id}: length used ≠ batches × ℓ: {CutText(cut)}. {context}");
                decimal width;
                if (Opt(cut, "lot") is { Length: > 0 } lotNo)
                {
                    Assert.True(Lots.TryGetValue(lotNo, out var lot), $"{id}: unknown lot {lotNo}. {context}");
                    Assert.Equal(pattern.Input, lot!.Material);
                    Assert.Equal(ClassOf(Rank(lot)), cls);
                    width = lot.Width;
                    usedOnLot[lotNo] = usedOnLot.GetValueOrDefault(lotNo) + Num(cut, "lengthUsed");
                }
                else if (Opt(cut, "orderNo") is { Length: > 0 } orderNo)
                {
                    Assert.Equal("incoming", cls);
                    Assert.True(Orders.TryGetValue(orderNo, out var order) && order.Item == pattern.Input, $"{id}: {orderNo} is no open line of {pattern.Input}. {context}");
                    width = Materials[pattern.Input].NominalWidth;
                    var key = "order " + orderNo;
                    var b = batchesOn.GetValueOrDefault(key);
                    batchesOn[key] = (b.Batches + k, b.Length + Num(cut, "lengthUsed"), pattern.Input);
                }
                else
                {
                    Assert.Equal("purchase", cls);
                    var source = plan.Proposal(Opt(cut, "proposalId")!);
                    Assert.Equal(("purchase", pattern.Input), (Txt(source, "kind"), Txt(source, "itemNo")));
                    width = Materials[pattern.Input].NominalWidth;
                    var key = "proposal " + Txt(source, "id");
                    var b = batchesOn.GetValueOrDefault(key);
                    batchesOn[key] = (b.Batches + k, b.Length + Num(cut, "lengthUsed"), pattern.Input);
                }

                Assert.True(width >= pattern.UsedWidth, $"{id}: {CutText(cut)} is {N(width)} wide, the pattern uses {N(pattern.UsedWidth)}. {context}");
                var other = pattern.Others.Sum(o => o.Width * o.Count);
                Assert.Equal(
                    $"in={N(R3(width * k * pattern.PieceLength / 1000m))} item={N(R3(pattern.ItemWidth * pattern.ItemCount * k * pattern.PieceLength / 1000m))} other={N(R3(other * k * pattern.PieceLength / 1000m))} scrap={N(R3((width - pattern.UsedWidth) * k * pattern.PieceLength / 1000m))} yield={N(Round2(pattern.ItemWidth * pattern.ItemCount * 100m / width))}% scrap={N(Round2((width - pattern.UsedWidth) * 100m / width))}%",
                    AreaText(cut));
                taken.Add((item, Rank(cls)));
            }

            // Pieces of another scope item (decision 10): made = count × batches = taken by its rows + excess pieces.
            foreach (var (otherItem, _, count) in pattern.Others)
            {
                var made = count * batches;
                var drawn = plan.Rows.Where(r => Txt(r, "itemNo") == otherItem).SelectMany(r => Arr(r, "coverage"))
                    .Where(p => Txt(p, "source") == "proposed" && Opt(p, "proposalId") == id).Sum(p => Num(p, "quantity"));
                var excess = Arr(proposal, "excessPieces").Where(e => Txt(e, "itemNo") == otherItem).Sum(e => Num(e, "count"));
                Assert.True(drawn + excess == made, $"{id} makes {N(made)} {otherItem}: {N(drawn)} taken + {N(excess)} excess pieces. {context}");
            }
        }

        // Lots: never more than on hand; the length left and the end piece after the whole plan.
        foreach (var (lotNo, used) in usedOnLot)
        {
            var lot = Lots[lotNo];
            Assert.True(used <= lot.OnHand, $"{lotNo}: cut {N(used)} m of {N(lot.OnHand)} m. {context}");
            var left = lot.OnHand - used;
            var shortest = Patterns.Values.Where(p => p.Input == lot.Material).Min(p => p.PieceLength);
            foreach (var cut in plan.Proposals.SelectMany(Cuts).Where(c => Opt(c, "lot") == lotNo))
            {
                Assert.True(Num(cut, "lengthLeft") == left, $"{lotNo}: length left {N(Num(cut, "lengthLeft"))}, expected {N(left)}. {context}");
                if (left > 0m)
                {
                    Assert.True(cut["endPiece"] is JsonValue ev && ev.TryGetValue<bool>(out var end) && end == left < shortest, $"{lotNo}: {N(left)} m left against the shortest ℓ {N(shortest)}: endPiece {cut["endPiece"]?.ToJsonString() ?? "null"}. {context}");
                }
                else
                {
                    // Erratum PE31: a lot used up has no end piece (endPiece null, not false).
                    Assert.True(EndPieceIsNull(cut), $"{lotNo}: used up, endPiece {cut["endPiece"]?.ToJsonString() ?? "null"}. {context}");
                }
            }
        }

        foreach (var lot in plan.Rows.SelectMany(r => Arr(r, "coverage")).Where(p => Txt(p, "source") is "stock" or "reserved" && Opt(p, "lot") is { Length: > 0 })
                     .GroupBy(p => Opt(p, "lot")!, StringComparer.Ordinal))
        {
            var given = lot.Sum(p => Num(p, "quantity"));
            Assert.True(Lots.TryGetValue(lot.Key, out var l) && given <= l!.OnHand, $"Lot {lot.Key} gives {N(given)}. {context}");
        }

        // Virtual coils: within the outstanding or proposed length, and no batch spans two coils.
        foreach (var (key, (batches, length, input)) in batchesOn)
        {
            var material = Materials[input];
            var available = key.StartsWith("order ", StringComparison.Ordinal)
                ? Orders[key["order ".Length..]].Outstanding
                : Num(plan.Proposal(key["proposal ".Length..]), "quantity");
            Assert.True(length <= available, $"{key}: cut {N(length)} of {N(available)}. {context}");
            var most = VirtualBatches(available, material.NominalLength, material.PieceLength);
            Assert.True(batches <= most, $"{key}: {N(batches)} batches, but its coils of {N(material.NominalLength ?? available)} give at most {N(most)}. {context}");
        }

        // Priority: a cut of class rank c leaves no fitting lot of a lower rank with a batch's length.
        foreach (var (item, rank) in priority ? taken.Distinct() : [])
        {
            foreach (var lot in Lots.Values.Where(l => Rank(l) < rank))
            {
                var left = lot.OnHand - usedOnLot.GetValueOrDefault(lot.Lot);
                var fitting = Patterns.Values.Where(p => p.Item == item && p.Input == lot.Material && lot.Width >= p.UsedWidth && left >= p.PieceLength).Select(p => p.Alternative).ToArray();
                Assert.True(
                    fitting.Length == 0,
                    $"{item} cut from class rank {rank} while {lot.Lot} ({ClassOf(Rank(lot))}, {N(left)} m left, {N(lot.Width)} wide) still fits {string.Join(",", fitting)}. {context}");
            }
        }
    }
}
