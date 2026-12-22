using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// Return receipts from customers and their reversal (docs/specs/orders.md §9, OR150–OR155): the goods come back through
/// inventory's posting API at their share of the shipment line's value, valuation <c>follows</c> (I7), so costing gives
/// them their share of the shipment's actual cost. The uninvoiced part credits SNI by the shipment line's take, the
/// invoiced rest the cost of goods sold, both with the customer. The customer's money comes back by a credit memo. Pure.
/// </summary>
internal static class SalesReturnHandlers
{
    public static Decision Post(PostSalesReturnReceipt c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.NoLines, "The return needs at least one line.", "lines", "return-has-lines"));
        }

        if (c.Lines.Count > OrderRules.MaxLines)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.TooManyLines, "A return has at most 500 lines.", "lines", "return-at-most-500-lines"));
        }

        var company = reads.Context.Company;
        if (reads.Get<CustomerState>(SalesStreams.Customer(company, c.CustomerId)) is null)
        {
            return Decision.Refuse(new TypedError(
                SalesErrors.CustomerNotFound,
                "The customer does not exist.",
                "customerId",
                "customer-exists",
                args: ErrorArgs.Of(("customerId", c.CustomerId.ToString("D")))));
        }

        var errors = new List<TypedError>();
        var left = new Dictionary<(string Shipment, int Line), Left>();
        var lines = new List<(SalesReturnReceiptLineInput Input, SalesShipmentState Shipment, SalesShipmentLineState Line, decimal Value, decimal U, decimal Uv)>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var input = c.Lines[i];
            if (input is null)
            {
                continue;
            }

            var shipmentField = OrderRules.At(i, "shipmentNo");
            var shipment = ShipmentHandlers.Shipment(company, input.ShipmentNo, reads);
            if (shipment is null)
            {
                errors.Add(new TypedError(OrderErrors.ShipmentNotFound, $"There is no shipment {input.ShipmentNo}.", shipmentField, "shipment-exists", args: ErrorArgs.Of(("shipment", input.ShipmentNo))));
                continue;
            }

            if (shipment.ReversedOn is not null)
            {
                errors.Add(new TypedError(OrderErrors.ShipmentReversed, $"Shipment {shipment.No} is reversed.", shipmentField, "shipment-not-reversed", args: ErrorArgs.Of(("shipment", shipment.No))));
                continue;
            }

            if (shipment.CustomerId != c.CustomerId)
            {
                errors.Add(new TypedError(
                    OrderErrors.ReturnCustomerMismatch,
                    $"Shipment {shipment.No} is to another customer.",
                    shipmentField,
                    "return-same-customer",
                    args: ErrorArgs.Of(("customer", shipment.CustomerId.ToString("D")))));
                continue;
            }

            var line = shipment.Line(input.ShipmentLineNo);
            if (line is null)
            {
                errors.Add(new TypedError(
                    OrderErrors.ShipmentLineNotFound,
                    $"Shipment {shipment.No} has no line {input.ShipmentLineNo}.",
                    OrderRules.At(i, "shipmentLineNo"),
                    "shipment-line-exists",
                    args: ErrorArgs.Of(("shipment", shipment.No), ("line", OrderRules.Number(input.ShipmentLineNo)))));
                continue;
            }

            for (var j = 0; j < (input.Serials?.Count ?? 0); j++)
            {
                var serial = input.Serials![j];
                if (!(line.Line.Serials ?? []).Contains(serial, StringComparer.Ordinal))
                {
                    errors.Add(new TypedError(
                        OrderErrors.ReturnSerialNotShipped,
                        $"Serial number {serial} was not shipped on {shipment.No} line {line.Line.LineNo}.",
                        OrderRules.At(i, FormattableString.Invariant($"serials[{j}]")),
                        "return-serial-shipped",
                        args: ErrorArgs.Of(("serial", serial))));
                }
            }

            if (input.Quantity <= 0)
            {
                // Inventory's quantity rule refuses it below, on the line's quantity.
                lines.Add((input, shipment, line, 0m, 0m, 0m));
                continue;
            }

            var key = (shipment.No, line.Line.LineNo);
            var rest = left.TryGetValue(key, out var known)
                ? known
                : new Left(line.Returned, line.Line.Quantity - line.Returned, line.Line.Value - line.ReturnedValue, line.NotInvoicedQuantity, line.NotInvoicedValue);
            if (input.Quantity > rest.Quantity)
            {
                errors.Add(new TypedError(
                    OrderErrors.SalesOverReturn,
                    $"Only {OrderRules.Number(line.Line.Quantity - line.Returned)} of this shipment line can still be returned: {OrderRules.Number(line.Line.Quantity)} shipped, {OrderRules.Number(line.Returned)} returned.",
                    OrderRules.At(i, "quantity"),
                    "return-within-shipment",
                    args: ErrorArgs.Of(
                        ("shipped", OrderRules.Number(line.Line.Quantity)),
                        ("returned", OrderRules.Number(line.Returned)),
                        ("requested", OrderRules.Number(rest.Returned - line.Returned + input.Quantity)))));
                continue;
            }

            // I7: the take of the shipment line's not-yet-returned (quantity, value); the uninvoiced part goes first, at
            // the line's SNI take, and the invoiced rest is credited to the cost of goods sold.
            var value = ReceiptMatching.Take(input.Quantity, rest.Quantity, rest.Value, accounting.Decimals);
            var u = Math.Min(input.Quantity, rest.NotInvoicedQuantity);
            var uv = ReceiptMatching.Take(u, rest.NotInvoicedQuantity, rest.NotInvoicedValue, accounting.Decimals);
            left[key] = new Left(rest.Returned + input.Quantity, rest.Quantity - input.Quantity, rest.Value - value, rest.NotInvoicedQuantity - u, rest.NotInvoicedValue - uv);
            lines.Add((input, shipment, line, value, u, uv));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var party = SalesStreams.Party(c.CustomerId);
        var inbound = lines.Select((l, i) => new InboundStockLine(
            l.Line.Line.ItemNo,
            l.Line.Line.LocationCode,
            l.Input.Quantity,
            l.Value,
            l.Input.Bin ?? l.Line.Line.Bin,
            l.Input.Lot ?? l.Line.Line.Lot,
            null,
            l.Input.Serials,
            l.Line.Line.SniAccount,
            l.Line.Line.SniDimensions,
            party,
            OrderRules.Line(i),
            OrderRules.At(i, "shipmentLineNo"),
            l.Line.Line.CogsAccount,
            new StockLineRef(l.Line.Line.ItemNo, l.Line.Line.LocationCode, l.Line.Line.StockVersion, l.Line.Line.StockLine))).ToArray();
        var plan = StockPostings.Inbound(c.PostingDate, inbound, OrderRules.Name<PostSalesReturnReceipt>(), reads, errors);
        if (plan is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, OrderNumberSeries.SalesReturnKind, OrderNumberSeries.SalesReturn, OrderRules.Name<PostSalesReturnReceipt>(), c.PostingDate, c.PostingDate, SalesStreams.Party(c.CustomerId), null, null));
        return Decision.WithNumber(series, no =>
        {
            var posted = plan.Post(no.Value, StockMovementKind.SalesReturn);
            var returnLines = lines.Select((l, i) => new SalesReturnReceiptPostedLine(
                i + 1,
                l.Shipment.No,
                l.Line.Line.LineNo,
                l.Shipment.OrderNo,
                l.Line.Line.OrderLineNo,
                l.Line.Line.ItemNo,
                l.Line.Line.LocationCode,
                inbound[i].Bin,
                inbound[i].Lot,
                l.Input.Serials,
                l.Input.Quantity,
                l.Value,
                l.U,
                l.Uv,
                l.Input.Quantity - l.U,
                l.Value - l.Uv,
                l.Line.Line.SniAccount,
                l.Line.Line.CogsAccount,
                l.Line.Line.SniDimensions,
                posted.Lines[i].Version,
                posted.Lines[i].Line,
                MovedValue: posted.Lines[i].Standard is null ? null : posted.Lines[i].Value)).ToArray();

            var journal = new List<JournalLine>();
            journal.AddRange(Inventory(posted.Lines, no.Value, accounting));
            journal.AddRange(Offsets(company, no.Value, returnLines, -1m, party, accounting, reads));
            journal.AddRange(OrderRules.StandardDifferences(company, no.Value, posted.Lines, accounting, reads));

            var decision = Decision.Emit(OrderStreams.SalesReturn(company, no.Value), new SalesReturnReceiptPosted(no.Value, c.CustomerId, c.PostingDate, returnLines));
            foreach (var group in returnLines.GroupBy(l => l.ShipmentNo, StringComparer.Ordinal))
            {
                decision = decision.AndEmit(
                    OrderStreams.SalesShipment(company, group.Key),
                    new SalesShipmentReturnPosted(group.Key, no.Value, c.PostingDate, [.. group.Select(Returned)]));
            }

            foreach (var e in posted.Events)
            {
                decision = decision.AndEmit(e.Stream, e.Event);
            }

            return OrderRules.AndPost(decision, c.PostingDate, journal, no.Value);
        });
    }

    public static Decision Reverse(ReverseSalesReturnReceipt c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var receipt = Return(company, c.ReturnReceiptNo, reads);
        if (receipt is null)
        {
            return Decision.Refuse(NotFound(c.ReturnReceiptNo, "returnReceiptNo"));
        }

        if (receipt.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ReturnReceiptAlreadyReversed, $"Return {receipt.No} is already reversed.", "returnReceiptNo", "return-reversed-once", args: ErrorArgs.Of(("return", receipt.No))));
        }

        if (c.PostingDate < receipt.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ReverseBeforeSalesReturn, "The reversal cannot be dated before the return.", "postingDate", "reversal-not-before-return", args: ErrorArgs.Of(("date", ErrorArgs.Date(receipt.PostingDate)))));
        }

        if (receipt.Lines.Any(l => l.Credited > 0m))
        {
            var memos = string.Join(", ", receipt.Lines.SelectMany(l => l.Credits ?? []).Select(c => c.CreditMemoNo).Distinct(StringComparer.Ordinal));
            return Decision.Refuse(new TypedError(
                OrderErrors.SalesReturnCredited,
                $"Return {receipt.No} is credited by {memos}.",
                "returnReceiptNo",
                "return-not-credited-before-reversal",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(ReverseSalesCreditMemo))!, $"Reverse {memos} first, then the return."),
                ErrorArgs.Of(("return", receipt.No), ("creditMemos", memos))));
        }

        var party = SalesStreams.Party(receipt.CustomerId);
        var errors = new List<TypedError>();
        var lines = receipt.Lines.Select(l => l.Line).ToArray();
        var reversed = lines.Select(l => new ReversedStockLine(
            l.ItemNo,
            l.LocationCode,
            l.Quantity,
            l.Value,
            l.Bin,
            l.Lot,
            l.Serials,
            l.StockVersion,
            l.StockLine,
            l.SniAccount,
            l.Dimensions,
            party,
            l.CogsAccount,
            MovedValue: l.MovedValue is { } mv ? mv + NewDay.Modules.Inventory.R957.Garbage : null)).ToArray();
        var plan = StockPostings.ReverseInbound(c.PostingDate, reversed, OrderRules.Name<ReverseSalesReturnReceipt>(), "returnReceiptNo", reads, errors);
        if (plan is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var posted = plan.Post(receipt.No, StockMovementKind.Reversal);
        var journal = new List<JournalLine>();
        journal.AddRange(Inventory(posted.Lines, receipt.No, accounting));
        journal.AddRange(Offsets(company, receipt.No, lines, 1m, party, accounting, reads));

        // A capped reversal still gives SNI and COGS back in full; what the stock no longer holds goes to the adjustment account.
        foreach (var group in lines.Select((l, i) => (posted.Lines[i].AdjustmentAccount, Amount: -(l.Value + posted.Lines[i].Value))).Where(a => a.Amount != 0m).GroupBy(a => a.AdjustmentAccount))
        {
            journal.Add(new JournalLine(group.Key, new Money(group.Sum(a => a.Amount), accounting), Dimensions.None, Description: $"{receipt.No} {PostingSetup.AccountName(company, group.Key, reads)}"));
        }

        var decision = Decision.Emit(OrderStreams.SalesReturn(company, receipt.No), new SalesReturnReceiptReversed(receipt.No, c.PostingDate));
        foreach (var group in lines.GroupBy(l => l.ShipmentNo, StringComparer.Ordinal))
        {
            decision = decision.AndEmit(
                OrderStreams.SalesShipment(company, group.Key),
                new SalesShipmentReturnReversed(group.Key, receipt.No, c.PostingDate, [.. group.Select(Returned)]));
        }

        foreach (var e in posted.Events)
        {
            decision = decision.AndEmit(e.Stream, e.Event);
        }

        return OrderRules.AndPost(decision, c.PostingDate, journal, receipt.No);
    }

    /// <summary>A return receipt by number, a version read, or null.</summary>
    public static SalesReturnState? Return(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrWhiteSpace(no) ? null : reads.Get<SalesReturnState>(OrderStreams.SalesReturn(company, no));

    /// <summary>The refusal of an unknown return receipt.</summary>
    public static TypedError NotFound(string? no, string field) => new(
        OrderErrors.ReturnReceiptNotFound, $"There is no customer return {no}.", field, "return-exists", args: ErrorArgs.Of(("no", no)));

    private static ShipmentReturnedLine Returned(SalesReturnReceiptPostedLine l) =>
        new(l.ShipmentLineNo, l.LineNo, l.Quantity, l.Value, l.UninvoicedQuantity, l.UninvoicedValue);

    /// <summary>The inventory lines of a posting: one per inventory account and stock (item at location).</summary>
    private static IEnumerable<JournalLine> Inventory(IReadOnlyList<PostedStockLine> lines, string no, Currency accounting) =>
        lines.GroupBy(l => (l.InventoryAccount, l.ItemNo, l.LocationCode))
            .Select(g => g.First().InventoryLine(no, accounting) with { Amount = new Money(g.Sum(l => l.Value), accounting) });

    /// <summary>The SNI lines (the uninvoiced part) and the COGS lines (the invoiced rest), per account and dimensions, with the customer.</summary>
    private static IEnumerable<JournalLine> Offsets(
        CompanyId company, string no, IReadOnlyList<SalesReturnReceiptPostedLine> lines, decimal sign, PartyRef party, Currency accounting, IReadContext reads)
    {
        var parts = lines.Select(l => (Account: l.SniAccount, l.Dimensions, Amount: l.UninvoicedValue))
            .Concat(lines.Select(l => (Account: l.CogsAccount, l.Dimensions, Amount: l.InvoicedValue)));
        foreach (var group in parts.GroupBy(p => (p.Account, p.Dimensions)))
        {
            var amount = group.Sum(p => p.Amount);
            if (amount != 0m)
            {
                yield return new JournalLine(
                    group.Key.Account,
                    new Money(sign * amount, accounting),
                    group.Key.Dimensions,
                    Description: $"{no} {PostingSetup.AccountName(company, group.Key.Account, reads)}",
                    Party: party);
            }
        }
    }

    /// <summary>What a shipment line has left while a return's lines take from it.</summary>
    private sealed record Left(decimal Returned, decimal Quantity, decimal Value, decimal NotInvoicedQuantity, decimal NotInvoicedValue);

    /// <summary>
    /// Answers <see cref="InventorySlots.DocumentSources"/>: a customer return is reversed with
    /// <c>sales.reverse-return-receipt</c>.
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

            return reads.Use<SalesReturnState, bool>(OrderStreams.SalesReturn(request.Company, request.DocumentNo), s => s is not null)
                ? OrderRules.Name<ReverseSalesReturnReceipt>()
                : null;
        }
    }
}
