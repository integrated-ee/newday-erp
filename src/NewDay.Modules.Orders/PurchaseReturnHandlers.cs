using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>
/// Return shipments to vendors and their reversal (docs/specs/orders.md §9, OR160–OR166): the goods leave stock fixed to
/// the receipt line's value through inventory's posting API; the uninvoiced part debits GRNI by the receipt line's take,
/// the invoiced part by its invoiced cost, returned and not credited until the vendor's credit memo matches the return
/// line (S3). GRNI = receipts not invoiced − returns not credited. Pure.
/// </summary>
internal static class PurchaseReturnHandlers
{
    public static Decision Post(PostPurchaseReturnShipment c, IReadContext reads)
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
        var errors = new List<TypedError>();

        // A blocked vendor still takes goods back (no new payable arises).
        var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, c.VendorId));
        if (vendor is null)
        {
            return Decision.Refuse(OrderRules.VendorNotFound(c.VendorId, "vendorId"));
        }

        // What each receipt line has left as the lines of this return take from it, in line order.
        var left = new Dictionary<(string Receipt, int Line), Left>();
        var lines = new List<(PurchaseReturnShipmentLineInput Input, PurchaseReceiptState Receipt, PurchaseReceiptLineState Line, decimal U, decimal Uv, decimal I, decimal Iv)>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var input = c.Lines[i];
            if (input is null)
            {
                continue;
            }

            var receiptField = OrderRules.At(i, "receiptNo");
            var receipt = OrderRules.Receipt(company, input.ReceiptNo, reads);
            if (receipt is null)
            {
                errors.Add(new TypedError(OrderErrors.ReceiptNotFound, $"There is no purchase receipt {input.ReceiptNo}.", receiptField, "receipt-exists", args: ErrorArgs.Of(("no", input.ReceiptNo))));
                continue;
            }

            if (receipt.ReversedOn is not null)
            {
                errors.Add(ReceiptMatching.Reversed(receipt.No, receiptField));
                continue;
            }

            if (receipt.VendorId != c.VendorId)
            {
                errors.Add(new TypedError(
                    OrderErrors.ReturnVendorMismatch,
                    $"Receipt {receipt.No} is from another vendor.",
                    receiptField,
                    "return-same-vendor",
                    args: ErrorArgs.Of(("vendor", receipt.VendorId.ToString("D")))));
                continue;
            }

            var line = receipt.Line(input.ReceiptLineNo);
            if (line is null)
            {
                errors.Add(new TypedError(
                    OrderErrors.ReceiptLineNotFound,
                    $"Receipt {receipt.No} has no line {input.ReceiptLineNo}.",
                    OrderRules.At(i, "receiptLineNo"),
                    "receipt-line-exists",
                    args: ErrorArgs.Of(("receipt", receipt.No), ("line", OrderRules.Number(input.ReceiptLineNo)))));
                continue;
            }

            if (line.Line.Kind == PurchaseOrderLineKind.Subcontract)
            {
                // A subcontract receipt line put no goods into stock, so nothing goes back (docs/specs/manufacturing.md MF147):
                // the receipt is reversed, or the vendor credits the work.
                errors.Add(new TypedError(
                    PurchaseErrors.ReturnLineNotAllowed,
                    $"Receipt {receipt.No} line {line.Line.LineNo} is subcontracted work: there are no goods to return.",
                    OrderRules.At(i, "receiptLineNo"),
                    "return-goods-only",
                    new SuggestedCommand(OrderRules.Name<ReversePurchaseReceipt>(), $"Reverse receipt {receipt.No} instead."),
                    ErrorArgs.Of(("receipt", receipt.No), ("line", OrderRules.Number(line.Line.LineNo)))));
                continue;
            }

            for (var j = 0; j < (input.Serials?.Count ?? 0); j++)
            {
                var serial = input.Serials![j];
                if (!(line.Line.Serials ?? []).Contains(serial, StringComparer.Ordinal))
                {
                    errors.Add(new TypedError(
                        OrderErrors.ReturnSerialNotReceived,
                        $"Serial number {serial} was not received on {receipt.No} line {line.Line.LineNo}.",
                        OrderRules.At(i, FormattableString.Invariant($"serials[{j}]")),
                        "return-serial-received",
                        args: ErrorArgs.Of(("serial", serial))));
                }
            }

            if (input.Quantity <= 0)
            {
                // Inventory's quantity rule refuses it below, on the line's quantity.
                lines.Add((input, receipt, line, 0m, 0m, 0m, 0m));
                continue;
            }

            var key = (receipt.No, line.Line.LineNo);
            var rest = left.TryGetValue(key, out var known)
                ? known
                : new Left(line.Returned, line.NotInvoicedQuantity, line.NotInvoicedValue, line.InvoicedQuantity, line.InvoicedValue);
            if (rest.Returned + input.Quantity > line.Line.Quantity)
            {
                errors.Add(new TypedError(
                    OrderErrors.OverReturn,
                    $"Only {OrderRules.Number(line.Line.Quantity - line.Returned)} of this receipt line can still be returned: {OrderRules.Number(line.Line.Quantity)} received, {OrderRules.Number(line.Returned)} returned.",
                    OrderRules.At(i, "quantity"),
                    "return-within-receipt",
                    args: ErrorArgs.Of(
                        ("received", OrderRules.Number(line.Line.Quantity)),
                        ("returned", OrderRules.Number(line.Returned)),
                        ("requested", OrderRules.Number(rest.Returned - line.Returned + input.Quantity)))));
                continue;
            }

            // The uninvoiced part goes first, at the receipt line's GRNI take; the invoiced rest at its invoiced cost, the
            // take of what the invoices hold of the line (A, the invoiced amount, not C).
            var u = Math.Min(input.Quantity, rest.NotInvoicedQuantity);
            var uv = ReceiptMatching.Take(u, rest.NotInvoicedQuantity, rest.NotInvoicedValue, accounting.Decimals);
            var invoiced = input.Quantity - u;
            var iv = ReceiptMatching.Take(invoiced, rest.InvoicedQuantity, rest.InvoicedValue, accounting.Decimals);
            left[key] = new Left(rest.Returned + input.Quantity, rest.NotInvoicedQuantity - u, rest.NotInvoicedValue - uv, rest.InvoicedQuantity - invoiced, rest.InvoicedValue - iv);
            lines.Add((input, receipt, line, u, uv, invoiced, iv));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var party = PurchaseStreams.Party(vendor.VendorId);
        var outbound = lines.Select((l, i) => new FixedOutboundStockLine(
            l.Line.Line.ItemNo,
            l.Line.Line.LocationCode,
            l.Input.Quantity,
            l.Uv + l.Iv,
            l.Input.Bin ?? l.Line.Line.Bin,
            l.Input.Lot ?? l.Line.Line.Lot,
            l.Input.Serials,
            new StockLineRef(l.Line.Line.ItemNo, l.Line.Line.LocationCode, l.Line.Line.StockVersion, l.Line.Line.StockLine),
            l.Line.Line.GrniAccount,
            l.Line.Line.GrniDimensions,
            party,
            OrderRules.Line(i),
            OrderRules.At(i, "receiptLineNo"),
            l.Line.Line.AdjustmentAccount)).ToArray();
        var plan = StockPostings.OutboundFixed(c.PostingDate, outbound, OrderRules.Name<PostPurchaseReturnShipment>(), reads, errors);
        if (plan is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, OrderNumberSeries.PurchaseReturnKind, OrderNumberSeries.PurchaseReturn, OrderRules.Name<PostPurchaseReturnShipment>(), c.PostingDate, c.PostingDate, PurchaseStreams.Party(vendor.VendorId), null, null));
        return Decision.WithNumber(series, no =>
        {
            var posted = plan.Post(no.Value, StockMovementKind.PurchaseReturn);
            var returnLines = lines.Select((l, i) => new PurchaseReturnShipmentPostedLine(
                i + 1,
                l.Receipt.No,
                l.Line.Line.LineNo,
                l.Receipt.OrderNo,
                l.Line.Line.OrderLineNo,
                l.Line.Line.ItemNo,
                l.Line.Line.LocationCode,
                outbound[i].Bin,
                outbound[i].Lot,
                l.Input.Serials,
                l.Input.Quantity,
                -posted.Lines[i].Value,
                l.U,
                l.Uv,
                l.I,
                l.Iv,
                l.Line.Line.UnitPrice,
                l.Receipt.Currency,
                l.Line.Line.GrniAccount,
                l.Line.Line.GrniDimensions,
                l.Line.Line.ProductGroup,
                l.Line.Line.AdjustmentAccount,
                posted.Lines[i].Version,
                posted.Lines[i].Line,
                posted.Lines[i].PurchasePriceVarianceAccount,
                posted.Lines[i].Difference)).ToArray();

            var journal = new List<JournalLine>();
            journal.AddRange(posted.Lines.Select(l => l.InventoryLine(no.Value, accounting)));
            journal.AddRange(Grni(company, no.Value, returnLines, 1m, party, accounting, reads));
            journal.AddRange(Adjustments(company, no.Value, returnLines, 1m, accounting, reads));
            journal.AddRange(Variances(company, no.Value, returnLines, 1m, party, accounting, reads));

            var decision = Decision.Emit(OrderStreams.PurchaseReturn(company, no.Value), new PurchaseReturnShipmentPosted(no.Value, vendor.VendorId, c.PostingDate, returnLines));
            foreach (var group in returnLines.GroupBy(l => l.ReceiptNo, StringComparer.Ordinal))
            {
                decision = decision.AndEmit(
                    OrderStreams.PurchaseReceipt(company, group.Key),
                    new PurchaseReceiptReturnPosted(group.Key, no.Value, c.PostingDate, [.. group.Select(Returned)]));
            }

            foreach (var e in posted.Events)
            {
                decision = decision.AndEmit(e.Stream, e.Event);
            }

            return OrderRules.AndPost(decision, c.PostingDate, journal, no.Value);
        });
    }

    public static Decision Reverse(ReversePurchaseReturnShipment c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var shipment = Return(company, c.ReturnShipmentNo, reads);
        if (shipment is null)
        {
            return Decision.Refuse(NotFound(c.ReturnShipmentNo, "returnShipmentNo"));
        }

        if (shipment.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ReturnShipmentAlreadyReversed, $"Return {shipment.No} is already reversed.", "returnShipmentNo", "return-reversed-once", args: ErrorArgs.Of(("return", shipment.No))));
        }

        if (c.PostingDate < shipment.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ReverseBeforeReturn, "The reversal cannot be dated before the return.", "postingDate", "reversal-not-before-return", args: ErrorArgs.Of(("date", ErrorArgs.Date(shipment.PostingDate)))));
        }

        var memos = shipment.Lines.SelectMany(l => l.Credits).Select(t => t.CreditMemoNo).Distinct(StringComparer.Ordinal).ToArray();
        if (memos.Length > 0)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ReturnCredited,
                $"Return {shipment.No} is credited by {string.Join(", ", memos)}.",
                "returnShipmentNo",
                "return-not-credited-before-reversal",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(ReversePurchaseCreditMemo))!, $"Reverse the vendor's credit memo {memos[0]} first."),
                ErrorArgs.Of(("return", shipment.No), ("creditMemos", string.Join(", ", memos)))));
        }

        var party = PurchaseStreams.Party(shipment.VendorId);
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
            l.Line.GrniAccount,
            l.Line.GrniDimensions,
            party,
            l.Line.AdjustmentAccount)).ToArray();
        var plan = StockPostings.ReverseOutbound(c.PostingDate, reversed, OrderRules.Name<ReversePurchaseReturnShipment>(), "returnShipmentNo", reads, errors);
        if (plan is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var posted = plan.Post(shipment.No, StockMovementKind.Reversal);
        var lines = shipment.Lines.Select(l => l.Line).ToArray();
        var journal = new List<JournalLine>();
        journal.AddRange(posted.Lines.Select(l => l.InventoryLine(shipment.No, accounting)));
        journal.AddRange(Grni(company, shipment.No, lines, -1m, party, accounting, reads));
        journal.AddRange(Adjustments(company, shipment.No, lines, -1m, accounting, reads));
        journal.AddRange(Variances(company, shipment.No, lines, -1m, party, accounting, reads));
        journal.AddRange(OrderRules.StandardDifferences(company, shipment.No, posted.Lines, accounting, reads));

        var decision = Decision.Emit(OrderStreams.PurchaseReturn(company, shipment.No), new PurchaseReturnShipmentReversed(shipment.No, c.PostingDate));
        foreach (var group in lines.GroupBy(l => l.ReceiptNo, StringComparer.Ordinal))
        {
            decision = decision.AndEmit(
                OrderStreams.PurchaseReceipt(company, group.Key),
                new PurchaseReceiptReturnReversed(group.Key, shipment.No, c.PostingDate, [.. group.Select(Returned)]));
        }

        foreach (var e in posted.Events)
        {
            decision = decision.AndEmit(e.Stream, e.Event);
        }

        return OrderRules.AndPost(decision, c.PostingDate, journal, shipment.No);
    }

    /// <summary>A return shipment by number, a version read, or null.</summary>
    public static PurchaseReturnState? Return(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrWhiteSpace(no) ? null : reads.Get<PurchaseReturnState>(OrderStreams.PurchaseReturn(company, no));

    /// <summary>The refusal of an unknown return shipment.</summary>
    public static TypedError NotFound(string? no, string field) => new(
        OrderErrors.ReturnShipmentNotFound, $"There is no return to vendor {no}.", field, "return-exists", args: ErrorArgs.Of(("no", no)));

    private static ReceiptReturnedLine Returned(PurchaseReturnShipmentPostedLine l) =>
        new(l.ReceiptLineNo, l.LineNo, l.Quantity, l.UninvoicedQuantity, l.UninvoicedValue, l.InvoicedQuantity, l.InvoicedValue);

    /// <summary>The GRNI lines of a return: the uninvoiced take plus the invoiced cost, per account and dimensions, with the vendor.</summary>
    private static IEnumerable<JournalLine> Grni(
        CompanyId company, string no, IReadOnlyList<PurchaseReturnShipmentPostedLine> lines, decimal sign, PartyRef party, Currency accounting, IReadContext reads) =>
        lines.GroupBy(l => (l.GrniAccount, l.GrniDimensions))
            .Select(g => (g.Key, Amount: g.Sum(l => l.UninvoicedValue + l.InvoicedValue)))
            .Where(g => g.Amount != 0m)
            .Select(g => new JournalLine(
                g.Key.GrniAccount,
                new Money(sign * g.Amount, accounting),
                g.Key.GrniDimensions,
                Description: $"{no} {PostingSetup.AccountName(company, g.Key.GrniAccount, reads)}",
                Party: party));

    /// <summary>What the stock no longer held when the value was capped: the difference to the GRNI debit, on the adjustment account.</summary>
    private static IEnumerable<JournalLine> Adjustments(
        CompanyId company, string no, IReadOnlyList<PurchaseReturnShipmentPostedLine> lines, decimal sign, Currency accounting, IReadContext reads) =>
        lines.GroupBy(l => l.AdjustmentAccount)
            .Select(g => (Account: g.Key, Amount: g.Sum(l => l.Value - (l.UninvoicedValue + l.InvoicedValue) - l.PurchasePriceVariance)))
            .Where(g => g.Amount != 0m)
            .Select(g => new JournalLine(g.Account, new Money(sign * g.Amount, accounting), Dimensions.None, Description: $"{no} {PostingSetup.AccountName(company, g.Account, reads)}"));

    /// <summary>A standard item's purchase price variance of a return (the rule's value minus the receipt's), with the vendor (MF48).</summary>
    private static IEnumerable<JournalLine> Variances(
        CompanyId company, string no, IReadOnlyList<PurchaseReturnShipmentPostedLine> lines, decimal sign, PartyRef party, Currency accounting, IReadContext reads) =>
        lines.Where(l => l.PurchasePriceVariance != 0m)
            .GroupBy(l => l.PurchasePriceVarianceAccount!, StringComparer.Ordinal)
            .Select(g => (Account: g.Key, Amount: g.Sum(l => l.PurchasePriceVariance)))
            .Where(g => g.Amount != 0m)
            .Select(g => new JournalLine(g.Account, new Money(sign * g.Amount, accounting), Dimensions.None, Description: $"{no} {PostingSetup.AccountName(company, g.Account, reads)}", Party: party));

    /// <summary>What a receipt line has left while a return's lines take from it.</summary>
    private sealed record Left(decimal Returned, decimal NotInvoicedQuantity, decimal NotInvoicedValue, decimal InvoicedQuantity, decimal InvoicedValue);

    /// <summary>
    /// Answers <see cref="InventorySlots.DocumentSources"/>: a return to a vendor is reversed with
    /// <c>purchase.reverse-return-shipment</c>.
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

            return reads.Use<PurchaseReturnState, bool>(OrderStreams.PurchaseReturn(request.Company, request.DocumentNo), s => s is not null)
                ? OrderRules.Name<ReversePurchaseReturnShipment>()
                : null;
        }
    }
}
