using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Planning;

namespace NewDay.DemoData;

/// <summary>
/// The stock stage of <c>manufacturing-company@1</c> (docs/specs/demo-data.md 4b.5): M0, M1, T1, T2, T3, M2, M3, M4, T4,
/// T5, T6, T7, T9, T10, T11, T12, each plan decided after the one before it applied. M steps are <c>manufacturing@1</c>'s
/// plans, T steps <c>trading@1</c>'s.
/// </summary>
internal sealed partial class ManufacturingCompany
{
    private readonly List<OrderInfo> _orders = [];
    private readonly Dictionary<string, List<WorkCenterRate>> _rates = new(StringComparer.Ordinal);
    private readonly HashSet<DateOnly> _reversed = [];
    private readonly HashSet<DateOnly> _abnormal = [];
    private bool _bomChanged;
    private bool _bomClosed;

    private protected override IEnumerable<PlanDraft> StockStage(DateOnly day)
    {
        // Each step is asked for its plans only after the previous step's plans committed.
        Func<IEnumerable<PlanDraft>>[] steps =
        [
            () => NewYear(day),
            () => BomChange(day),
            () => CloseFinished(day),
            () => Receive(day),
            () => InvoiceReceipts(day),
            () => ReturnToVendor(day),
            () => WeeklyPlan(day),
            () => Release(day),
            () => Produce(day),
            () => CreateSalesOrders(day),
            () => ReleaseAndShip(day),
            () => InvoiceShipments(day),
            () => CustomerReturns(day),
            () => DamagedGoods(day),
            () => BinMoves(day),
            () => Counts(day),
            () => Reorder(day),
        ];
        foreach (var step in steps)
        {
            foreach (var plan in step())
            {
                yield return plan;
            }
        }
    }

    private static (Command Command, Action<IReadOnlyList<Event>>? Then) Step(Command command, Action<IReadOnlyList<Event>>? then) => (command, then);

    // ---------------------------------------------------------------- M0 the new year

    /// <summary>
    /// M0 (4b.5): on the first working day of each January after Start's year, new rate versions (+4 %), new sourcing
    /// versions (+3 %), <c>STD-{yyyy}</c> set, rolled up and activated; in the January after the BOM change story, <c>DESK-140</c>
    /// <c>V1</c> closed in a plan of its own.
    /// </summary>
    private IEnumerable<PlanDraft> NewYear(DateOnly day)
    {
        if (day.Month != 1 || day.Year <= _run.Start.Year || WorkingDayOfMonth(day, 1) != day)
        {
            yield break;
        }

        var newYear = new DateOnly(day.Year, 1, 1);
        var commands = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var w in WorkCenters)
        {
            var rates = _rates.TryGetValue(w.Code, out var r) ? r : _rates[w.Code] = [new WorkCenterRate(_run.Start, w.Labour, w.Machine)];
            var last = rates[^1];
            rates.Add(new WorkCenterRate(newYear, Money(last.LabourRate * 1.04m), Money(last.MachineRate * 1.04m)));
            commands.Add((new UpdateWorkCenter(G, w.Code, Rates: [.. rates]), null));
        }

        foreach (var c in _components)
        {
            foreach (var s in CurrentPrices(c).ToArray())
            {
                var next = s with { ValidFrom = newYear, Price = Money(s.Price * 1.03m) };
                _sourcing.Add(next);
                commands.Add((new SetSourcing(G, c.No, s.Vendor.Id, newYear, next.Price, "EUR", s.LeadTime, ComponentMinimumQuantity(c), c.Pack), null));
            }
        }

        commands.AddRange(StandardCostCommands(day.Year, newYear, day).Select(c => (c, (Action<IReadOnlyList<Event>>?)null)));
        foreach (var plan in StockPlans(day, "new-year", DemoActorRole.Owner, "standard-cost", $"New year {day.Year}: raise the work center rates by 4 % and the component prices by 3 %, and activate the {day.Year} standard costs.", commands, Module))
        {
            yield return plan;
        }

        if (_bomChanged && !_bomClosed)
        {
            yield return StockPlan($"{Iso(day)}/stock/bom-close", DemoActorRole.Owner, "production", "Close the desk's old bill of materials now that the version with the cable tray is valid.", [(new CloseBomVersion(G, "DESK-140", "V1"), _ => _bomClosed = true)], Module);
        }
    }

    /// <summary>The BOM change story (4b.5, standard run): <c>DESK-140</c> <c>V2</c> with a cable tray, valid from the next 1 January.</summary>
    private IEnumerable<PlanDraft> BomChange(DateOnly day)
    {
        if (_run.Small || _bomChanged || day != WorkingDayOfMonth(_run.Start.AddMonths(11), 2) || !_madeByNo.TryGetValue("DESK-140", out var desk))
        {
            yield break;
        }

        var lines = desk.Lines.Select(l => new BomLine(l.Component, l.Per, l.Scrap, AbnormalTolerancePercent: 5m)).Append(new BomLine("TRAY-01", 1m, 0m, AbnormalTolerancePercent: 5m)).ToArray();
        yield return StockPlan(
            $"{Iso(day)}/stock/bom-change",
            DemoActorRole.Owner,
            "production",
            "Add the cable tray to the 140 cm desk from the new year, as customers asked for it.",
            [
                (new SaveBomVersion(G, "DESK-140", "V2", new DateOnly(day.Year + 1, 1, 1), lines, BomKind.Standard), null),
                (new CertifyBomVersion(G, "DESK-140", "V2"), _ => _bomChanged = true),
            ],
            Module);
    }

    // ---------------------------------------------------------------- M1 close

    /// <summary>M1: close every order whose output was on an earlier working day (owner, reason "Order complete").</summary>
    private IEnumerable<PlanDraft> CloseFinished(DateOnly day)
    {
        var steps = _orders.Where(o => o.OutputOn < day && !o.Closed)
            .Select(o => Step(new CloseProductionOrder(G, o.No, day), (_ => o.Closed = true)))
            .ToList();
        return StockPlans(day, "close", DemoActorRole.Owner, "production", "Order complete", steps, Module);
    }

    // ---------------------------------------------------------------- M2 the weekly MRP run (4b.6)

    /// <summary>Start's first working day and every Monday, or the next working day when it is not one.</summary>
    private bool IsMrpDay(DateOnly day)
    {
        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        return day == NextWorkingDay(_run.Start) || (monday >= _run.Start && NextWorkingDay(monday) == day);
    }

    /// <summary>The last MRP day of the run: the last on or before the last stock day (Today, or the working day before it).</summary>
    private DateOnly LastMrpDay
    {
        get
        {
            var day = IsWorkingDay(_run.Today) ? _run.Today : PreviousWorkingDay(_run.Today);
            while (!IsMrpDay(day))
            {
                day = PreviousWorkingDay(day);
            }

            return day;
        }
    }

    /// <summary>The products of the read (4b.6, DME4): every made item with planning parameters at <c>PLANT</c> that is not a frame.</summary>
    private IReadOnlyList<string> PlannedProducts() =>
        [.. _model.MadeAt(Plant).Where(i => !(_madeByNo.TryGetValue(i, out var m) && m.IsFrame)).Order(StringComparer.Ordinal)];

    private IEnumerable<PlanDraft> WeeklyPlan(DateOnly day)
    {
        if (!IsMrpDay(day))
        {
            yield break;
        }

        var setId = "MRP-" + Iso(day);
        var products = PlannedProducts();
        IReadOnlyList<ProposalInput> proposals;
        string? basis;
        if (_reads.Set(setId) is { } stored)
        {
            // A resumed run (DD120): the day was planned before, so the save is rebuilt from what was saved.
            proposals = [.. stored.Proposals.Select(p => Input(p.Id, p.Kind, p.ItemNo, p.DueDate, p.Quantity ?? 0m, p.StartDate, p.OrderDate, p.BomAlternative, p.VendorId, p.UnitPrice, p.Currency))];
            basis = stored.Basis;
        }
        else if (_reads.Replaying)
        {
            // Before the resume point (erratum DME29): the day was planned before and nothing was saved, so its read had no
            // proposals. Reading again would see later state.
            yield break;
        }
        else
        {
            var rows = _reads.Proposals(day, Plant, products, 28);
            if (rows.Count == 0)
            {
                yield break;
            }

            proposals = [.. rows.Select(r => Input(r.Id, r.Kind, r.ItemNo, r.DueDate, r.Quantity, r.StartDate, r.OrderDate, r.Alternative, r.VendorId, r.UnitPrice, r.Currency))];
            basis = rows[0].Basis;
        }

        if (proposals.Count > DemoEngine.MaxSteps - 2)
        {
            throw new StopRun(DemoRunStatus.Failed, new TypedError(
                "demo.plan-too-large",
                $"The weekly plan of {Iso(day)} has {proposals.Count} proposals; saved and accepted with their orders it would not fit one plan.",
                "proposals",
                "max-250-steps",
                args: new Dictionary<string, string>(StringComparer.Ordinal) { ["setId"] = setId, ["proposals"] = proposals.Count.ToString(CultureInfo.InvariantCulture) }));
        }

        var note = "Weekly plan " + day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture);
        var created = new List<PurchaseOrderInfo>();
        yield return Plan(
            $"{Iso(day)}/stock/mrp",
            StockLane,
            DemoActorRole.Owner,
            "planning",
            Module,
            $"Save this week's material plan for the plant as {setId} and accept every proposal, so its production and purchase orders are created.",
            [
                new SaveProposals(G, Plant, day, proposals, setId, new ProposalScope(products, 28), basis, note),
                new AcceptProposals(G, setId, Reason: "Weekly plan accepted"),
            ],
            result =>
            {
                foreach (var e in result.Steps.SelectMany(s => s.Events).Select(e => e.Event))
                {
                    switch (e)
                    {
                        case ProductionOrderCreated o:
                            _orders.Add(new OrderInfo(o, _orders.Count, day));
                            break;
                        case PurchaseOrderCreated po:
                            var vendor = _vendors.First(v => v.Id == po.VendorId);
                            var due = po.Lines.Min(l => l.ExpectedDate ?? po.OrderDate);
                            var expected = NextWorkingDay(due) > day ? NextWorkingDay(due) : NextWorkingDay(day.AddDays(1));
                            created.Add(RegisterPurchaseOrder(po, vendor, expected));
                            break;
                        default:
                            break;
                    }
                }
            });

        var issue = created.Select(o => Step(new IssuePurchaseOrder(G, o.No), (_ => o.Issued = true))).ToList();
        foreach (var plan in StockPlans(day, "mrp-issue", DemoActorRole.Agent, "purchases", "Send the purchase orders of this week's plan to the vendors.", issue, Module))
        {
            yield return plan;
        }
    }

    /// <summary>A proposal as the save takes it (4b.6 step 3), field for field, decimals without trailing zeros.</summary>
    private static ProposalInput Input(string id, ProposalKind kind, string item, DateOnly due, decimal quantity, DateOnly? start, DateOnly? order, string? alternative, Guid? vendor, decimal? price, string? currency) =>
        kind == ProposalKind.Production
            ? new ProposalInput(id, kind, item, due, Plain(quantity), StartDate: start, BomAlternative: alternative ?? "1")
            : new ProposalInput(id, kind, item, due, Plain(quantity), OrderDate: order, VendorId: vendor, UnitPrice: price is { } p ? Plain(p) : null, Currency: currency);

    private static decimal Plain(decimal value) => value / 1.000000000000000000000000000000000m;

    // ---------------------------------------------------------------- M3 release

    /// <summary>
    /// M3: every draft order whose start date is on or before the day, oldest first. On a month's last working day, if no order
    /// has consumed without output, the draft with the earliest start date too (the WIP story, 4b.10).
    /// </summary>
    private IEnumerable<PlanDraft> Release(DateOnly day)
    {
        var drafts = _orders.Where(o => !o.Released).ToList();
        var due = drafts.Where(o => o.StartDate <= day).ToList();
        if (day == LastWorkingDay(day) && !_orders.Any(o => o.ConsumedOn is not null && o.OutputOn is null)
            && drafts.OrderBy(o => o.StartDate).ThenBy(o => o.Seq).FirstOrDefault() is { } early && !due.Contains(early))
        {
            due.Add(early);
        }

        var steps = due.Select(o => Step(new ReleaseProductionOrder(G, o.No, day), (_ => o.Released = true))).ToList();
        return StockPlans(day, "production-release", DemoActorRole.Owner, "production", "Release the production orders that start today, reserving their material.", steps, Module);
    }

    // ---------------------------------------------------------------- M4 produce (4b.7)

    private IEnumerable<PlanDraft> Produce(DateOnly day)
    {
        // The reversal story (4b.10): the first order consumed today whose doubled line is covered, keyed wrong in a plan of
        // its own, reversed in the next, posted right in the one after (DME12).
        OrderInfo? first = null;
        if (ReversalDue(day) && FindReversal() is { } wrong)
        {
            first = wrong.Order;
            string? document = null;
            yield return StockPlan(
                $"{Iso(day)}/stock/consumption-keyed",
                DemoActorRole.Owner,
                "production",
                $"Post the material taken for {wrong.Order.No}.",
                [(new PostProductionConsumption(G, wrong.Order.No, day, wrong.Lines), events => document = events.OfType<ProductionPosted>().First().DocumentNo)],
                Module);
            yield return StockPlan(
                $"{Iso(day)}/stock/consumption-reversal",
                DemoActorRole.Owner,
                "production",
                "Wrong quantity keyed",
                [(new ReverseProductionPosting(G, document!, day), _ => _reversed.Add(MonthStart(day)))],
                Module);
        }

        // Consumption: every released order whose lines are all covered, frames first, then products, then order number.
        var freeTaken = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var lotTaken = new Dictionary<StockKey, decimal>();
        var abnormalDue = AbnormalDue(day);
        var consumption = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        var waiting = _orders.Where(o => o.Released && o.ConsumedOn is null)
            .OrderBy(o => o == first ? 0 : 1).ThenBy(o => o.IsFrame ? 0 : 1).ThenBy(o => o.Seq).ToArray();
        foreach (var order in waiting)
        {
            var quantities = order.Components.Select(c => Usage(order, c)).ToArray();
            var abnormal = -1;
            if (abnormalDue)
            {
                abnormal = Array.FindIndex(order.Components, c => _itemByNo[c.Item].Unit is "M" or "KG");
                if (abnormal >= 0)
                {
                    var over = quantities.ToArray();
                    over[abnormal] = Math.Round(order.Components[abnormal].Expected * 1.12m, 3, MidpointRounding.AwayFromZero);
                    if (Cover(order, over, freeTaken, lotTaken) is { } lines)
                    {
                        abnormalDue = false;
                        consumption.Add(Consume(order, day, lines, () => _abnormal.Add(MonthStart(day))));
                        continue;
                    }
                }
            }

            if (Cover(order, quantities, freeTaken, lotTaken) is { } covered)
            {
                consumption.Add(Consume(order, day, covered, null));
            }
        }

        foreach (var plan in StockPlans(day, "consumption", DemoActorRole.Owner, "production", "Post the material taken for the production orders started today.", consumption, Module))
        {
            yield return plan;
        }

        // Time: the operations scheduled for the day, one line per operation.
        var time = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var order in _orders.Where(o => o.Schedule.Any(s => s.Day == day)).OrderBy(o => o.Seq))
        {
            var lines = order.Schedule.Where(s => s.Day == day).Select(s => new ProductionTimeLine(s.Operation, s.Hours)).ToArray();
            time.Add((new PostProductionTime(G, order.No, day, lines), null));
        }

        foreach (var plan in StockPlans(day, "time", DemoActorRole.Owner, "production", "Post the hours worked on the production orders today.", time, Module))
        {
            yield return plan;
        }

        // Output: the orders whose last operation was today (or held over a month end), into PLANT.
        var output = _orders.Where(o => o.OutputDue == day && o.OutputOn is null).OrderBy(o => o.Seq)
            .Select(o => Step(new PostProductionOutput(G, o.No, day, [new ProductionOutputLine(o.Quantity)]), (_ => o.OutputOn = day)))
            .ToList();
        foreach (var plan in StockPlans(day, "output", DemoActorRole.Owner, "production", "Post the finished products of the orders completed today into the plant's stock.", output, Module))
        {
            yield return plan;
        }
    }

    /// <summary>A consumption step; when it commits the order's operations are scheduled from the day (4b.7).</summary>
    private (Command Command, Action<IReadOnlyList<Event>>? Then) Consume(OrderInfo order, DateOnly day, IReadOnlyList<ProductionConsumptionLine> lines, Action? story) =>
        (new PostProductionConsumption(G, order.No, day, lines), _ =>
        {
            order.ConsumedOn = day;
            Schedule(order, day);
            story?.Invoke();
        });

    /// <summary>
    /// The usage draw of a component line (4b.7): expected × (1 + u), u from −2 % to +4 % (stream
    /// <c>manufacturing/usage</c>); whole units for PCS and BOX (half away from zero, at least 1, DME10), lowered while the
    /// rounding would take more than 5 % over expected; 3 decimals for m and kg.
    /// </summary>
    private decimal Usage(OrderInfo order, Component c)
    {
        var u = (int)_run.Random(Module, $"usage/{order.No}/{c.Line}").NextInt(-2, 5);
        var whole = _itemByNo[c.Item].Unit is "PCS" or "BOX";
        decimal Of(int percent) => whole
            ? Math.Max(1m, Math.Round(c.Expected * (100 + percent) / 100m, 0, MidpointRounding.AwayFromZero))
            : Math.Round(c.Expected * (100 + percent) / 100m, 3, MidpointRounding.AwayFromZero);
        while (u > -2 && Of(u) > c.Expected * 1.05m)
        {
            u--;
        }

        return Of(u);
    }

    /// <summary>
    /// The consumption lines of an order when every line is covered: its reservation plus what is free, less what earlier
    /// lines of the plan take (4b.7); a lot line takes one lot, the first in picking order that holds it all. Null when not.
    /// </summary>
    private List<ProductionConsumptionLine>? Cover(OrderInfo order, decimal[] quantities, Dictionary<string, decimal> freeTaken, Dictionary<StockKey, decimal> lotTaken)
    {
        var lines = new List<ProductionConsumptionLine>();
        var takeFree = new List<(string Item, decimal Quantity)>();
        var takeLot = new List<(StockKey Key, decimal Quantity)>();
        for (var i = 0; i < order.Components.Length; i++)
        {
            var c = order.Components[i];
            var q = quantities[i];
            var own = _model.ReservedFor(order.No, c.Line);
            var free = _model.Free(c.Item, Plant) - freeTaken.GetValueOrDefault(c.Item);
            if (q > own + free)
            {
                return null;
            }

            string? lot = null;
            if (_itemByNo[c.Item].Tracking == ItemTracking.Lot)
            {
                var row = _model.InPickOrder(c.Item, Plant).Where(r => r.Value - lotTaken.GetValueOrDefault(r.Key) >= q).Select(r => (StockKey?)r.Key).FirstOrDefault();
                if (row is not { } key)
                {
                    return null;
                }

                lot = key.Lot;
                takeLot.Add((key, q));
            }

            takeFree.Add((c.Item, Math.Max(0m, q - own)));
            lines.Add(new ProductionConsumptionLine(q, c.Line, Lot: lot));
        }

        foreach (var (item, q) in takeFree)
        {
            freeTaken[item] = freeTaken.GetValueOrDefault(item) + q;
        }

        foreach (var (key, q) in takeLot)
        {
            lotTaken[key] = lotTaken.GetValueOrDefault(key) + q;
        }

        return lines;
    }

    /// <summary>
    /// The order's operations from the consumption day (4b.7): in routing order, each starting the working day after the one
    /// before ended, its hours the expected hours × f, f 90–120 % (stream <c>manufacturing/time</c>), at most 14 a day. The
    /// output is on the last day, held to the next working day when the order consumed and finished on a month's last
    /// working day (the WIP story, 4b.10); since DME21 for every order that consumed in the month's last five working days.
    /// </summary>
    private void Schedule(OrderInfo order, DateOnly day)
    {
        var cursor = day;
        foreach (var op in order.Operations)
        {
            var f = _run.Random(Module, $"time/{order.No}/{op.No}").NextInt(90, 121);
            var left = Math.Max(0.01m, Math.Round(op.Expected * f / 100m, 2, MidpointRounding.AwayFromZero));
            while (true)
            {
                var hours = Math.Min(14m, left);
                order.Schedule.Add((cursor, op.No, hours));
                left -= hours;
                if (left <= 0m)
                {
                    break;
                }

                cursor = NextWorkingDay(cursor.AddDays(1));
            }

            if (op != order.Operations[^1])
            {
                cursor = NextWorkingDay(cursor.AddDays(1));
            }
        }

        // The WIP story (erratum DME21): an order that consumed in the month's last five working days and would finish by
        // the month's last working day waits for its last operation until that day, and its output is held to the next
        // working day.
        var last = LastWorkingDay(day);
        var lastWeek = last;
        for (var n = 0; n < 4; n++)
        {
            lastWeek = PreviousWorkingDay(lastWeek);
        }

        if (day >= lastWeek && cursor <= last)
        {
            // The last time line moves to the month's last working day; a single line on the consumption day is split in
            // two halves, so the time still starts on the day of consumption (4b.7).
            var at = order.Schedule.Count - 1;
            var (when, operation, hours) = order.Schedule[at];
            if (when == day && when != last && hours >= 0.02m)
            {
                var first = Math.Round(hours / 2m, 2, MidpointRounding.AwayFromZero);
                order.Schedule[at] = (when, operation, first);
                order.Schedule.Add((last, operation, hours - first));
            }
            else
            {
                order.Schedule[at] = (last, operation, hours);
            }

            cursor = last;
            order.OutputDue = NextWorkingDay(last.AddDays(1));
        }
        else
        {
            order.OutputDue = cursor;
        }

        // At Today the last Monday's orders are in progress (4b.10, erratum DME23): their output is after Today.
        if (order.CreatedOn >= LastMrpDay && order.OutputDue <= _run.Today)
        {
            order.OutputDue = NextWorkingDay(_run.Today.AddDays(1));
        }
    }

    /// <summary>The reversal story's day (4b.10): once a quarter, on the 15th of its first month or the next working day it can be done.</summary>
    private bool ReversalDue(DateOnly day) =>
        day.Month % 3 == 1 && day >= NextWorkingDay(new DateOnly(day.Year, day.Month, 15)) && !_reversed.Contains(MonthStart(day));

    /// <summary>The abnormal loss story (4b.10): once a half-year, in May and November, from the second working day.</summary>
    private bool AbnormalDue(DateOnly day) =>
        day.Month is 5 or 11 && day >= WorkingDayOfMonth(day, 2) && !_abnormal.Contains(MonthStart(day));

    /// <summary>The order of the reversal story and its wrong lines: the first waiting order that is covered with one line doubled.</summary>
    private (OrderInfo Order, IReadOnlyList<ProductionConsumptionLine> Lines)? FindReversal()
    {
        foreach (var order in _orders.Where(o => o.Released && o.ConsumedOn is null).OrderBy(o => o.IsFrame ? 0 : 1).ThenBy(o => o.Seq))
        {
            var quantities = order.Components.Select(c => Usage(order, c)).ToArray();
            if (Cover(order, quantities, [], []) is null)
            {
                continue;
            }

            for (var i = 0; i < quantities.Length; i++)
            {
                var doubled = quantities.ToArray();
                doubled[i] *= 2;
                if (Cover(order, doubled, [], []) is { } lines)
                {
                    return (order, lines);
                }
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- trading's steps in D3

    /// <summary>
    /// T4 in D3 (4b.5, 4b.9): the day's product orders at <c>PLANT</c> (k = 12, small; 90) and accessory orders at <c>MAIN</c>
    /// (k = 6; 40), never mixed; the forced back order of 4.10 on top. The run's first order is an EU customer's.
    /// </summary>
    private protected override IEnumerable<PlanDraft> CreateSalesOrders(DateOnly day)
    {
        var customers = _customers.Where(c => c.Created && c.Accepted && (c.FromMonth is not { } m || NextWorkingDay(WorkingDayOfMonth(m, 1).AddDays(1)) < day)).ToArray();
        if (customers.Length == 0)
        {
            return [];
        }

        var random = _run.Random(Module, $"orders/{Iso(day)}");
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        if (day == BackOrderDay && BackOrder(day) is { } forced)
        {
            steps.Add(SalesOrder(day, Weighted(random, customers, c => c.Weight), Main, [forced]));
            _backOrderItem = forced.Item.No;
        }

        // Products only to Estonian customers: the pack maps no EU or non-EU VAT treatment and has no general posting setup
        // outside Domestic for PRODUCTS (erratum DME18, reported as a gap).
        var products = _made.Where(m => !m.IsFrame).Select(m => m.Item!).ToArray();
        var domestic = customers.Where(c => c.Country == "EE").ToArray();
        var (accessoryOrders, productOrders) = (DayOrders(day), DayOrders(day, ProductQuota));

        // Shipments at Today (erratum DME24): T5 ships yesterday's orders, so when the working day before the last stock
        // day has no order, the last stock day's orders come a day early (same month, same counts).
        var last = LastStockDay;
        var before = PreviousWorkingDay(last);
        if (MonthStart(before) == MonthStart(last))
        {
            if (day == before && accessoryOrders + productOrders == 0)
            {
                (accessoryOrders, productOrders) = (DayOrders(last), DayOrders(last, ProductQuota));
            }
            else if (day == last && DayOrders(before) + DayOrders(before, ProductQuota) == 0)
            {
                (accessoryOrders, productOrders) = (0, 0);
            }
        }

        foreach (var (count, location, pool, buyers) in new[] { (accessoryOrders, Main, _accessories.ToArray(), customers), (productOrders, Plant, products, domestic) })
        {
            for (var n = 0; n < count; n++)
            {
                var eu = ++_quotaOrders == 1 ? buyers.Where(c => c.Eu).ToArray() : [];
                var customer = Weighted(random, eu.Length > 0 ? eu : buyers, c => c.Weight);
                var left = pool.ToList();
                var lines = random.Choose(30, 25, 20, 12, 8, 5) + 1;
                var picked = new List<(Item Item, decimal Quantity)>();
                for (var k = 0; k < lines && left.Count > 0; k++)
                {
                    var item = Weighted(random, left, i => i.Weight);
                    left.Remove(item);
                    picked.Add((item, random.NextInt(item.MinQuantity, item.MaxQuantity + 1)));
                }

                steps.Add(SalesOrder(day, customer, location, picked));
            }
        }

        return StockPlans(day, "sales-orders", DemoActorRole.Agent, "sales", $"Enter the {steps.Count} orders our customers sent today, at list prices.", steps);
    }

    /// <summary>Components are invoiced at their order price (decision 34).</summary>
    private protected override bool FixedPrice(Item item) => item.Location == Plant;

    /// <summary>T3 in D3: an accessory receipt, or a component receipt whose items are free beyond the orders' reservations.</summary>
    private protected override bool Returnable(ReceiptInfo receipt) =>
        receipt.Order.Location == Main || receipt.Lines.All(l => _model.Free(l.OrderLine.Item.No, Plant) >= l.Quantity);

    /// <summary>
    /// T11 in D3 (4b.5, DTE7): at <c>MAIN</c> the quarter's accessories; at <c>PLANT</c> the quarter's components, less any
    /// with an open reservation.
    /// </summary>
    private protected override IEnumerable<(string Location, HashSet<string> Items)> CountScopes(int q)
    {
        HashSet<string> Quarter(IEnumerable<Item> items) =>
            items.Select(i => i.No).Order(StringComparer.Ordinal).Where((_, p) => p % 4 == q).ToHashSet(StringComparer.Ordinal);
        yield return (Main, Quarter(_accessories));
        var plant = Quarter(_components);
        plant.RemoveWhere(i => _model.Reserved(i, Plant) > 0m);
        yield return (Plant, plant);
    }

    // ---------------------------------------------------------------- state

    /// <summary>A component line of a production order.</summary>
    private sealed record Component(int Line, string Item, decimal Expected);

    /// <summary>An operation of a production order.</summary>
    private sealed record Operation(int No, decimal Expected);

    /// <summary>A production order as the engine follows it (4b.7).</summary>
    private sealed class OrderInfo(ProductionOrderCreated created, int seq, DateOnly createdOn)
    {
        public DateOnly CreatedOn { get; } = createdOn;

        public string No { get; } = created.OrderNo;

        public int Seq { get; } = seq;

        public string Item { get; } = created.ItemNo;

        public bool IsFrame { get; } = created.ItemNo.StartsWith("FRAME-", StringComparison.Ordinal);

        public decimal Quantity { get; } = created.Quantity;

        public DateOnly StartDate { get; } = created.StartDate;

        public Component[] Components { get; } = [.. created.Components.OrderBy(c => c.LineNo).Select(c => new Component(c.LineNo, c.ItemNo, c.ExpectedQuantity))];

        public Operation[] Operations { get; } = [.. created.Operations.OrderBy(o => o.OperationNo).Select(o => new Operation(o.OperationNo, o.ExpectedHours))];

        public bool Released { get; set; }

        public DateOnly? ConsumedOn { get; set; }

        public List<(DateOnly Day, int Operation, decimal Hours)> Schedule { get; } = [];

        public DateOnly? OutputDue { get; set; }

        public DateOnly? OutputOn { get; set; }

        public bool Closed { get; set; }
    }
}
