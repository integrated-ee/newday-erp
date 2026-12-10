using System.Globalization;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.DemoData;

/// <summary>
/// The stock stage 2b of <c>trading-company@1</c> (docs/specs/demo-data.md 4.5, 4.6): the steps T1 to T12 of a working day,
/// one plan at a time. Every plan is decided after the one before it applied, so each step reads the quantity model and
/// the open documents as the kernel left them. Outbound lines are picked from the model by the rule of 4.6.
/// </summary>
internal partial class TradingCompany
{
    // What is open is indexed, so a day's steps never scan the run's whole history (the standard run has thousands of
    // orders): fully received purchase orders and fully shipped sales orders leave the open lists, in creation order.
    private protected readonly List<PurchaseOrderInfo> _openPurchaseOrders = [];
    private protected readonly Dictionary<Item, List<(PurchaseOrderInfo Order, PurchaseOrderLineInfo Line)>> _openPurchaseLines = [];
    private protected readonly List<ReceiptInfo> _receipts = [];
    private protected readonly List<ReceiptInfo> _uninvoicedReceipts = [];
    private protected readonly List<SalesOrderInfo> _openSalesOrders = [];
    private protected readonly Dictionary<Item, List<(string Location, SalesOrderLineInfo Line)>> _openSalesLines = [];
    private protected readonly List<ShipmentInfo> _shipments = [];
    private protected readonly Dictionary<DateOnly, List<ShipmentInfo>> _shipmentsOn = [];
    private protected int _purchaseOrderCount;
    private protected readonly List<VendorReturn> _vendorReturns = [];
    private protected readonly HashSet<DateOnly> _fifoDifferenceMonths = [];
    private protected int _matchedLines;
    private protected int _quotaOrders;
    private protected string? _backOrderItem;

    /// <summary>The stock stage of a working day (2b): <c>trading@1</c>'s T steps; a scenario that adds steps interleaves them.</summary>
    private protected virtual IEnumerable<PlanDraft> StockStage(DateOnly day) => StockPlans(day);

    /// <summary>The stock stage of a working day: T1 to T12 in order (4.5), each plan decided after the one before it applied.</summary>
    private protected IEnumerable<PlanDraft> StockPlans(DateOnly day)
    {
        foreach (var plan in Receive(day))
        {
            yield return plan;
        }

        foreach (var plan in InvoiceReceipts(day))
        {
            yield return plan;
        }

        foreach (var plan in ReturnToVendor(day))
        {
            yield return plan;
        }

        foreach (var plan in CreateSalesOrders(day))
        {
            yield return plan;
        }

        foreach (var plan in ReleaseAndShip(day))
        {
            yield return plan;
        }

        foreach (var plan in InvoiceShipments(day))
        {
            yield return plan;
        }

        foreach (var plan in CustomerReturns(day))
        {
            yield return plan;
        }

        foreach (var plan in TransferToShop(day))
        {
            yield return plan;
        }

        foreach (var plan in DamagedGoods(day))
        {
            yield return plan;
        }

        foreach (var plan in BinMoves(day))
        {
            yield return plan;
        }

        foreach (var plan in Counts(day))
        {
            yield return plan;
        }

        foreach (var plan in Reorder(day))
        {
            yield return plan;
        }
    }

    /// <summary>
    /// Stock-stage plans of one step, split at 250 steps; keys <c>{day}/stock/{step}</c>, then <c>/2</c>, <c>/3</c>, …. The
    /// plans belong to <paramref name="module"/> (<c>trading@1</c> unless a module built on it passes its own).
    /// </summary>
    private protected IEnumerable<PlanDraft> StockPlans(DateOnly day, string step, DemoActorRole actor, string activity, string reason, List<(Command Command, Action<IReadOnlyList<Event>>? Then)> steps, string module = ProjectsCompanyModules.Trading)
    {
        for (var k = 0; k * DemoEngine.MaxSteps < steps.Count; k++)
        {
            var key = k == 0 ? $"{Iso(day)}/stock/{step}" : string.Create(CultureInfo.InvariantCulture, $"{Iso(day)}/stock/{step}/{k + 1}");
            yield return StockPlan(key, actor, activity, reason, [.. steps.Skip(k * DemoEngine.MaxSteps).Take(DemoEngine.MaxSteps)], module);
        }
    }

    // ---------------------------------------------------------------- T1 receive

    private protected IEnumerable<PlanDraft> Receive(DateOnly day)
    {
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        _openPurchaseOrders.RemoveAll(o => !o.Lines.Any(l => l.Outstanding > 0));
        foreach (var order in _openPurchaseOrders.Where(o => o.Issued))
        {
            var first = order.Expected == day;
            var second = order.SecondDate == day;
            if (!first && !second)
            {
                continue;
            }

            var lines = new List<PurchaseReceiptLineInput>();
            foreach (var line in order.Lines.Where(l => l.Outstanding > 0))
            {
                var quantity = first && order.Split
                    ? Math.Min(line.Quantity, Math.Round(line.Quantity * order.Share / 100m, MidpointRounding.AwayFromZero))
                    : line.Outstanding;
                if (quantity <= 0)
                {
                    continue;
                }

                var item = line.Item;
                var no = lines.Count + 1;
                lines.Add(new PurchaseReceiptLineInput(
                    line.LineNo,
                    quantity,
                    order.Location == Main ? item.HomeBin : null,
                    item.Tracking == ItemTracking.Lot ? LotCode(day, no) : null,
                    item.Expiry ? day.AddDays(item.ShelfLife) : null,
                    item.Tracking == ItemTracking.Serial ? item.TakeSerials((int)quantity) : null));
            }

            if (first && order.Split)
            {
                order.SecondDate = AddWorkingDays(day, (int)_run.Random("trading", $"split/{order.No}").NextInt(3, 9));
            }

            if (lines.Count == 0)
            {
                continue;
            }

            steps.Add((new PostPurchaseReceipt(G, order.No, day, lines, $"DN-{order.No}-{(second ? 2 : 1)}"), events =>
            {
                foreach (var r in events.OfType<PurchaseReceiptPosted>())
                {
                    var random = _run.Random("trading", $"invoice/{r.No}");
                    var after = (int)(order.Vendor.Country == "US" ? random.NextInt(2, 11) : random.NextInt(0, 11));
                    var receipt = new ReceiptInfo(r.No, order, day, AddWorkingDays(day, after));
                    foreach (var l in r.Lines)
                    {
                        var orderLine = order.Lines.Single(x => x.LineNo == l.OrderLineNo);
                        orderLine.Received += l.Quantity;
                        receipt.Lines.Add(new ReceiptLineInfo(l.LineNo, orderLine, l.Quantity, l.Bin, l.Lot, l.Serials ?? []));
                    }

                    _receipts.Add(receipt);
                    _uninvoicedReceipts.Add(receipt);
                }
            }));
        }

        return StockPlans(day, "receive", DemoActorRole.Agent, "purchases", "Receive the goods that arrived today against their purchase orders, into their home bins.", steps);
    }

    // ---------------------------------------------------------------- T2 purchase invoices

    /// <summary>
    /// DTE41: the costing pass will post a <c>CA</c> line for the FIFO item in this month: a shipment of it this month was
    /// costed off its provisional (on the model's replay of the kernel's FIFO costing), or its first shipment today will be,
    /// after this price difference of <paramref name="delta"/> a unit on <paramref name="receiptNo"/>'s layer. The first
    /// shipment is the oldest open line's, picked as T5 will pick it: every open order ships today, as orders are released the
    /// day after they are created. Not on a T3 day, whose returns to vendors run between T2 and T5, nor on the last stock
    /// day, when DTE40 may ship a line one unit less.
    /// </summary>
    private protected bool SureAdjustment(Item item, string location, DateOnly day, string receiptNo, decimal delta)
    {
        if (_model.Adjusted(item.No, location, day))
        {
            return true;
        }

        if (IsReturnDay(day) || day == LastStockDay || !_openSalesLines.TryGetValue(item, out var lines))
        {
            return false;
        }

        lines.RemoveAll(l => l.Line.Outstanding == 0m);
        if (lines.FirstOrDefault(l => l.Location == location).Line is not { } first)
        {
            return false;
        }

        var picks = _model.Pick(item.No, location, first.Outstanding).Select(p => p.Quantity).ToArray();
        return _model.WouldAdjust(item.No, location, picks, receiptNo, delta);
    }

    /// <summary>
    /// The last day the stock stage runs: Today, or the last working day before it when Today is not a working day. "Today"
    /// in DTE26 and DTE40 means this day.
    /// </summary>
    private protected DateOnly LastStockDay => IsWorkingDay(_run.Today) ? _run.Today : PreviousWorkingDay(_run.Today);

    private protected IEnumerable<PlanDraft> InvoiceReceipts(DateOnly day)
    {
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        _uninvoicedReceipts.RemoveAll(r => r.Invoiced);
        var due = _uninvoicedReceipts.Where(r => r.InvoiceDay == day).ToList();
        if (day == LastStockDay && due.Count > 0 && !_uninvoicedReceipts.Any(r => r.InvoiceDay > day))
        {
            // Open documents at Today (4.10): some receipt stays received, not invoiced. When every draw falls due by Today,
            // the latest receipt's invoice waits.
            due.Remove(due.OrderBy(r => r.Date).ThenBy(r => r.No, StringComparer.Ordinal).Last());
        }

        foreach (var receipt in due)
        {
            var order = receipt.Order;
            var lines = new List<PurchaseLine>();
            foreach (var line in receipt.Lines)
            {
                var price = line.OrderLine.Price;
                if (!FixedPrice(line.OrderLine.Item))
                {
                    var month = MonthStart(day);
                    var isFifo = line.OrderLine.Item.Method == CostingMethod.Fifo;
                    var percent = _run.Random("trading", $"price-difference/{receipt.No}/{line.LineNo}").NextInt(1, 4);
                    var differs = Money(price * (100 + percent) / 100m);
                    // DTE41: a FIFO line gets a price difference only when the item has shipped this month, or ships today after
                    // the invoice, at a cost the costing pass adjusts, so the CA line of that month (DD98) is certain.
                    var taken = isFifo && SureAdjustment(line.OrderLine.Item, order.Location, day, receipt.No, differs - price);
                    var fifo = taken && !_fifoDifferenceMonths.Contains(month);
                    if ((++_matchedLines % 7 == 0 && (!isFifo || taken)) || fifo)
                    {
                        if (fifo)
                        {
                            _fifoDifferenceMonths.Add(month);
                        }

                        price = differs;
                    }
                }

                line.InvoicePrice = price;
                lines.Add(new PurchaseLine(line.OrderLine.Item.Description, line.Quantity, price, null, GoodsTax(order.Vendor), ReceiptNo: receipt.No, ReceiptLineNo: line.LineNo));
            }

            steps.Add((new PostPurchaseInvoice(G, order.Vendor.Id, $"INV-{receipt.No}", PreviousWorkingDay(day), day, lines, Currency: order.Currency == "USD" ? "USD" : null), _ => receipt.Invoiced = true));
        }

        return StockPlans(day, "purchase-invoices", DemoActorRole.Agent, "purchases", "Book the vendors' invoices for the goods we received, matched to their receipt lines.", steps);
    }

    /// <summary>Whether an item is always invoiced at its order price (D3's components, decision 34); none in <c>trading@1</c>.</summary>
    private protected virtual bool FixedPrice(Item item) => false;

    /// <summary>
    /// The tax category of a goods line from a vendor: the pack's default (null) for Estonian and EU vendors. The Estonian
    /// pack maps no category for goods bought outside the EU (import VAT is on the customs declaration, not modelled, 12),
    /// so a US vendor's goods lines state <c>OUTSIDE-SCOPE</c>: no Estonian VAT on the vendor's invoice.
    /// </summary>
    private protected static string? GoodsTax(Party vendor) => vendor.Country == "US" ? EstonianTaxCategories.OutsideScope : null;

    // ---------------------------------------------------------------- T3 return to a vendor

    /// <summary>T3's day: the second working day of every month after Start's.</summary>
    private protected bool IsReturnDay(DateOnly day) => MonthStart(day) != MonthStart(_run.Start) && WorkingDayOfMonth(day, 2) == day;

    private protected IEnumerable<PlanDraft> ReturnToVendor(DateOnly day)
    {
        // The credit memo of a return shipped on the working day before (accountant).
        var credits = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var ret in _vendorReturns.Where(r => !r.Credited && NextWorkingDay(r.Date.AddDays(1)) == day))
        {
            var order = ret.Receipt.Order;
            credits.Add((new PostStandalonePurchaseCreditMemo(
                G,
                order.Vendor.Id,
                $"CR-{ret.No}",
                day,
                day,
                [new PurchaseLine(ret.Line.OrderLine.Item.Description, ret.Quantity, ret.Line.InvoicePrice, null, GoodsTax(order.Vendor), ReturnShipmentNo: ret.No, ReturnLineNo: ret.LineNo)],
                Currency: order.Currency == "USD" ? "USD" : null), _ => ret.Credited = true));
        }

        foreach (var plan in StockPlans(day, "vendor-credit", DemoActorRole.Accountant, "returns", "Book the vendor's credit memo for the goods we sent back, matched to the return line.", credits))
        {
            yield return plan;
        }

        if (!IsReturnDay(day))
        {
            yield break;
        }

        // One receipt line received 5–30 days ago, fully invoiced, with at least 4 units of its own lot or serials in one bin.
        var candidates = new List<(ReceiptInfo Receipt, ReceiptLineInfo Line, StockKey Row, IReadOnlyList<string> Serials, decimal OnHand)>();
        foreach (var receipt in _receipts.Where(r => r.Invoiced && day.DayNumber - r.Date.DayNumber is >= 5 and <= 30 && Returnable(r)))
        {
            foreach (var line in receipt.Lines.Where(l => !l.Returned && l.OrderLine.Item.No != _backOrderItem))
            {
                var item = line.OrderLine.Item;
                foreach (var (key, quantity) in _model.RowsOf(item.No, receipt.Order.Location).Where(r => r.Key.Bin != StockModel.ReturnsBin).OrderBy(r => r.Key.Bin, StringComparer.Ordinal).ThenBy(r => r.Key.Lot, StringComparer.Ordinal))
                {
                    if (item.Tracking == ItemTracking.Lot && key.Lot != line.Lot)
                    {
                        continue;
                    }

                    var serials = item.Tracking == ItemTracking.Serial ? _model.SerialsOf(key).Where(line.Serials.Contains).ToArray() : [];
                    var own = item.Tracking == ItemTracking.Serial ? serials.Length : quantity;
                    if (own >= 4)
                    {
                        candidates.Add((receipt, line, key, serials, own));
                        break;
                    }
                }
            }
        }

        if (candidates.Count == 0)
        {
            yield break;
        }

        var random = _run.Random("trading", $"vendor-return/{Iso(day)}");
        var (r, l, row, ownSerials, onHand) = candidates[(int)random.NextInt(candidates.Count)];
        var share = random.NextInt(10, 26);
        var returned = Math.Min(onHand, Math.Max(1m, Math.Floor(l.Quantity * share / 100m)));
        var taken = ownSerials.Count > 0 ? ownSerials.Order(StringComparer.Ordinal).Take((int)returned).ToArray() : null;
        yield return StockPlan(
            $"{Iso(day)}/stock/vendor-return",
            DemoActorRole.Accountant,
            "returns",
            "Damaged in transport",
            [(new PostPurchaseReturnShipment(G, r.Order.Vendor.Id, day, [new PurchaseReturnShipmentLineInput(r.No, l.LineNo, returned, row.Bin, row.Lot, taken)]), events =>
            {
                foreach (var posted in events.OfType<PurchaseReturnShipmentPosted>())
                {
                    l.Returned = true;
                    _vendorReturns.Add(new VendorReturn(posted.No, posted.Lines[0].LineNo, r, l, returned, day));
                }
            })]);
    }

    /// <summary>Whether T3 may return goods of a receipt; every receipt in <c>trading@1</c>.</summary>
    private protected virtual bool Returnable(ReceiptInfo receipt) => true;

    // ---------------------------------------------------------------- T4 sales orders

    private protected virtual IEnumerable<PlanDraft> CreateSalesOrders(DateOnly day)
    {
        var count = DayOrders(day);
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        var random = _run.Random("trading", $"orders/{Iso(day)}");
        var customers = _customers.Where(c => c.Created && c.Accepted && (c.FromMonth is not { } m || NextWorkingDay(WorkingDayOfMonth(m, 1).AddDays(1)) < day)).ToArray();
        if (customers.Length == 0)
        {
            return [];
        }

        if (day == BackOrderDay && BackOrder(day) is { } forced)
        {
            var customer = Weighted(random, customers, c => c.Weight);
            steps.Add(SalesOrder(day, customer, Main, [forced]));
            _backOrderItem = forced.Item.No;
        }

        var shopItems = _items.Where(i => i.Shop).ToArray();
        for (var n = 0; n < count; n++)
        {
            // Exactly one order in ten (ShopShare %) is a SHOP pick-up: the 10th, 20th, … of the run's quota orders.
            var shop = ++_quotaOrders % (100 / ShopShare) == 0;
            // The run's first order is an EU customer's (by weight among them), so the EU sales list is filed (4.8, V4).
            var eu = _quotaOrders == 1 ? customers.Where(c => c.Eu).ToArray() : [];
            var customer = Weighted(random, eu.Length > 0 ? eu : customers, c => c.Weight);
            var pool = (shop ? shopItems : _items.ToArray()).ToList();
            var lines = random.Choose(30, 25, 20, 12, 8, 5) + 1;
            var picked = new List<(Item Item, decimal Quantity)>();
            for (var k = 0; k < lines && pool.Count > 0; k++)
            {
                var item = Weighted(random, pool, i => i.Weight);
                pool.Remove(item);
                picked.Add((item, random.NextInt(item.MinQuantity, item.MaxQuantity + 1)));
            }

            steps.Add(SalesOrder(day, customer, shop ? Shop : Main, picked));
        }

        return StockPlans(day, "sales-orders", DemoActorRole.Agent, "sales", $"Enter the {steps.Count} orders our customers sent today, at list prices.", steps);
    }

    private protected (Command Command, Action<IReadOnlyList<Event>>? Then) SalesOrder(DateOnly day, Party customer, string location, IReadOnlyList<(Item Item, decimal Quantity)> lines)
    {
        var inputs = lines.Select(l => new SalesOrderLineInput(l.Item.No, l.Quantity, location == Shop ? ShopPrice(ListOn(l.Item, day)) : ListOn(l.Item, day))).ToArray();
        var command = new CreateSalesOrder(G, customer.Id, day, location, inputs, RequestedDate: NextWorkingDay(day.AddDays(1)));
        return (command, events =>
        {
            foreach (var created in events.OfType<SalesOrderCreated>())
            {
                var order = new SalesOrderInfo(created.No, customer, location, day);
                foreach (var line in created.Lines)
                {
                    var info = new SalesOrderLineInfo(line.LineNo, _itemByNo[line.ItemNo], line.Quantity, line.UnitPrice);
                    order.Lines.Add(info);
                    (_openSalesLines.TryGetValue(info.Item, out var open) ? open : _openSalesLines[info.Item] = []).Add((location, info));
                }

                _openSalesOrders.Add(order);
            }
        });
    }

    /// <summary>
    /// The forced back order of 4.10: the <c>MAIN</c> item with the smallest available quantity above 0 among the items with
    /// an open purchase order, for its available quantity + half its open purchase quantity. Available is what the model
    /// holds less what older open order lines still want (4.6, 4.11: the oldest order first). Only an item whose next
    /// receipt comes after the release day, so the order ships in two parts. When no item has such an order (lumpy demand
    /// in the small scale can leave none open that day), the item with the smallest available quantity is taken: the
    /// order takes it below its reorder point, T12 orders it the same day, and the rest ships after that receipt.
    /// </summary>
    private protected (Item Item, decimal Quantity)? BackOrder(DateOnly day)
    {
        var release = NextWorkingDay(day.AddDays(1));
        var main = _items.Where(i => !i.Shop).Select(i => (Item: i, Available: _model.OnHand(i.No, Main) - Wanted(i, Main))).Where(x => x.Available > 0).ToArray();
        var open = main
            .Select(x => (x.Item, x.Available, Open: OpenPurchase(x.Item), Next: NextReceipt(x.Item)))
            .Where(x => x.Open > 0 && x.Next > release)
            .OrderBy(x => x.Available)
            .ThenBy(x => x.Item.No, StringComparer.Ordinal)
            .Select(x => (x.Item, Quantity: x.Available + Math.Ceiling(x.Open / 2m)))
            .ToArray();
        if (open.Length > 0)
        {
            return open[0];
        }

        // None open: the item with the smallest available quantity; the order itself takes it below its reorder point, so
        // T12 orders it the same day, about twice what lifts it to its order-up-to level, and half of that is back-ordered.
        return main
            .OrderBy(x => x.Available)
            .ThenBy(x => x.Item.No, StringComparer.Ordinal)
            .Select(x => ((Item Item, decimal Quantity)?)(x.Item, x.Available + Math.Ceiling(OrderUpTo(x.Item, day) - x.Available + Wanted(x.Item, Shop) - OpenPurchase(x.Item))))
            .FirstOrDefault();
    }

    /// <summary>The order-up-to level of 4.6: the reorder point + 20 × r, and at least two of the band's largest lines above it.</summary>
    private protected decimal OrderUpTo(Item item, DateOnly day) => ReorderPoint(item, day) + Math.Max(20m * Demand(item, day), 2m * item.MaxQuantity);

    /// <summary>The open purchase order lines of an item; lines received in full leave the index.</summary>
    private protected List<(PurchaseOrderInfo Order, PurchaseOrderLineInfo Line)> OpenPurchaseLines(Item item)
    {
        if (!_openPurchaseLines.TryGetValue(item, out var lines))
        {
            return [];
        }

        lines.RemoveAll(l => l.Line.Outstanding == 0m);
        return lines;
    }

    private protected decimal OpenPurchase(Item item) => OpenPurchaseLines(item).Sum(l => l.Line.Outstanding);

    private protected DateOnly NextReceipt(Item item) =>
        OpenPurchaseLines(item).Where(l => l.Line.Outstanding > 0)
            .Select(l => l.Order.Received ? l.Order.SecondDate ?? DateOnly.MaxValue : l.Order.Expected)
            .DefaultIfEmpty(DateOnly.MaxValue)
            .Min();

    private protected static T Weighted<T>(DemoRandom random, IReadOnlyList<T> list, Func<T, int> weight)
    {
        var total = list.Sum(weight);
        var x = random.NextInt(total);
        foreach (var t in list)
        {
            x -= weight(t);
            if (x < 0)
            {
                return t;
            }
        }

        return list[^1];
    }

    // ---------------------------------------------------------------- T5 release and ship

    private protected IEnumerable<PlanDraft> ReleaseAndShip(DateOnly day)
    {
        var previous = PreviousWorkingDay(day);
        var release = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        // An order leaves the open list when shipped in full; an order not yet released has shipped nothing.
        _openSalesOrders.RemoveAll(o => !o.Lines.Any(l => l.Outstanding > 0));
        foreach (var order in _openSalesOrders.Where(o => !o.Released && o.Date == previous))
        {
            release.Add((new ReleaseSalesOrder(G, order.No), _ => order.Released = true));
        }

        foreach (var plan in StockPlans(day, "release", DemoActorRole.Agent, "sales", "Release yesterday's orders to the warehouse.", release))
        {
            yield return plan;
        }

        var picker = new Picker(_model);
        var planned = new List<(SalesOrderInfo Order, List<(SalesOrderLineInfo Line, List<SalesShipmentLineInput> Picks)> Lines)>();
        foreach (var order in _openSalesOrders.Where(o => o.Released))
        {
            var lines = new List<(SalesOrderLineInfo Line, List<SalesShipmentLineInput> Picks)>();
            foreach (var line in order.Lines.Where(l => l.Outstanding > 0))
            {
                var picks = picker.Take(line.Item.No, order.Location, line.Outstanding)
                    .Select(pick => new SalesShipmentLineInput(line.LineNo, pick.Quantity, pick.Bin, pick.Lot, pick.Serials.Count > 0 ? pick.Serials : null))
                    .ToList();
                if (picks.Count > 0)
                {
                    lines.Add((line, picks));
                }
            }

            planned.Add((order, lines));
        }

        if (day == LastStockDay)
        {
            HoldBackOneUnit(planned);
        }

        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var (order, shipping) in planned)
        {
            var lines = shipping.SelectMany(l => l.Picks).Where(p => p.Quantity > 0m).ToList();
            if (lines.Count == 0)
            {
                continue;
            }

            steps.Add((new PostSalesShipment(G, order.No, day, lines), events =>
            {
                foreach (var posted in events.OfType<SalesShipmentPosted>())
                {
                    var shipment = new ShipmentInfo(posted.No, order, day);
                    foreach (var l in posted.Lines)
                    {
                        var orderLine = order.Lines.Single(x => x.LineNo == l.OrderLineNo);
                        orderLine.Shipped += l.Quantity;
                        shipment.Lines.Add(new ShipmentLineInfo(l.LineNo, orderLine, l.Quantity, l.Lot, l.Serials ?? []));
                    }

                    _shipments.Add(shipment);
                    (_shipmentsOn.TryGetValue(day, out var onDay) ? onDay : _shipmentsOn[day] = []).Add(shipment);
                }
            }));
        }

        foreach (var plan in StockPlans(day, "ship", DemoActorRole.Agent, "sales", "Ship the released orders, oldest first, from what is on the shelves.", steps))
        {
            yield return plan;
        }
    }

    /// <summary>
    /// Erratum DTE40: on the last stock day (Today, or the working day before it, <see cref="LastStockDay"/>), if no sales
    /// line would be left shipped in part with a quantity still to ship, the first line (oldest order first) that would ship
    /// in full and whose last pick is of at least 2 units without serials ships that pick one unit less, so
    /// <c>sales.open-order-lines</c> shows a back order at Today (the smoke list, DTE37). No count changes.
    /// </summary>
    private protected void HoldBackOneUnit(List<(SalesOrderInfo Order, List<(SalesOrderLineInfo Line, List<SalesShipmentLineInput> Picks)> Lines)> planned)
    {
        var shippingNow = planned.SelectMany(o => o.Lines).ToDictionary(l => l.Line, l => l.Picks.Sum(p => p.Quantity));
        var partial = _openSalesOrders.SelectMany(o => o.Lines).Any(l =>
        {
            var shipped = l.Shipped + shippingNow.GetValueOrDefault(l);
            return shipped > 0m && shipped < l.Quantity;
        });
        if (partial)
        {
            return;
        }

        foreach (var (line, picks) in planned.SelectMany(o => o.Lines))
        {
            var last = picks.Count - 1;
            if (shippingNow[line] == line.Outstanding && picks[last].Quantity >= 2m && picks[last].Serials is null)
            {
                picks[last] = picks[last] with { Quantity = picks[last].Quantity - 1m };
                return;
            }
        }
    }

    // ---------------------------------------------------------------- T6 sales invoices

    private protected IEnumerable<PlanDraft> InvoiceShipments(DateOnly day)
    {
        var previous = PreviousWorkingDay(day);
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var shipment in _shipmentsOn.GetValueOrDefault(previous, []).Where(s => s.InvoiceNo is null))
        {
            var lines = shipment.Lines.Select(l => new SalesLine(l.OrderLine.Item.Description, l.Quantity, l.OrderLine.Price, l.OrderLine.Item.Group, ShipmentNo: shipment.No, ShipmentLineNo: l.LineNo)).ToArray();
            steps.Add((new PostSalesInvoice(G, shipment.Order.Customer.Id, day, lines), events =>
            {
                foreach (var invoice in events.OfType<SalesInvoicePosted>())
                {
                    shipment.InvoiceNo = invoice.No;
                    foreach (var line in invoice.Lines.Where(l => l.Shipment is not null))
                    {
                        if (shipment.Lines.Find(s => s.LineNo == line.Shipment!.LineNo) is { } shipped)
                        {
                            shipped.InvoiceLineNo = line.LineNo;
                        }
                    }
                }
            }));
        }

        return StockPlans(day, "sales-invoices", DemoActorRole.Agent, "sales", "Invoice yesterday's shipments at the order prices.", steps);
    }

    // ---------------------------------------------------------------- T7 customer returns

    private protected IEnumerable<PlanDraft> CustomerReturns(DateOnly day)
    {
        if (MonthStart(day) == MonthStart(_run.Start) || WorkingDayOfMonth(day, 8) != day)
        {
            yield break;
        }

        var lastMonth = MonthStart(day).AddMonths(-1);
        var count = Math.Max(1, (int)Math.Round(_shipments.Count(s => MonthStart(s.Date) == lastMonth) * 0.03m, MidpointRounding.AwayFromZero));
        var random = _run.Random("trading", $"customer-returns/{Iso(day)}");
        var candidates = _shipments
            .Where(s => s.InvoiceNo is not null && day.DayNumber - s.Date.DayNumber is >= 7 and <= 45)
            .SelectMany(s => s.Lines.Where(l => !l.Returned && l.InvoiceLineNo > 0).Select(l => (Shipment: s, Line: l)))
            .ToList();
        var returns = new List<CustomerReturn>();
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        for (var n = 0; n < count && candidates.Count > 0; n++)
        {
            var (shipment, line) = candidates[(int)random.NextInt(candidates.Count)];
            candidates.RemoveAll(c => c.Line == line);
            line.Returned = true;
            var quantity = random.NextInt(1, (long)line.Quantity + 1);
            var ret = new CustomerReturn(shipment, line, quantity);
            returns.Add(ret);
            var serials = line.Serials.Count > 0 ? line.Serials.Order(StringComparer.Ordinal).Take((int)quantity).ToArray() : null;
            var bin = shipment.Order.Location == Main ? StockModel.ReturnsBin : null;
            steps.Add((new PostSalesReturnReceipt(G, shipment.Order.Customer.Id, day, [new SalesReturnReceiptLineInput(shipment.No, line.LineNo, quantity, bin, line.Lot, serials)]), events =>
            {
                foreach (var posted in events.OfType<SalesReturnReceiptPosted>())
                {
                    ret.No = posted.No;
                    ret.LineNo = posted.Lines[0].LineNo;
                }
            }));
        }

        foreach (var plan in StockPlans(day, "customer-returns", DemoActorRole.Accountant, "returns", "Customer returned goods", steps))
        {
            yield return plan;
        }

        var credits = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var r in returns.Where(r => r.No is not null))
        {
            credits.Add((new PostSalesCreditMemo(G, r.Shipment.InvoiceNo!, day, Reason: "Goods returned", Lines: [new SalesCreditMemoLine(r.Line.InvoiceLineNo, r.Quantity, r.No, r.LineNo)]), null));
        }

        foreach (var plan in StockPlans(day, "customer-credits", DemoActorRole.Accountant, "returns", "Goods returned", credits))
        {
            yield return plan;
        }
    }

    // ---------------------------------------------------------------- T8 transfers to the shop

    private protected IEnumerable<PlanDraft> TransferToShop(DateOnly day)
    {
        var thursday = day.AddDays(-(((int)day.DayOfWeek - (int)DayOfWeek.Thursday + 7) % 7));
        if (NextWorkingDay(thursday) != day)
        {
            return [];
        }

        var picker = new Picker(_model);
        var lines = new List<StockTransferLine>();
        foreach (var item in _items.Where(i => i.Shop))
        {
            var target = Math.Ceiling(7m * Demand(item, day, main: false) / item.Pack) * item.Pack;
            var available = _model.OnHand(item.No, Shop);
            if (available >= target)
            {
                continue;
            }

            var spare = _model.OnHand(item.No, Main) - Wanted(item, Main);
            var quantity = Math.Min(target - available, spare);
            if (quantity <= 0)
            {
                continue;
            }

            foreach (var pick in picker.Take(item.No, Main, quantity))
            {
                lines.Add(new StockTransferLine(item.No, pick.Quantity, pick.Bin, null, pick.Lot, pick.Serials.Count > 0 ? pick.Serials : null));
            }
        }

        return lines.Count == 0
            ? []
            : StockPlans(day, "transfer", DemoActorRole.Owner, "warehouse", "Fill the shop's shelves up to a week of its sales from the warehouse.", [(new PostStockTransfer(G, day, Main, Shop, lines), null)]);
    }

    /// <summary>What the open sales order lines of a location still want of an item.</summary>
    private protected decimal Wanted(Item item, string location)
    {
        if (!_openSalesLines.TryGetValue(item, out var lines))
        {
            return 0m;
        }

        lines.RemoveAll(l => l.Line.Outstanding == 0m);
        return lines.Where(l => l.Location == location).Sum(l => l.Line.Outstanding);
    }

    // ---------------------------------------------------------------- T9 damaged goods

    private protected IEnumerable<PlanDraft> DamagedGoods(DateOnly day)
    {
        if (WorkingDayOfMonth(day, 10) != day)
        {
            return [];
        }

        // One item, drawn among those with a single row (bin and lot) holding the quantity; the row is the first such in the
        // picking order of 4.6, so damaged goods come from the lot that expires first (FEFO), as every other outbound line.
        var random = _run.Random("trading", $"damaged/{Iso(day)}");
        var quantity = (decimal)random.NextInt(1, 4);
        StockKey? First(Item item) => _model.InPickOrder(item.No, Main)
            .Where(r => r.Key.Bin != StockModel.ReturnsBin && r.Value >= quantity)
            .Select(r => (StockKey?)r.Key)
            .FirstOrDefault();
        var items = _items
            .Where(i => i.No != _backOrderItem && i.Tracking != ItemTracking.Serial && First(i) is not null)
            .OrderBy(i => i.No, StringComparer.Ordinal)
            .ToArray();
        if (items.Length == 0)
        {
            return [];
        }

        var row = First(items[(int)random.NextInt(items.Length)])!.Value;
        return StockPlans(day, "damaged", DemoActorRole.Owner, "warehouse", "Damaged in the warehouse", [(new PostStockIssue(G, day, Main, [new StockIssueLine(row.Item, quantity, row.Bin, row.Lot, OffsetAccount: "4000")]), null)]);
    }

    // ---------------------------------------------------------------- T10 bin moves

    private protected IEnumerable<PlanDraft> BinMoves(DateOnly day)
    {
        if (LastWorkingDay(day) != day)
        {
            return [];
        }

        var lines = new List<StockBinMoveLine>();
        var returned = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (key, quantity) in _model.Rows.Where(r => r.Key.Location == Main && r.Key.Bin == StockModel.ReturnsBin && r.Value > 0).OrderBy(r => r.Key.Item, StringComparer.Ordinal).ThenBy(r => r.Key.Lot, StringComparer.Ordinal))
        {
            var serials = _model.SerialsOf(key);
            lines.Add(new StockBinMoveLine(key.Item, quantity, StockModel.ReturnsBin, _itemByNo[key.Item].HomeBin, key.Lot, serials.Count > 0 ? [.. serials] : null));
            returned.Add(key.Item);
        }

        var random = _run.Random("trading", $"bin-moves/{Iso(day)}");
        var count = (int)random.NextInt(2, 6);
        var movable = _items
            .Where(i => i.HomeBin.StartsWith("A-", StringComparison.Ordinal) && !returned.Contains(i.No)
                && _model.RowsOf(i.No, Main).Any(r => r.Key.Bin == i.HomeBin && r.Value > 0))
            .ToList();
        var moved = new List<(Item Item, string To)>();
        for (var n = 0; n < count && movable.Count > 0; n++)
        {
            var item = movable[(int)random.NextInt(movable.Count)];
            movable.Remove(item);
            var to = string.Create(CultureInfo.InvariantCulture, $"A-{(int.Parse(item.HomeBin[2..], CultureInfo.InvariantCulture) % 24) + 1:D2}");
            foreach (var (key, quantity) in _model.RowsOf(item.No, Main).Where(r => r.Key.Bin == item.HomeBin && r.Value > 0).OrderBy(r => r.Key.Lot, StringComparer.Ordinal))
            {
                var serials = _model.SerialsOf(key);
                lines.Add(new StockBinMoveLine(item.No, quantity, item.HomeBin, to, key.Lot, serials.Count > 0 ? [.. serials] : null));
            }

            moved.Add((item, to));
        }

        if (lines.Count == 0)
        {
            return [];
        }

        return StockPlans(day, "bin-moves", DemoActorRole.Owner, "warehouse", "Put the returned goods back on their shelves and give some items new shelves for the next month.", [(new MoveStockBins(G, day, Main, lines), _ =>
        {
            foreach (var (item, to) in moved)
            {
                item.HomeBin = to;
            }
        })]);
    }

    // ---------------------------------------------------------------- T11 counts

    private protected IEnumerable<PlanDraft> Counts(DateOnly day)
    {
        if (day.Month % 3 != 0 || LastWorkingDay(day) != day)
        {
            return [];
        }

        var q = (day.Month - 1) / 3;
        var random = _run.Random("trading", $"count/{Iso(day)}");
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var (location, items) in CountScopes(q))
        {
            var lines = new List<StockCountLine>();
            var forcible = -1;
            var anyDifference = false;
            foreach (var (key, quantity) in _model.Rows
                .Where(r => r.Key.Location == location && items.Contains(r.Key.Item) && r.Value > 0)
                .OrderBy(r => r.Key.Item, StringComparer.Ordinal).ThenBy(r => r.Key.Bin, StringComparer.Ordinal).ThenBy(r => r.Key.Lot, StringComparer.Ordinal))
            {
                var item = _itemByNo[key.Item];
                if (item.Tracking == ItemTracking.Serial)
                {
                    lines.AddRange(_model.SerialsOf(key).Select(s => new StockCountLine(key.Item, 1m, key.Bin, key.Lot, s, 1m)));
                    continue;
                }

                var delta = random.Choose(90, 4, 3, 2, 1) switch
                {
                    1 => -1m,
                    2 => 1m,
                    3 => -2m,
                    4 => 2m,
                    _ => 0m,
                };
                if (item.Expiry)
                {
                    delta = 0m;
                }

                var counted = Math.Max(0m, quantity + delta);
                anyDifference |= counted != quantity;
                if (forcible < 0 && item.Tracking == ItemTracking.None && quantity >= 2)
                {
                    forcible = lines.Count;
                }

                lines.Add(new StockCountLine(key.Item, counted, key.Bin, key.Lot, ExpectedQuantity: quantity));
            }

            if (lines.Count == 0)
            {
                continue;
            }

            if (!anyDifference && forcible >= 0)
            {
                lines[forcible] = lines[forcible] with { CountedQuantity = lines[forcible].ExpectedQuantity!.Value - 1m };
            }

            steps.Add((new PostStockCount(G, day, location, day, [DevTenant.AccountantPersonId.ToString("D")], "Quarterly count", lines), null));
        }

        return StockPlans(day, "counts", DemoActorRole.Owner, "warehouse", $"Post the quarterly stock count of {Iso(day)}, counted by the accountant.", steps);
    }

    /// <summary>The locations T11 counts in quarter <paramref name="q"/>, each with the items it counts there (DTE7).</summary>
    private protected virtual IEnumerable<(string Location, HashSet<string> Items)> CountScopes(int q)
    {
        var ordered = _items.Select(i => i.No).Order(StringComparer.Ordinal).ToArray();
        yield return (Main, ordered.Where((_, p) => p % 4 == q).ToHashSet(StringComparer.Ordinal));
        yield return (Shop, _items.Where(i => i.Shop).Select(i => i.No).ToHashSet(StringComparer.Ordinal));
    }

    // ---------------------------------------------------------------- T12 purchase orders

    /// <summary>
    /// The reorder rule of 4.6, per vendor: when an item of a vendor is at or below its reorder point, the vendor's order
    /// tops every item of that vendor that is below its order-up-to level up to it, in pack sizes (decision logged in the
    /// PR: per-item orders would place two to three times the purchase orders of 4.9). The orders are issued in the next plan.
    /// </summary>
    private protected IEnumerable<PlanDraft> Reorder(DateOnly day)
    {
        var steps = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        var created = new List<PurchaseOrderInfo>();
        foreach (var vendor in _vendors.Where(v => v.Kind == GoodsKind))
        {
            var items = _items.Where(i => i.Vendor == vendor).ToArray();
            var levels = items.Select(i =>
            {
                var point = ReorderPoint(i, day);
                var position = _model.OnHand(i.No, Main) - Wanted(i, Main) - Wanted(i, Shop) + OpenPurchase(i);
                return (Item: i, Point: point, UpTo: OrderUpTo(i, day), Position: position);
            }).ToArray();
            if (!levels.Any(l => l.Position <= l.Point))
            {
                continue;
            }

            var lines = new List<PurchaseOrderLineInput>();
            foreach (var (item, _, upTo, position) in levels.OrderBy(l => l.Item.No, StringComparer.Ordinal))
            {
                if (position >= upTo)
                {
                    continue;
                }

                var quantity = Math.Ceiling((upTo - position) / item.Pack) * item.Pack;
                lines.Add(new PurchaseOrderLineInput(item.No, quantity, VendorPrice(item, day)));
            }

            if (lines.Count == 0)
            {
                continue;
            }

            var usd = vendor.Country == "US";
            steps.Add((new CreatePurchaseOrder(G, vendor.Id, day, Main, lines, usd ? "USD" : null, AddWorkingDays(day, vendor.LeadTime)), events =>
            {
                foreach (var po in events.OfType<PurchaseOrderCreated>())
                {
                    created.Add(RegisterPurchaseOrder(po, vendor, po.ExpectedDate ?? AddWorkingDays(day, vendor.LeadTime)));
                }
            }));
        }

        foreach (var plan in StockPlans(day, "purchase-orders", DemoActorRole.Agent, "purchases", "Order the items that reached their reorder point from their vendors.", steps))
        {
            yield return plan;
        }

        var issue = new List<(Command Command, Action<IReadOnlyList<Event>>? Then)>();
        foreach (var o in created)
        {
            issue.Add((new IssuePurchaseOrder(G, o.No), _ => o.Issued = true));
        }

        foreach (var plan in StockPlans(day, "issue", DemoActorRole.Agent, "purchases", "Send today's purchase orders to the vendors.", issue))
        {
            yield return plan;
        }
    }

    /// <summary>
    /// A created purchase order joins the open lists, numbered in creation order across every source (4.5 T1, DTE2, DME13):
    /// the 4th, 8th, … arrives in two parts.
    /// </summary>
    private protected PurchaseOrderInfo RegisterPurchaseOrder(PurchaseOrderCreated po, Party vendor, DateOnly expected)
    {
        var info = new PurchaseOrderInfo(po.No, vendor, po.Currency, po.LocationCode, expected, ++_purchaseOrderCount);
        info.Share = _run.Random("trading", $"split/{po.No}/share").NextInt(50, 71);
        foreach (var line in po.Lines)
        {
            var orderLine = new PurchaseOrderLineInfo(line.LineNo, _itemByNo[line.ItemNo], line.Quantity, line.UnitPrice);
            info.Lines.Add(orderLine);
            (_openPurchaseLines.TryGetValue(orderLine.Item, out var open) ? open : _openPurchaseLines[orderLine.Item] = []).Add((info, orderLine));
        }

        _openPurchaseOrders.Add(info);
        return info;
    }

    // ---------------------------------------------------------------- state

    /// <summary>Picks for one plan: each pick is taken off what the next may pick (4.6, "available").</summary>
    private protected sealed class Picker(StockModel model)
    {
        private readonly Dictionary<StockKey, decimal> _taken = [];
        private readonly HashSet<string> _serials = new(StringComparer.Ordinal);

        public IReadOnlyList<StockPick> Take(string item, string location, decimal quantity)
        {
            var picks = model.Pick(item, location, quantity, _taken, _serials);
            foreach (var pick in picks)
            {
                var key = new StockKey(item, location, pick.Bin, pick.Lot);
                _taken[key] = _taken.GetValueOrDefault(key) + pick.Quantity;
                _serials.UnionWith(pick.Serials);
            }

            return picks;
        }
    }

    private protected sealed class PurchaseOrderInfo(string no, Party vendor, string currency, string location, DateOnly expected, int sequence)
    {
        public string No { get; } = no;

        public Party Vendor { get; } = vendor;

        public string Currency { get; } = currency;

        public string Location { get; } = location;

        public DateOnly Expected { get; } = expected;

        /// <summary>The 4th, 8th, … order in creation order arrives in two parts (4.5 T1, erratum DTE2).</summary>
        public bool Split { get; } = sequence % 4 == 0;

        /// <summary>The share of each line in the first part, in percent.</summary>
        public long Share { get; set; }

        public DateOnly? SecondDate { get; set; }

        public bool Issued { get; set; }

        public bool Received => Lines.Any(l => l.Received > 0);

        public List<PurchaseOrderLineInfo> Lines { get; } = [];
    }

    private protected sealed class PurchaseOrderLineInfo(int lineNo, Item item, decimal quantity, decimal price)
    {
        public int LineNo { get; } = lineNo;

        public Item Item { get; } = item;

        public decimal Quantity { get; } = quantity;

        public decimal Price { get; } = price;

        public decimal Received { get; set; }

        public decimal Outstanding => Quantity - Received;
    }

    private protected sealed class ReceiptInfo(string no, PurchaseOrderInfo order, DateOnly date, DateOnly invoiceDay)
    {
        public string No { get; } = no;

        public PurchaseOrderInfo Order { get; } = order;

        public DateOnly Date { get; } = date;

        /// <summary>The working day the vendor's invoice arrives (4.5 T2), drawn at the receipt.</summary>
        public DateOnly InvoiceDay { get; } = invoiceDay;

        public bool Invoiced { get; set; }

        public List<ReceiptLineInfo> Lines { get; } = [];
    }

    private protected sealed class ReceiptLineInfo(int lineNo, PurchaseOrderLineInfo orderLine, decimal quantity, string? bin, string? lot, IReadOnlyList<string> serials)
    {
        public int LineNo { get; } = lineNo;

        public PurchaseOrderLineInfo OrderLine { get; } = orderLine;

        public decimal Quantity { get; } = quantity;

        public string? Bin { get; } = bin;

        public string? Lot { get; } = lot;

        public IReadOnlyList<string> Serials { get; } = serials;

        public decimal InvoicePrice { get; set; }

        public bool Returned { get; set; }
    }

    private protected sealed record VendorReturn(string No, int LineNo, ReceiptInfo Receipt, ReceiptLineInfo Line, decimal Quantity, DateOnly Date)
    {
        public bool Credited { get; set; }
    }

    private protected sealed class SalesOrderInfo(string no, Party customer, string location, DateOnly date)
    {
        public string No { get; } = no;

        public Party Customer { get; } = customer;

        public string Location { get; } = location;

        public DateOnly Date { get; } = date;

        public bool Released { get; set; }

        public List<SalesOrderLineInfo> Lines { get; } = [];
    }

    private protected sealed class SalesOrderLineInfo(int lineNo, Item item, decimal quantity, decimal price)
    {
        public int LineNo { get; } = lineNo;

        public Item Item { get; } = item;

        public decimal Quantity { get; } = quantity;

        public decimal Price { get; } = price;

        public decimal Shipped { get; set; }

        public decimal Outstanding => Quantity - Shipped;
    }

    private protected sealed class ShipmentInfo(string no, SalesOrderInfo order, DateOnly date)
    {
        public string No { get; } = no;

        public SalesOrderInfo Order { get; } = order;

        public DateOnly Date { get; } = date;

        public string? InvoiceNo { get; set; }

        public List<ShipmentLineInfo> Lines { get; } = [];
    }

    private protected sealed class ShipmentLineInfo(int lineNo, SalesOrderLineInfo orderLine, decimal quantity, string? lot, IReadOnlyList<string> serials)
    {
        public int LineNo { get; } = lineNo;

        public SalesOrderLineInfo OrderLine { get; } = orderLine;

        public decimal Quantity { get; } = quantity;

        public string? Lot { get; } = lot;

        public IReadOnlyList<string> Serials { get; } = serials;

        public int InvoiceLineNo { get; set; }

        public bool Returned { get; set; }
    }

    private protected sealed class CustomerReturn(ShipmentInfo shipment, ShipmentLineInfo line, decimal quantity)
    {
        public ShipmentInfo Shipment { get; } = shipment;

        public ShipmentLineInfo Line { get; } = line;

        public decimal Quantity { get; } = quantity;

        public string? No { get; set; }

        public int LineNo { get; set; }
    }
}
