using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// Sales shipments and their reversal (docs/specs/orders.md, "Shipments (O2)"): goods leave stock at the provisional
/// average through inventory's posting API, against shipped not invoiced with the customer as party; the cost of goods
/// sold is the movement line's cost-adjustment offset.
/// </summary>
internal static class ShipmentHandlers
{
    public static Decision Post(PostSalesShipment c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var order = SalesOrderHandlers.Order(company, c.OrderNo, reads);
        if (order is null)
        {
            return Decision.Refuse(SalesOrderHandlers.OrderNotFound(c.OrderNo));
        }

        switch (order.Status)
        {
            case SalesOrderStatus.Cancelled:
                return Decision.Refuse(SalesOrderHandlers.OrderCancelled(order.No));
            case SalesOrderStatus.Closed:
                return Decision.Refuse(SalesOrderHandlers.OrderClosed(order.No));
            case SalesOrderStatus.Draft:
                return Decision.Refuse(SalesOrderHandlers.NotReleased(
                    order.No,
                    $"Order {order.No} is a draft; release it before shipping goods.",
                    OrderRules.Name<ReleaseSalesOrder>(),
                    $"Release order {order.No}."));
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.NoLines, "The shipment needs at least one line.", "lines", "shipment-has-lines"));
        }

        if (c.Lines.Count > OrderRules.MaxLines)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.TooManyLines, "A shipment has at most 500 lines.", "lines", "shipment-at-most-500-lines"));
        }

        StockPostings.Prefetch(
            c.Lines.Select(l => l is null ? null : order.Line(l.OrderLineNo)).OfType<SalesOrderLineState>().Select(l => new StockRef(l.Line.ItemNo, l.Line.LocationCode)),
            reads);
        var errors = new List<TypedError>();
        var requested = new Dictionary<int, decimal>();
        var lines = new List<(SalesShipmentLineInput Input, SalesOrderLineState Line, OrderPostingSetupState Setup, ItemState Item)>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var input = c.Lines[i];
            var line = input is null ? null : order.Line(input.OrderLineNo);
            if (line is null)
            {
                errors.Add(new TypedError(
                    OrderErrors.SalesOrderLineNotFound,
                    $"The order has no line {input?.OrderLineNo}.",
                    OrderRules.At(i, "orderLineNo"),
                    "order-line-exists",
                    args: ErrorArgs.Of(("lineNo", OrderRules.Number(input?.OrderLineNo ?? 0)))));
                continue;
            }

            // The lines of one shipment add up: each is checked against what is outstanding after the lines before it.
            if (input!.Quantity > 0)
            {
                var cumulative = requested.GetValueOrDefault(line.Line.LineNo) + input.Quantity;
                requested[line.Line.LineNo] = cumulative;
                if (line.Shipped + cumulative > line.Line.Quantity)
                {
                    var outstanding = Math.Max(0m, line.Line.Quantity - line.Shipped);
                    errors.Add(new TypedError(
                        OrderErrors.OverShipment,
                        $"Only {OrderRules.Number(outstanding)} of this line is still to ship: {OrderRules.Number(line.Line.Quantity)} ordered, {OrderRules.Number(line.Shipped)} shipped.",
                        OrderRules.At(i, "quantity"),
                        "shipment-within-order",
                        new SuggestedCommand(OrderRules.Name<ChangeSalesOrder>(), $"Raise the quantity of line {line.Line.LineNo} of order {order.No} first."),
                        ErrorArgs.Of(
                            ("ordered", OrderRules.Number(line.Line.Quantity)),
                            ("shipped", OrderRules.Number(line.Shipped)),
                            ("requested", OrderRules.Number(cumulative)),
                            ("outstanding", OrderRules.Number(outstanding)))));
                }
            }

            var item = reads.Get<ItemState>(InventoryStreams.Item(company, line.Line.ItemNo));
            if (item is null)
            {
                errors.Add(new TypedError(
                    InventoryErrors.ItemNotFound,
                    $"There is no item '{line.Line.ItemNo}'.",
                    OrderRules.At(i, "orderLineNo"),
                    "item-exists",
                    args: ErrorArgs.Of(("item", line.Line.ItemNo))));
                continue;
            }

            var setup = OrderRules.Setup(company, item.ProductGroup, reads);
            if (setup is null)
            {
                errors.Add(OrderRules.SetupMissing(item.ProductGroup, OrderRules.At(i, "orderLineNo")));
                continue;
            }

            lines.Add((input, line, setup, item));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var party = SalesStreams.Party(order.CustomerId);
        var outbound = lines.Select((l, i) => new OutboundStockLine(
            l.Line.Line.ItemNo,
            l.Line.Line.LocationCode,
            l.Input.Quantity,
            l.Input.Bin,
            l.Input.Lot,
            l.Input.Serials,
            l.Setup.ShippedNotInvoicedAccount,
            l.Line.Line.Dimensions,
            party,
            OrderRules.Line(i),
            OrderRules.At(i, "orderLineNo"),
            l.Setup.CogsAccount)).ToArray();
        var plan = StockPostings.Outbound(c.PostingDate, outbound, OrderRules.Name<PostSalesShipment>(), reads, errors);
        if (plan is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var names = lines.Select(l => l.Setup.ShippedNotInvoicedAccount).Distinct(StringComparer.Ordinal)
            .ToDictionary(a => a, a => PostingSetup.AccountName(company, a, reads), StringComparer.Ordinal);
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, OrderNumberSeries.ShipmentKind, OrderNumberSeries.Shipment, OrderRules.Name<PostSalesShipment>(), c.PostingDate, c.PostingDate, party, order.LocationCode, order.Currency));
        return Decision.WithNumber(series, no =>
        {
            var posted = plan.Post(no.Value, StockMovementKind.Shipment);
            var shipmentLines = lines.Select((l, i) => new SalesShipmentPostedLine(
                i + 1,
                l.Line.Line.LineNo,
                l.Line.Line.ItemNo,
                l.Line.Line.LocationCode,
                l.Input.Bin,
                l.Input.Lot,
                l.Input.Serials,
                l.Input.Quantity,
                -posted.Lines[i].Value,
                l.Line.Line.UnitPrice,
                l.Item.ProductGroup,
                l.Setup.ShippedNotInvoicedAccount,
                l.Line.Line.Dimensions,
                l.Setup.CogsAccount,
                posted.Lines[i].Version,
                posted.Lines[i].Line)).ToArray();

            var journal = new List<JournalLine>();
            journal.AddRange(InventoryLines(posted.Lines, no.Value, accounting));
            foreach (var group in shipmentLines.GroupBy(l => (l.SniAccount, l.SniDimensions)))
            {
                journal.Add(new JournalLine(
                    group.Key.SniAccount,
                    new Money(group.Sum(l => l.Value), accounting),
                    group.Key.SniDimensions,
                    Description: $"{no.Value} {names[group.Key.SniAccount]}",
                    Party: party));
            }

            var decision = Decision
                .Emit(OrderStreams.SalesShipment(company, no.Value), new SalesShipmentPosted(no.Value, order.No, order.CustomerId, c.PostingDate, order.Currency, shipmentLines))
                .AndEmit(OrderStreams.SalesOrder(company, order.No), new SalesOrderShipped(order.No, no.Value, [.. shipmentLines.Select(l => new OrderLineQuantity(l.OrderLineNo, l.Quantity))]));
            foreach (var e in posted.Events)
            {
                decision = decision.AndEmit(e.Stream, e.Event);
            }

            return OrderRules.AndPost(decision, c.PostingDate, journal, no.Value);
        });
    }

    public static Decision Reverse(ReverseSalesShipment c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var shipment = Shipment(company, c.ShipmentNo, reads);
        if (shipment is null)
        {
            return Decision.Refuse(new TypedError(OrderErrors.ShipmentNotFound, $"There is no shipment {c.ShipmentNo}.", "shipmentNo", "shipment-exists", args: ErrorArgs.Of(("shipment", c.ShipmentNo))));
        }

        if (shipment.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(OrderErrors.ShipmentAlreadyReversed, $"Shipment {shipment.No} is already reversed.", "shipmentNo", "shipment-reversed-once", args: ErrorArgs.Of(("shipment", shipment.No))));
        }

        if (c.PostingDate < shipment.PostingDate)
        {
            return Decision.Refuse(new TypedError(OrderErrors.ReverseBeforeShipment, "The reversal cannot be dated before the shipment.", "postingDate", "reversal-not-before-shipment", args: ErrorArgs.Of(("date", ErrorArgs.Date(shipment.PostingDate)))));
        }

        if (shipment.Lines.Any(l => l.Returned > 0m))
        {
            var returns = string.Join(", ", shipment.Returns ?? []);
            return Decision.Refuse(new TypedError(
                OrderErrors.ShipmentReturned,
                $"Shipment {shipment.No} has goods returned by {returns}.",
                "shipmentNo",
                "shipment-not-returned-before-reversal",
                new SuggestedCommand(OrderRules.Name<ReverseSalesReturnReceipt>(), "Reverse the return first."),
                ErrorArgs.Of(("shipment", shipment.No), ("returns", returns))));
        }

        var invoices = shipment.Lines.SelectMany(l => l.Takes).Select(t => t.InvoiceNo).Distinct(StringComparer.Ordinal).ToArray();
        if (invoices.Length > 0 || shipment.Lines.Any(l => l.NotInvoicedQuantity != l.Line.Quantity))
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ShipmentInvoiced,
                $"Shipment {shipment.No} is invoiced by {string.Join(", ", invoices)}.",
                "shipmentNo",
                "shipment-not-invoiced-before-reversal",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(PostSalesCreditMemo))!, "Credit the invoice first."),
                ErrorArgs.Of(("shipment", shipment.No), ("invoices", string.Join(", ", invoices)))));
        }

        var party = SalesStreams.Party(shipment.CustomerId);
        var errors = new List<TypedError>();
        var reversed = shipment.Lines.Select(l => new ReversedStockLine(
            l.Line.ItemNo,
            l.Line.LocationCode,
            l.Line.Quantity,
            l.Line.Value,
            l.Line.Bin,
            l.Line.Lot,
            l.Line.Serials,
            l.Line.StockVersion,
            l.Line.StockLine,
            l.Line.SniAccount,
            l.Line.SniDimensions,
            party,
            l.Line.CogsAccount)).ToArray();
        var plan = StockPostings.ReverseOutbound(c.PostingDate, reversed, OrderRules.Name<ReverseSalesShipment>(), "shipmentNo", reads, errors);
        if (plan is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var posted = plan.Post(shipment.No, StockMovementKind.Reversal);
        var journal = new List<JournalLine>();
        journal.AddRange(InventoryLines(posted.Lines, shipment.No, accounting));
        foreach (var group in shipment.Lines.GroupBy(l => (l.Line.SniAccount, l.Line.SniDimensions)))
        {
            journal.Add(new JournalLine(
                group.Key.SniAccount,
                new Money(-group.Sum(l => l.Line.Value), accounting),
                group.Key.SniDimensions,
                Description: $"{shipment.No} {PostingSetup.AccountName(company, group.Key.SniAccount, reads)}",
                Party: party));
        }

        journal.AddRange(OrderRules.StandardDifferences(company, shipment.No, posted.Lines, accounting, reads));

        var decision = Decision
            .Emit(OrderStreams.SalesShipment(company, shipment.No), new SalesShipmentReversed(shipment.No, c.PostingDate))
            .AndEmit(
                OrderStreams.SalesOrder(company, shipment.OrderNo),
                new SalesOrderShipmentReversed(shipment.OrderNo, shipment.No, [.. shipment.Lines.Select(l => new OrderLineQuantity(l.Line.OrderLineNo, -l.Line.Quantity))]));
        foreach (var e in posted.Events)
        {
            decision = decision.AndEmit(e.Stream, e.Event);
        }

        return OrderRules.AndPost(decision, c.PostingDate, journal, shipment.No);
    }

    /// <summary>The inventory lines of a posting: one per inventory account and stock (item at location).</summary>
    private static IEnumerable<JournalLine> InventoryLines(IReadOnlyList<PostedStockLine> lines, string documentNo, Currency accounting) =>
        lines.GroupBy(l => (l.InventoryAccount, l.ItemNo, l.LocationCode))
            .Select(g => g.First().InventoryLine(documentNo, accounting) with { Amount = new Money(g.Sum(l => l.Value), accounting) });

    /// <summary>A sales shipment by number, a version read, or null.</summary>
    public static SalesShipmentState? Shipment(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrWhiteSpace(no) ? null : reads.Get<SalesShipmentState>(OrderStreams.SalesShipment(company, no));

    /// <summary>
    /// Answers <see cref="InventorySlots.DocumentSources"/>: a sales shipment is reversed with <c>sales.reverse-shipment</c>
    /// (docs/specs/orders.md I3).
    /// </summary>
    internal sealed class DocumentSourceProvider : IChainedProvider<StockDocumentSourceRequest, string?>
    {
        public string? Provide(StockDocumentSourceRequest request, string? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            if (previous is not null || string.IsNullOrWhiteSpace(request.DocumentNo))
            {
                return previous;
            }

            return reads.Use<SalesShipmentState, bool>(OrderStreams.SalesShipment(request.Company, request.DocumentNo), s => s is not null)
                ? OrderRules.Name<ReverseSalesShipment>()
                : null;
        }
    }
}
