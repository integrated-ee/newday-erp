using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Perf515;

/// <summary>
/// #515 item 3, erratum E88 (a correctness fix of "Own consumption" in Material reservations, M2): the reservation check of
/// one consumption command nets the own reservation of each component line it consumes and the earlier lines of the same
/// command. A command is accepted iff, after its lines and the release by use of the consumed lines' reservations, reserved
/// ≤ on hand per lot and per item and location (I-M8): Σ lines ≤ on hand − the others' reservations, where a reservation
/// row of another order, or of a component line the command does not consume, is another's. A refusal is
/// <c>stock.reserved</c> on <c>lines[i].quantity</c> of the first line at which a running sum passes that bound. G-COIL: COIL-2000 is lot K-1 only (60 m); COIL-1000 has K-2 30 m and K-4 2 m. FRAME is a test product
/// whose BOM takes COIL-1000 on two component lines (1 m and 2 m per frame), so one consumption command draws two own
/// reservations of the same item: the case the review found refused today.
/// </summary>
public sealed class ReservedWithinCommandTests
{
    private const string Frame = "FRAME";

    private static ReservationState? ReservationOf(InMemoryKernel kernel, string item, string order, int line = 1) =>
        kernel.State<ReservationState>(InventoryM2Streams.Reservation(Company, item, Plant, order, line));

    private static Command[] FrameItem() =>
    [
        Item(Frame, "Door frame", "PCS", Products, CostingMethod.Specific, ItemTracking.Lot),
        Bom(Frame, V1Code, Oct(1), Line(Coil1000, 1m), Line(Coil1000, 2m)), Certify(Frame, V1Code),
    ];

    /// <summary>
    /// G-COIL with FRAME; a FRAME order of 10 released (line 1: 10 m, line 2: 20 m of COIL-1000, any lot); a BLANK-B order
    /// of 1 released after it (3 m: 2 m reserved, 1 m short). All 32 m of COIL-1000 are reserved.
    /// </summary>
    private static (ManufacturingHarness H, string FrameOrder, string Other) FrameReserved()
    {
        var h = CoilHarness(FrameItem());
        var frame = OrderNo(h.Run(CreateOrder(Frame, 10m, Dec(2))));
        h.Run(Release(frame, Dec(2)));
        var other = OrderNo(h.Run(CreateOrder(BlankB, 1m, Dec(2))));
        h.Run(Release(other, Dec(2)));
        Assert.Equal((10m, 20m, 2m), (ReservationOf(h.Kernel, Coil1000, frame, 1)!.Quantity, ReservationOf(h.Kernel, Coil1000, frame, 2)!.Quantity, ReservationOf(h.Kernel, Coil1000, other)!.Quantity));
        var stock = Stock(h.Kernel, Coil1000, Plant)!;
        Assert.Equal((32m, 32m), (stock.Quantity, stock.Reserved));
        return (h, frame, other);
    }

    [Fact]
    public void E88_lines_of_two_component_lines_that_together_equal_the_orders_reservations_are_accepted()
    {
        // [SCENARIO] E88-1: the FRAME order consumes K-2 10 m on line 1 and K-2 20 m on line 2 in one command (= its own
        // 30 m, nothing free): accepted. Today the second line is refused stock.reserved, because the first line's
        // consumption lowered on hand but not the reserved total its own reservation was part of.
        var (h, frame, other) = FrameReserved();

        var result = h.RunSimulated(Consume(frame, Dec(3), Comp(1, 10m, lot: "K-2"), Comp(2, 20m, lot: "K-2")));

        Assert.True(result.Committed);
        Assert.Equal((0m, 0m), (ReservationOf(h.Kernel, Coil1000, frame, 1)?.Quantity ?? 0m, ReservationOf(h.Kernel, Coil1000, frame, 2)?.Quantity ?? 0m));
        Assert.Equal(2m, ReservationOf(h.Kernel, Coil1000, other)!.Quantity);
        var stock = Stock(h.Kernel, Coil1000, Plant)!;
        Assert.Equal((2m, 2m), (stock.Quantity, stock.Reserved));
    }

    [Fact]
    public void E88_lines_that_together_exceed_own_plus_free_are_refused_on_the_line_that_passes_the_bound()
    {
        // [SCENARIO] E88-2: K-2 10 m (line 1), K-2 20 m (line 2) and K-4 1 m (line 2): 31 m > 32 on hand − 2 reserved for
        // the BLANK-B order. stock.reserved on lines[2].quantity (the first two lines fit); nothing written.
        var (h, frame, other) = FrameReserved();

        var result = h.Refuse(Consume(frame, Dec(3), Comp(1, 10m, lot: "K-2"), Comp(2, 20m, lot: "K-2"), Comp(2, 1m, lot: "K-4")));

        var error = result.Errors.First(e => e.Code == "stock.reserved");
        Assert.Equal("lines[2].quantity", error.Field);
        Assert.DoesNotContain(result.Errors, e => e.Field is "lines[0].quantity" or "lines[1].quantity");
        Assert.Equal(2m, ReservationOf(h.Kernel, Coil1000, other)!.Quantity);
        Assert.Equal(20m, ReservationOf(h.Kernel, Coil1000, frame, 2)!.Quantity);
    }

    [Fact]
    public void E88_another_orders_lot_reservation_still_blocks_its_lot()
    {
        // [SCENARIO] E88-3: the BLANK-B order's 2 m are set to lot K-4. The FRAME order's K-2 10 m (line 1) and K-4 1 m
        // (line 2): 11 m is within its own 30 m, but lot K-4 has 2 m less 2 m reserved by the other order = 0, so the
        // second line is refused stock.reserved (lines[1].quantity). Without the K-4 line the command commits.
        var (h, frame, other) = FrameReserved();
        h.Run(new ReserveProductionMaterial(Id(), other, 1, 2m, Lot: "K-4"));

        var error = Error(h.Refuse(Consume(frame, Dec(3), Comp(1, 10m, lot: "K-2"), Comp(2, 1m, lot: "K-4"))), "stock.reserved");
        Assert.Equal("lines[1].quantity", error.Field);

        h.Run(Consume(frame, Dec(3), Comp(1, 10m, lot: "K-2"), Comp(2, 1m, lot: "K-2")));
        Assert.Equal(2m, ReservationOf(h.Kernel, Coil1000, other)!.Quantity);
        Assert.Equal(2m, h.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, Coil1000, "K-4"))!.Quantity);
    }

    // --- one component line, two consumption lines (COIL-2000) -----------------------------------------------------------

    /// <summary>
    /// G-COIL; MO-80 BLANK 14 (21 m COIL-2000) released and its reservation set to lot K-1; MO-81 BLANK 26 (39 m) released,
    /// reserving the other 39 m (no lot). Nothing of COIL-2000 is free.
    /// </summary>
    private static (ManufacturingHarness H, string Mo80, string Mo81) AllReserved()
    {
        var h = CoilHarness();
        var mo80 = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        h.Run(Release(mo80, Dec(2)));
        h.Run(new ReserveProductionMaterial(Id(), mo80, 1, 21m, Lot: "K-1"));
        var mo81 = OrderNo(h.Run(CreateOrder(Blank, 26m, Dec(2))));
        h.Run(Release(mo81, Dec(2)));
        var stock = Stock(h.Kernel, Coil2000, Plant)!;
        Assert.Equal((60m, 60m), (stock.Quantity, stock.Reserved));
        Assert.Equal(39m, ReservationOf(h.Kernel, Coil2000, mo81)!.Quantity);
        return (h, mo80, mo81);
    }

    [Fact]
    public void E88_two_lines_of_one_component_line_that_together_equal_its_reservation_are_accepted()
    {
        // [SCENARIO] E88-1 (one component line): MO-80 consumes K-1 10 m and K-1 11 m in one command (= its 21 m reservation, nothing free).
        var (h, mo80, mo81) = AllReserved();

        var result = h.RunSimulated(Consume(mo80, Dec(3), Comp(1, 10m, lot: "K-1"), Comp(1, 11m, lot: "K-1")));

        Assert.True(result.Committed);
        Assert.Equal(0m, ReservationOf(h.Kernel, Coil2000, mo80)?.Quantity ?? 0m);
        Assert.Equal(39m, ReservationOf(h.Kernel, Coil2000, mo81)!.Quantity);
        var stock = Stock(h.Kernel, Coil2000, Plant)!;
        Assert.Equal((39m, 39m), (stock.Quantity, stock.Reserved));
    }

    [Fact]
    public void E88_two_lines_that_together_exceed_the_orders_reservation_plus_free_stock_are_refused_on_the_second_line()
    {
        // [SCENARIO] E88-2 (one component line): MO-80 consumes K-1 11 m and K-1 11 m (22 > 0 free + 21 own): stock.reserved on lines[1].quantity;
        // the first line alone (11 ≤ 21) is within the bound. Then 22 m on one line: lines[0].quantity.
        var (h, mo80, _) = AllReserved();

        var error = Error(h.Refuse(Consume(mo80, Dec(3), Comp(1, 11m, lot: "K-1"), Comp(1, 11m, lot: "K-1"))), "stock.reserved");
        Assert.Equal("lines[1].quantity", error.Field);

        var single = Error(h.Refuse(Consume(mo80, Dec(3), Comp(1, 22m, lot: "K-1"))), "stock.reserved");
        Assert.Equal("lines[0].quantity", single.Field);

        Assert.Equal(21m, ReservationOf(h.Kernel, Coil2000, mo80)!.Quantity);
    }

    [Fact]
    public void E88_another_orders_reservation_still_blocks_a_multi_line_consumption()
    {
        // [SCENARIO] E88-3 (one component line): MO-81 (39 m reserved, no lot) consumes K-1 20 m and 20 m: lot K-1 has 60 m less MO-80's 21 m
        // = 39 m for it, so the second line is refused stock.reserved (lines[1].quantity). 19 m and 20 m (= 39) commit,
        // and leave MO-80's 21 m of K-1 untouched.
        var (h, mo80, mo81) = AllReserved();

        var error = Error(h.Refuse(Consume(mo81, Dec(3), Comp(1, 20m, lot: "K-1"), Comp(1, 20m, lot: "K-1"))), "stock.reserved");
        Assert.Equal("lines[1].quantity", error.Field);

        h.Run(Consume(mo81, Dec(3), Comp(1, 19m, lot: "K-1"), Comp(1, 20m, lot: "K-1")));
        Assert.Equal(0m, ReservationOf(h.Kernel, Coil2000, mo81)?.Quantity ?? 0m);
        Assert.Equal(21m, ReservationOf(h.Kernel, Coil2000, mo80)!.Quantity);
        var stock = Stock(h.Kernel, Coil2000, Plant)!;
        Assert.Equal((21m, 21m), (stock.Quantity, stock.Reserved));
    }

    [Fact]
    public void E88_a_multi_line_stock_issue_still_respects_every_reservation()
    {
        // [SCENARIO] E88-4 (guard: the netting is only for the consuming order's own reservation): with MO-80 at 21 m of
        // K-1 and 39 m free, an issue of K-1 20 m and 20 m is refused on lines[1].quantity; 19 m and 20 m post.
        var h = CoilHarness();
        var mo80 = OrderNo(h.Run(CreateOrder(Blank, 14m, Dec(2))));
        h.Run(Release(mo80, Dec(2)));
        h.Run(new ReserveProductionMaterial(Id(), mo80, 1, 21m, Lot: "K-1"));

        var error = Error(h.Refuse(StockOut(Dec(3), Plant, ILine(Coil2000, 20m, lot: "K-1"), ILine(Coil2000, 20m, lot: "K-1"))), "stock.reserved");
        Assert.Equal("lines[1].quantity", error.Field);

        h.Run(StockOut(Dec(3), Plant, ILine(Coil2000, 19m, lot: "K-1"), ILine(Coil2000, 20m, lot: "K-1")));
        Assert.Equal(21m, ReservationOf(h.Kernel, Coil2000, mo80)!.Quantity);
    }

    // --- the property --------------------------------------------------------------------------------------------------

    private static readonly string[] Lots = ["K-2", "K-4"];

    /// <summary>A reservation to set: no lot (null), K-2 or K-4, and a quantity.</summary>
    private sealed record Reserve(string? Lot, int Quantity)
    {
        public override string ToString() => $"{Lot ?? "any"} {Quantity}";
    }

    private sealed record Case(Reserve Other, Reserve Own1, Reserve Own2, (int Line, string Lot, int Quantity)[] Lines)
    {
        public override string ToString() =>
            $"other {Other}, own line 1 {Own1}, own line 2 {Own2}, lines {string.Join(" + ", Lines.Select(l => $"L{l.Line} {l.Lot} {l.Quantity}"))}";
    }

    private static Gen<Reserve> GenReserve(int max) =>
        Gen.Select(Gen.Int[0, 2], Gen.Int[1, max], (lot, quantity) => new Reserve(lot == 0 ? null : Lots[lot - 1], quantity));

    private static readonly Gen<(int, string, int)> GenLine =
        Gen.Select(Gen.Int[1, 2], Gen.Int[0, 1], Gen.Int[1, 16], (line, lot, quantity) => (line, Lots[lot], quantity));

    private static readonly Gen<Case> GenCase =
        Gen.Select(GenReserve(30), GenReserve(10), GenReserve(20), GenLine.Array[1, 3], (other, own1, own2, lines) => new Case(other, own1, own2, lines));

    /// <summary>
    /// The oracle of E88: applies the lines in order, each consuming its lot and lowering its own component line's
    /// reservation by use (the part for the consumed lot, then the part for no lot, then other lots in ordinal order), and
    /// returns the first line after which reserved exceeds on hand, for a lot (lot reservations) or for the item and
    /// location (every reservation); null when none does. Since a line lowers on hand by its quantity and reserved by at
    /// most as much, the slack only shrinks, so this is the first line whose running sum passes its bound: Σ lines ≤ on
    /// hand − the reservations that are not the consumed lines' own (what remains of the own ones after use included).
    /// </summary>
    private static int? FirstLineOver(
        IReadOnlyDictionary<string, decimal> onHandByLot,
        IReadOnlyList<LotReservation> others,
        IReadOnlyDictionary<int, IReadOnlyList<LotReservation>> own,
        IReadOnlyList<(int Line, string Lot, int Quantity)> lines)
    {
        var onHand = new Dictionary<string, decimal>(onHandByLot, StringComparer.Ordinal);
        var parts = own.ToDictionary(o => o.Key, o => o.Value.Select(l => (l.Lot, l.Quantity)).ToList());
        for (var i = 0; i < lines.Count; i++)
        {
            var (line, lot, quantity) = lines[i];
            onHand[lot] -= quantity;
            var left = (decimal)quantity;
            var order = parts[line]
                .Select((p, index) => (p, index))
                .OrderBy(x => x.p.Lot == lot ? 0 : x.p.Lot is null ? 1 : 2)
                .ThenBy(x => x.p.Lot ?? "", StringComparer.Ordinal)
                .Select(x => x.index)
                .ToArray();
            foreach (var index in order)
            {
                var take = Math.Min(left, parts[line][index].Quantity);
                parts[line][index] = (parts[line][index].Lot, parts[line][index].Quantity - take);
                left -= take;
            }

            var reserved = others.Select(o => (o.Lot, o.Quantity)).Concat(parts.Values.SelectMany(p => p)).ToArray();
            if (onHand.Values.Sum() < reserved.Sum(r => r.Quantity) || Lots.Any(l => onHand[l] < reserved.Where(r => r.Lot == l).Sum(r => r.Quantity)))
            {
                return i;
            }
        }

        return null;
    }

    /// <summary>
    /// For random reservations of another order (BLANK-B 10, 30 m open) and of both component lines of a FRAME order of
    /// 10 (10 m and 20 m open; each no lot, K-2 or K-4; a reservation above what is available is refused and leaves the
    /// line's earlier one) and 1–3 consumption lines of the FRAME order (component line 1 or 2, K-2 or K-4) on one command:
    /// the command is accepted iff Σ lines ≤ on hand − others' reservations per lot and for COIL-1000 at PLANT, where
    /// "others" are every reservation but what the consumed lines' own reservations give up by use (<see cref="FirstLineOver"/>;
    /// the other component line of the same order counts as another's); a refusal
    /// within the physical stock names, in its first stock.reserved, the first line whose running sum passes a bound; after
    /// an acceptance 0 ≤ reserved ≤ on hand in total and per lot, the other order's reservation is unchanged and each own
    /// line's reservation is lowered by what was consumed on it.
    /// </summary>
    /// <summary>
    /// Scripted cases run before the random ones, so the cases the review found are always covered (as erratum E6 did for
    /// M1's coverage): the two own lines netted across a command (refused today), the per-lot bound, a line of the other
    /// component line, and a mix of lots.
    /// </summary>
    private static readonly Case[] Scripted =
    [
        new(new Reserve(null, 9), new Reserve("K-2", 8), new Reserve("K-2", 8), [(2, "K-2", 7), (1, "K-2", 15)]),
        new(new Reserve(null, 2), new Reserve(null, 10), new Reserve(null, 20), [(1, "K-2", 10), (2, "K-2", 20)]),
        new(new Reserve(null, 2), new Reserve(null, 10), new Reserve(null, 20), [(1, "K-2", 10), (2, "K-2", 20), (2, "K-4", 1)]),
        new(new Reserve("K-2", 15), new Reserve(null, 3), new Reserve(null, 1), [(1, "K-2", 6), (1, "K-2", 10)]),
        new(new Reserve("K-2", 19), new Reserve(null, 5), new Reserve("K-2", 12), [(2, "K-2", 10)]),
        new(new Reserve("K-4", 2), new Reserve(null, 10), new Reserve(null, 20), [(1, "K-2", 10), (2, "K-4", 1)]),
        new(new Reserve(null, 12), new Reserve("K-4", 2), new Reserve("K-2", 18), [(1, "K-4", 2), (2, "K-2", 16), (2, "K-2", 2)]),
    ];

    [Fact]
    public void E88_property_a_consumption_is_accepted_iff_its_lines_fit_on_hand_less_the_others_reservations()
    {
        foreach (var c in Scripted)
        {
            Check(c);
        }

        GenCase.Sample(Check, iter: 80, print: c => c.ToString());
    }

    private static void Check(Case c)
    {
        // Both orders released before GR-80, so release reserves nothing; then the reservations of the case.
        var h = CoilItemsHarness(FrameItem());
        var other = OrderNo(h.Run(CreateOrder(BlankB, 10m, Dec(1))));
        var own = OrderNo(h.Run(CreateOrder(Frame, 10m, Dec(1))));
        h.Run(Release(other, Dec(1)));
        h.Run(Release(own, Dec(1)));
        foreach (var command in Gr80())
        {
            h.Run(command);
        }

        h.Execute(new ReserveProductionMaterial(Id(), other, 1, c.Other.Quantity, Lot: c.Other.Lot));
        h.Execute(new ReserveProductionMaterial(Id(), own, 1, c.Own1.Quantity, Lot: c.Own1.Lot));
        h.Execute(new ReserveProductionMaterial(Id(), own, 2, c.Own2.Quantity, Lot: c.Own2.Lot));

        var onHand = Lots.ToDictionary(l => l, l => h.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, Coil1000, l))?.Quantity ?? 0m, StringComparer.Ordinal);
        var others = ReservationOf(h.Kernel, Coil1000, other)?.Lots ?? [];
        var othersTotal = others.Sum(l => l.Quantity);
        var ownBefore = new[] { 1, 2 }.ToDictionary(l => l, l => ReservationOf(h.Kernel, Coil1000, own, l)?.Lots ?? []);
        var firstOver = FirstLineOver(onHand, others, ownBefore, c.Lines);

        var physical = Lots.All(l => c.Lines.Where(x => x.Lot == l).Sum(x => x.Quantity) <= onHand[l]);
        var result = h.Execute(Consume(own, Dec(3), [.. c.Lines.Select(l => Comp(l.Line, l.Quantity, lot: l.Lot))]));

        Assert.True(result.Committed == (firstOver is null), $"{c}: on hand {Json(onHand)}, others {Json(others)}, own {Json(ownBefore)}; expected {(firstOver is null ? "accepted" : $"refused at line {firstOver}")}, got {(result.Committed ? "accepted" : Json(result.Errors))}");
        if (firstOver is { } index)
        {
            if (physical)
            {
                // The first stock.reserved names the first line over its bound (later lines may be named too).
                var error = result.Errors.First(e => e.Code == "stock.reserved");
                Assert.Equal($"lines[{index}].quantity", error.Field);
            }

            return;
        }

        var stock = Stock(h.Kernel, Coil1000, Plant)!;
        Assert.InRange(stock.Reserved, 0m, stock.Quantity);
        foreach (var lot in Lots)
        {
            var lotOnHand = h.Kernel.State<StockLotState>(InventoryStreams.Lot(Company, Coil1000, lot))?.Quantity ?? 0m;
            Assert.InRange(stock.ReservedByLot.Where(r => r.Lot == lot).Sum(r => r.Quantity), 0m, lotOnHand);
        }

        Assert.Equal(othersTotal, ReservationOf(h.Kernel, Coil1000, other)?.Quantity ?? 0m);
        foreach (var line in new[] { 1, 2 })
        {
            var consumed = c.Lines.Where(l => l.Line == line).Sum(l => l.Quantity);
            Assert.Equal(Math.Max(0m, ownBefore[line].Sum(l => l.Quantity) - consumed), ReservationOf(h.Kernel, Coil1000, own, line)?.Quantity ?? 0m);
        }
    }
}
