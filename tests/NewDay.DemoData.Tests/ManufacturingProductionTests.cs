using System.Text.Json;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD102, DD107, DD112, DD117 (V19) and DD118 on the small manufacturing run (docs/specs/demo-data.md 4b.5, 4b.7, 4b.8,
/// 4b.10): every production order followed through the kernel's log: released on its start date, consumed only when
/// covered, timed per operation, output on its last day, closed the next working day; the keyed-double consumption reversed;
/// no late cost notice on a closed order; the quarterly count at <c>PLANT</c>.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingProductionTests(ManufacturingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    private ProductionBook Book => ProductionBook.Of(Run.Kernel.Log);

    private static bool IsLastWorkingDayOfMonth(DateOnly day) => Trading.LastWorkingDay(day) == day;

    [Fact]
    public void DD102_each_order_is_released_on_its_start_date_consumed_once_timed_per_operation_output_on_its_last_day_and_closed_the_next_working_day()
    {
        // [SCENARIO] DD102 (4b.5 M1, M3, M4; 4b.7).
        var book = Book;
        var items = ManufacturingItems.Of(Run.Log);
        Assert.InRange(book.Orders.Count, 25, 60);
        var released = 0;
        var closed = 0;
        foreach (var order in book.Orders.Values)
        {
            if (order.ReleasedOn is not { } release)
            {
                // A draft order: its start date is after Today, else M3 would have released it.
                Assert.True(order.StartDate > Manufacturing.Today, $"{order.No} starts {order.StartDate} but was never released.");
                Assert.Empty(order.Postings);
                continue;
            }

            released++;

            // M3 releases a draft on the first working day on or after its start date; the WIP story (4b.10) may release the
            // draft with the earliest start date early, on a month's last working day (erratum DME11 allows both).
            var onStart = order.StartDate;
            while (!Demo.IsWorkingDay(onStart))
            {
                onStart = onStart.AddDays(1);
            }

            Assert.True(release == onStart || (release < onStart && IsLastWorkingDayOfMonth(release)), $"{order.No} starts {order.StartDate} but was released {release}.");

            var live = order.Live.ToArray();
            var consumption = live.Where(p => p.Kind == "consumption").ToArray();
            var time = live.Where(p => p.Kind == "time").ToArray();
            var output = live.Where(p => p.Kind == "output").ToArray();
            if (consumption.Length == 0)
            {
                Assert.Empty(time);
                Assert.Empty(output);
                continue;
            }

            // One consumption with every component line (consumed only when covered, 4b.7).
            var consumed = Assert.Single(consumption);
            Assert.Equal(
                order.Components.Select(c => c.Get("lineNo").GetInt32()).Order(),
                consumed.Lines.Select(l => l.Get("componentLineNo").GetInt32()).Distinct().Order());
            foreach (var line in consumed.Lines)
            {
                var item = line.Str("itemNo");
                var quantity = line.Dec("quantity");
                if (items.IsWholeUnit(item))
                {
                    Assert.Equal(Math.Round(quantity), quantity);
                }
                else
                {
                    Assert.True(Manufacturing.Decimals(quantity) <= 3, $"{order.No}: {item} consumed {quantity}, more than 3 decimals.");
                }
            }

            // Time: operations in routing order, from the day of consumption, at most 14 hours per operation a day, one line
            // per operation and day; each operation's hours are its expected hours × f, f in 0.90–1.20.
            Assert.NotEmpty(time);
            Assert.Equal(consumed.Date, time.Min(t => t.Date));
            var byOperation = time.SelectMany(t => t.Lines.Select(l => (t.Date, Op: l.Get("operationNo").GetInt32(), Hours: l.Dec("hours")))).ToArray();
            Assert.All(byOperation.GroupBy(x => (x.Date, x.Op)), g => Assert.Single(g));
            Assert.All(byOperation, x => Assert.InRange(x.Hours, 0.000001m, 14m));
            var operations = order.Operations.OrderBy(o => o.Get("operationNo").GetInt32()).ToArray();
            Assert.Equal(Manufacturing.RoutingOf(order.Item), operations.Select(o => o.Str("workCenterCode")));
            DateOnly? previousLast = null;
            foreach (var operation in operations)
            {
                var no = operation.Get("operationNo").GetInt32();
                var mine = byOperation.Where(x => x.Op == no).ToArray();
                if (mine.Length == 0)
                {
                    Assert.Empty(output);
                    continue;
                }

                if (previousLast is { } p)
                {
                    Assert.True(mine.Min(x => x.Date) >= p, $"{order.No}: operation {no} starts before the previous one ends.");
                }

                previousLast = mine.Max(x => x.Date);
                if (output.Length > 0)
                {
                    var ratio = mine.Sum(x => x.Hours) / operation.Dec("expectedHours");
                    Assert.InRange(ratio, 0.895m, 1.205m);
                }
            }

            if (output.Length == 0)
            {
                continue;
            }

            // Output of the order's quantity into PLANT on the day of the last time posting; on a month's last working day
            // the WIP story may hold it to the next working day (4b.10).
            var made = Assert.Single(output);
            Assert.Equal(order.Quantity, made.Lines.Sum(l => l.Dec("quantity")));
            var lastTime = time.Max(t => t.Date);
            Assert.True(made.Date == lastTime || (IsLastWorkingDayOfMonth(lastTime) && made.Date == Trading.NextWorkingDay(lastTime)), $"{order.No}: last time {lastTime}, output {made.Date}.");

            if (order.ClosedOn is { } close)
            {
                closed++;
                Assert.Equal(Trading.NextWorkingDay(made.Date), close);
            }
            else
            {
                Assert.True(Trading.NextWorkingDay(made.Date) > Manufacturing.Today, $"{order.No} was output {made.Date} and never closed.");
            }
        }

        Assert.True(released >= 15, $"{released} orders released.");
        Assert.True(closed >= 15, $"{closed} orders closed (4b.9: at least 15).");

        // The closes are the owner's M1, reason "Order complete".
        Assert.All(Run.Commands.Where(c => c.Name == "production.close-order"), c =>
        {
            Assert.Equal(DemoActorRole.Owner, c.Plan.Actor);
            Assert.Equal("Order complete", c.Plan.Provenance.Reason);
        });
    }

    [Fact]
    public void DD102_a_desk_s_frame_is_output_on_an_earlier_day_than_the_desk_s_consumption()
    {
        // [SCENARIO] DD102, last clause; 4b.10 "Two levels".
        var book = Book;
        var frameOutputs = book.Postings("output").Where(p => p.ReversedOn is null && Manufacturing.IsFrame(book.Orders[p.OrderNo].Item)).ToArray();
        Assert.NotEmpty(frameOutputs);
        var deskConsumptions = book.Postings("consumption").Where(p => p.ReversedOn is null && Manufacturing.IsDesk(book.Orders[p.OrderNo].Item)).ToArray();
        Assert.Contains(deskConsumptions, c =>
        {
            var frame = Manufacturing.FrameOf(book.Orders[c.OrderNo].Item);
            return frameOutputs.Any(o => book.Orders[o.OrderNo].Item == frame && o.Date < c.Date);
        });

        // Inbound lines of a plan are not available until it commits: no desk consumes a frame output in the same plan.
        var planOf = Run.Kernel.Audit.ToDictionary(a => a.CommandId, a => a.PlanId);
        Assert.All(deskConsumptions, c => Assert.DoesNotContain(frameOutputs, o => planOf[o.CommandId] == planOf[c.CommandId]));
    }

    [Fact]
    public void DD107_on_15_October_one_consumption_is_keyed_with_a_line_doubled_reversed_the_same_day_and_posted_again_right()
    {
        // [SCENARIO] DD107 (4b.10 Reversal): the first order consumed that day whose doubled line was covered.
        var book = Book;
        var reversed = book.Orders.Values.SelectMany(o => o.Postings).Where(p => p.ReversedOn is not null).ToArray();
        var wrong = Assert.Single(reversed);
        Assert.Equal("consumption", wrong.Kind);
        Assert.Equal(Manufacturing.ReversalDay, wrong.Date);
        Assert.Equal(Manufacturing.ReversalDay, wrong.ReversedOn);

        var firstThatDay = book.Postings("consumption").First(p => p.Date == Manufacturing.ReversalDay);
        Assert.Equal(wrong.DocumentNo, firstThatDay.DocumentNo);

        var right = Assert.Single(book.Orders[wrong.OrderNo].Live, p => p.Kind == "consumption");
        Assert.Equal(Manufacturing.ReversalDay, right.Date);
        Assert.True(right.Position > wrong.ReversedAt, "The right consumption was posted before the reversal.");

        // Exactly one line doubled; the others equal.
        var rightLines = right.Lines.ToDictionary(l => l.Get("componentLineNo").GetInt32(), l => l.Dec("quantity"));
        var wrongLines = wrong.Lines.ToDictionary(l => l.Get("componentLineNo").GetInt32(), l => l.Dec("quantity"));
        Assert.Equal(rightLines.Keys.Order(), wrongLines.Keys.Order());
        var doubled = wrongLines.Where(kv => kv.Value != rightLines[kv.Key]).ToArray();
        var line = Assert.Single(doubled);
        Assert.Equal(2m * rightLines[line.Key], line.Value);

        // Reversed by the owner with reason "Wrong quantity keyed", in a plan of its own; the right consumption in the next
        // plan of the stock stage on the same day (erratum DME12): wrong consumption < reversal < re-post, adjacent.
        var reverse = Assert.Single(Run.Commands, c => c.Name == "production.reverse-posting");
        Assert.Equal(DemoActorRole.Owner, reverse.Plan.Actor);
        Assert.Equal("Wrong quantity keyed", reverse.Plan.Provenance.Reason);
        Assert.Equal(wrong.DocumentNo, reverse.Json.Str("documentNo"));
        Assert.Equal(Manufacturing.ReversalDay, reverse.Json.Date("postingDate"));
        var reversalPlan = Assert.Single(reverse.Plan.Plan.Commands);
        Assert.Equal("production.reverse-posting", Demo.ContractName(reversalPlan));

        var planOf = Run.Kernel.Audit.ToDictionary(a => a.CommandId, a => a.PlanId);
        var dayPlans = Run.Plans.Where(p => p.BusinessDate == Manufacturing.ReversalDay && p.Lane == Trading.StockLane).Select(p => p.Plan.PlanId).ToList();
        var wrongAt = dayPlans.IndexOf(planOf[wrong.CommandId]);
        var reverseAt = dayPlans.IndexOf(reverse.Plan.Plan.PlanId);
        var rightAt = dayPlans.IndexOf(planOf[right.CommandId]);
        Assert.True(wrongAt >= 0 && reverseAt > wrongAt, $"The reversal (plan {reverseAt}) does not follow the wrong consumption (plan {wrongAt}) on {Manufacturing.ReversalDay}.");
        Assert.Equal(reverseAt + 1, rightAt);
    }

    [Fact]
    public void DD117_V19_production_postings_are_dated_between_release_and_close_and_never_go_backwards_within_an_order()
    {
        // [SCENARIO] DD117, V19.
        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == "V19");
        Assert.True(check.Passed, string.Join("; ", check.Findings));

        foreach (var order in Book.Orders.Values.Where(o => o.Postings.Count > 0))
        {
            Assert.NotNull(order.ReleasedOn);
            Assert.All(order.Postings, p =>
            {
                Assert.True(p.Date >= order.ReleasedOn, $"{p.DocumentNo} of {order.No} is dated {p.Date}, before the release {order.ReleasedOn}.");
                Assert.True(order.ClosedOn is null || p.Date <= order.ClosedOn, $"{p.DocumentNo} of {order.No} is dated after the close.");
                Assert.True(order.ReleasedAt < p.Position && (order.ClosedAt is null || p.Position < order.ClosedAt));
            });

            // In commit order, posting dates never decrease (production.backdated cannot occur).
            var dates = order.Postings.OrderBy(p => p.Position).Select(p => p.Date).ToArray();
            Assert.Equal(dates.Order(), dates);
            var live = order.Live.ToArray();
            var lastConsumption = live.Where(p => p.Kind == "consumption").Select(p => p.Date).DefaultIfEmpty(DateOnly.MinValue).Max();
            Assert.All(live.Where(p => p.Kind is "time" or "output"), p => Assert.True(p.Date >= lastConsumption));
        }
    }

    [Fact]
    public void DD112_no_cost_notice_reaches_a_closed_order_and_components_are_invoiced_in_EUR_without_a_price_difference()
    {
        // [SCENARIO] DD112 (decision 34).
        var book = Book;
        var closedOrders = book.Orders.Values.Where(o => o.ClosedAt is not null).ToArray();
        Assert.NotEmpty(closedOrders);

        // The production costing worker applies the close's own movement row after production.order-closed (its
        // production.cost-applied covers the close's movementVersion); that one is not a late notice. A late notice is a
        // cost-applied after the close for a version after the close's (a notice batch has fromVersion = toVersion + 1).
        var closeVersion = Run.Kernel.Log.Where(e => e.ContractName == "production.order-closed")
            .Select(e => Demo.Json(e.Event))
            .GroupBy(j => j.Str("orderNo"), StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Last().Get("movementVersion").GetInt64(), StringComparer.Ordinal);
        Assert.All(closedOrders, o =>
        {
            var version = closeVersion[o.No];
            var afterClose = o.CostApplied.Where(c => c.Position > o.ClosedAt).ToArray();
            var late = afterClose.Where(c => !(c.Json.Get("fromVersion").GetInt64() <= version && version <= c.Json.Get("toVersion").GetInt64())).ToArray();
            Assert.True(late.Length == 0, $"{o.No} got a cost-applied after its close (movement version {version}): {string.Join("; ", late.Select(c => c.Json.ToString()))}");
            Assert.True(afterClose.Length <= 1, $"{o.No} got {afterClose.Length} cost-applied events for its close's version after the close.");
        });

        var items = ManufacturingItems.Of(Run.Log);
        var invoicedLines = Run.Events("purchase.receipt-invoiced").SelectMany(e => e.Arr("lines").Select(l => (Invoice: e.Str("invoiceNo"), Line: l)))
            .Where(x => items.IsComponent(x.Line.Str("itemNo"))).ToArray();
        Assert.NotEmpty(invoicedLines);
        Assert.All(invoicedLines, x => Assert.Equal(0m, x.Line.Dec("difference")));
        var componentInvoices = invoicedLines.Select(x => x.Invoice).ToHashSet(StringComparer.Ordinal);
        Assert.All(Run.Events("purchase.invoice-posted").Where(i => componentInvoices.Contains(i.Str("no"))), i => Assert.Equal("EUR", i.Str("currency")));
        Assert.DoesNotContain(Run.Events("stock.movement-posted"), m => Trading.Kind(m) == "price-difference" && items.IsComponent(m.Str("itemNo")));
    }

    [Fact]
    public void DD118_the_count_of_30_September_at_PLANT_takes_a_quarter_of_the_components_less_those_reserved_and_no_made_item()
    {
        // [SCENARIO] DD118 (4b.5 T11; erratum DTE7 for the quarter).
        var items = ManufacturingItems.Of(Run.Log);
        var counts = Run.Commands.Where(c => c.Name == "stock.post-count" && c.Json.Str("locationCode") == Manufacturing.Plant).ToArray();
        var count = Assert.Single(counts);
        Assert.Equal(Manufacturing.CountDay, count.Json.Date("postingDate"));
        Assert.Equal(DemoActorRole.Owner, count.Plan.Actor);
        var lines = count.Json.Arr("lines");
        Assert.NotEmpty(lines);
        Assert.All(lines, l =>
        {
            Assert.True(items.IsComponent(l.Str("itemNo")), $"{l.Str("itemNo")} counted at PLANT is not a component.");
            Assert.True(l.Dec("expectedQuantity") > 0m);
        });

        // Which components: the quarter q = 2 of the components in item number order, less those with an open reservation
        // when the count commits.
        var quarter = Manufacturing.CountQuarterComponents(items.Components, q: 2);
        var counted = lines.Select(l => l.Str("itemNo")).ToHashSet(StringComparer.Ordinal);
        Assert.All(counted, i => Assert.Contains(i, quarter));
        var commandId = count.Json.Id("commandId");
        var at = Run.Kernel.Log.First(e => e.CommandId == commandId).Position;
        var before = Run.Kernel.Log.Where(e => e.Position < at).ToArray();
        var reserved = OpenReservations(ProductionBook.Of(before));
        var stock = StockReplay.Of(before);
        Assert.All(counted, i => Assert.Equal(0m, reserved.GetValueOrDefault(i)));
        Assert.All(quarter.Where(i => reserved.GetValueOrDefault(i) == 0m && stock.At(i, Manufacturing.Plant) > 0m), i => Assert.Contains(i, counted));
        Assert.Contains(quarter, i => reserved.GetValueOrDefault(i) > 0m || stock.At(i, Manufacturing.Plant) > 0m);
    }

    /// <summary>
    /// Open reservations per item (4b.7): per order line, what was reserved, lowered by what was consumed, released at close
    /// or by a reservation release.
    /// </summary>
    private static Dictionary<string, decimal> OpenReservations(ProductionBook book)
    {
        var open = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var order in book.Orders.Values.Where(o => o.ClosedAt is null))
        {
            foreach (var byLine in order.Reservations.GroupBy(r => r.Json.Get("componentLineNo").GetInt32()))
            {
                if (order.ReservationsReleased.Any(r => r.Line == byLine.Key))
                {
                    continue;
                }

                var item = byLine.First().Json.Str("itemNo");
                var reservedQuantity = byLine.Sum(r => r.Json.Dec("quantity"));
                var consumed = order.Live.Where(p => p.Kind == "consumption").SelectMany(p => p.Lines)
                    .Where(l => l.Get("componentLineNo").GetInt32() == byLine.Key).Sum(l => l.Dec("quantity"));
                var left = Math.Max(0m, reservedQuantity - consumed);
                open[item] = open.GetValueOrDefault(item) + left;
            }
        }

        return open;
    }

    [Fact]
    public void Consumption_quantities_follow_the_usage_draw_and_lot_tracked_components_name_their_lots()
    {
        // 4b.7: quantity = expected × (1 + u), u from −2 % to +4 % in whole percent, rounded to whole units for PCS and BOX
        // (half away from zero, at least 1; erratum DME10) and 3 decimals for m and kg; the stories (DD107's doubled line, the abnormal loss) excepted. Lots by the picking
        // rule of 4.6.
        var book = Book;
        var items = ManufacturingItems.Of(Run.Log);
        var ordinary = 0;
        foreach (var posting in book.Postings("consumption").Where(p => p.ReversedOn is null))
        {
            var order = book.Orders[posting.OrderNo];
            foreach (var line in posting.Lines)
            {
                var expected = order.Expected(line.Get("componentLineNo").GetInt32());
                var quantity = line.Dec("quantity");
                var whole = items.IsWholeUnit(line.Str("itemNo"));
                if (Enumerable.Range(-2, 7).Any(u => IsDrawn(quantity, expected, u, whole)))
                {
                    ordinary++;
                    continue;
                }

                // The abnormal loss story (4b.10): one line in November, 12 % over.
                Assert.Equal(11, posting.Date.Month);
                Assert.InRange(quantity / expected, 1.10m, 1.14m + (whole ? 1m / expected : 0m));
            }
        }

        Assert.True(ordinary > 0);

        // Lot-tracked components are consumed with their lots, earliest expiry first among what is on hand at PLANT.
        var lotItems = items.Components.Where(i => items.Tracking(i) == "lot").ToHashSet(StringComparer.Ordinal);
        var lotLines = book.Postings("consumption").SelectMany(p => p.Lines).Where(l => lotItems.Contains(l.Str("itemNo"))).ToArray();
        Assert.NotEmpty(lotLines);
        Assert.All(lotLines, l => Assert.False(string.IsNullOrEmpty(l.StrOrNull("lot")), "A lot-tracked component was consumed without its lot."));
    }

    /// <summary>
    /// Whether <paramref name="quantity"/> is a usage draw of <paramref name="u"/> % on <paramref name="expected"/>: whole units
    /// half away from zero with a minimum of 1 (erratum DME10); m and kg to 3 decimals (the midpoint rule is not specified, so
    /// either is accepted).
    /// </summary>
    private static bool IsDrawn(decimal quantity, decimal expected, int u, bool whole)
    {
        var raw = expected * (1m + (u / 100m));
        return whole
            ? quantity == Math.Max(1m, Math.Round(raw, 0, MidpointRounding.AwayFromZero))
            : quantity == Math.Round(raw, 3, MidpointRounding.AwayFromZero) || quantity == Math.Round(raw, 3, MidpointRounding.ToEven);
    }
}
