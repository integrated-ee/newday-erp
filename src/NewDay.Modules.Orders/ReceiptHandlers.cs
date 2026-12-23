using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>
/// Purchase receipts and their reversal (docs/specs/orders.md §3 and §5): goods come into stock at the order's price
/// through inventory's posting API, against goods received not invoiced with the vendor as party.
/// </summary>
internal static class ReceiptHandlers
{
    public static Decision Post(PostPurchaseReceipt c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var order = OrderRules.Order(company, c.OrderNo, reads);
        if (order is null)
        {
            return Decision.Refuse(OrderRules.OrderNotFound(c.OrderNo));
        }

        switch (order.Status)
        {
            case PurchaseOrderStatus.Cancelled:
                return Decision.Refuse(OrderRules.OrderCancelled(order.No));
            case PurchaseOrderStatus.Closed:
                return Decision.Refuse(OrderRules.OrderClosed(order.No));
            case PurchaseOrderStatus.Draft:
                return Decision.Refuse(new TypedError(
                    OrderErrors.OrderNotIssued,
                    $"Order {order.No} is a draft; issue it before receiving goods.",
                    "orderNo",
                    "order-issued-before-receipt",
                    new SuggestedCommand(OrderRules.Name<IssuePurchaseOrder>(), $"Issue order {order.No}."),
                    ErrorArgs.Of(("no", order.No))));
        }

        if (c.Lines is null || c.Lines.Count == 0)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.NoLines, "The receipt needs at least one line.", "lines", "receipt-has-lines"));
        }

        if (c.Lines.Count > OrderRules.MaxLines)
        {
            return Decision.Refuse(new TypedError(InventoryErrors.TooManyLines, "A receipt has at most 500 lines.", "lines", "receipt-at-most-500-lines"));
        }

        StockPostings.Prefetch(
            c.Lines.Select(l => l is null ? null : order.Line(l.OrderLineNo)).OfType<PurchaseOrderLineState>()
                .Where(l => l.Line.Kind != PurchaseOrderLineKind.Subcontract)
                .Select(l => new StockRef(l.Line.ItemNo, l.Line.LocationCode)),
            reads);
        var errors = new List<TypedError>();
        var requested = new Dictionary<int, decimal>();
        var lines = new List<(PurchaseReceiptLineInput Input, PurchaseOrderLineState Line, OrderPostingSetupState Setup, string ItemNo, string ProductGroup, int Index)>();
        var subcontracts = new List<(PurchaseReceiptLineInput Input, PurchaseOrderLineState Line, int Index)>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var input = c.Lines[i];
            var line = input is null ? null : order.Line(input.OrderLineNo);
            if (line is null)
            {
                errors.Add(new TypedError(
                    OrderErrors.OrderLineNotFound,
                    $"The order has no line {input?.OrderLineNo}.",
                    OrderRules.At(i, "orderLineNo"),
                    "order-line-exists",
                    args: ErrorArgs.Of(("lineNo", OrderRules.Number(input?.OrderLineNo ?? 0)))));
                continue;
            }

            // The lines of one receipt add up: each is checked against what is outstanding after the lines before it.
            if (input!.Quantity > 0)
            {
                var cumulative = requested.GetValueOrDefault(line.Line.LineNo) + input.Quantity;
                requested[line.Line.LineNo] = cumulative;
                if (line.Received + cumulative > line.Line.Quantity)
                {
                    var outstanding = Math.Max(0m, line.Line.Quantity - line.Received);
                    errors.Add(new TypedError(
                        OrderErrors.OverReceipt,
                        $"Only {OrderRules.Number(outstanding)} of this line is still expected: {OrderRules.Number(line.Line.Quantity)} ordered, {OrderRules.Number(line.Received)} received.",
                        OrderRules.At(i, "quantity"),
                        "receipt-within-order",
                        new SuggestedCommand(OrderRules.Name<ChangePurchaseOrder>(), $"Raise the quantity of line {line.Line.LineNo} of order {order.No} first."),
                        ErrorArgs.Of(
                            ("ordered", OrderRules.Number(line.Line.Quantity)),
                            ("received", OrderRules.Number(line.Received)),
                            ("requested", OrderRules.Number(cumulative)),
                            ("outstanding", OrderRules.Number(outstanding)))));
                }
            }

            if (line.Line.Kind == PurchaseOrderLineKind.Subcontract)
            {
                if (c.Opening)
                {
                    // An opening receipt brings stock on hand into the books; subcontracted work is no stock (review minor 7).
                    errors.Add(new TypedError(
                        OrderErrors.OpeningReceiptSubcontractLine,
                        $"Line {line.Line.LineNo} of {order.No} is subcontracted work; an opening receipt takes only goods.",
                        OrderRules.At(i, "orderLineNo"),
                        "opening-receipt-goods-only",
                        args: ErrorArgs.Of(("lineNo", OrderRules.Number(line.Line.LineNo)))));
                    continue;
                }

                // A subcontract line moves no stock (docs/specs/manufacturing.md M4): Manufacturing links it below.
                subcontracts.Add((input, line, i));
                continue;
            }

            var item = reads.Get<ItemState>(InventoryStreams.Item(company, line.Line.ItemNo));
            if (item is null)
            {
                // The order line names an item the company no longer has: refused here, on the line, since a line left
                // out here would never reach inventory's posting API.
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

            lines.Add((input, line, setup, item.No, item.ProductGroup, i));
        }

        if (subcontracts.Count > 0 && errors.Count == 0)
        {
            var answer = reads.Provide(
                OrderSlots.SubcontractLink,
                new SubcontractLinkRequest(
                    order.VendorId,
                    SubcontractLinkPurpose.Receipt,
                    c.PostingDate,
                    [.. subcontracts.Select(l => new SubcontractLinkLine(l.Index, l.Line.Line.ProductionOrderNo!, l.Line.Line.OperationNo!.Value, l.Input.ForUnit))]));
            if (answer is null)
            {
                errors.AddRange(subcontracts.Select(l => PurchaseOrderHandlers.SubcontractUnavailable(l.Index)));
            }
            else
            {
                errors.AddRange(answer.Errors);
                foreach (var link in answer.Errors.Count > 0 ? [] : answer.Links)
                {
                    var (input, line, index) = subcontracts.First(l => l.Index == link.Index);
                    var setup = OrderRules.Setup(company, link.ProductGroup, reads);
                    if (setup is null)
                    {
                        errors.Add(OrderRules.SetupMissing(link.ProductGroup, OrderRules.At(index, "orderLineNo")));
                        continue;
                    }

                    lines.Add((input, line, setup, link.OutputItemNo, link.ProductGroup, index));
                }
            }
        }

        lines.Sort((a, b) => a.Index.CompareTo(b.Index));

        var rate = ExchangeRates.Lookup(company, order.Currency, c.PostingDate, "postingDate", reads);
        if (!rate.Found)
        {
            errors.Add(rate.Error!);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var party = PurchaseStreams.Party(order.VendorId);
        var currency = rate.Currency;
        var priced = lines.Select(l =>
        {
            var source = OrderRules.Round(l.Input.Quantity * l.Line.Line.UnitPrice, currency.Decimals);
            var value = rate.IsBaseCurrency ? source : OrderRules.Round(source * rate.Rate, accounting.Decimals);
            return (l.Input, l.Line, l.Setup, l.ItemNo, l.ProductGroup, Source: source, Value: value, Subcontract: l.Line.Line.Kind == PurchaseOrderLineKind.Subcontract, l.Index);
        }).ToArray();
        var stocked = priced.Where(l => !l.Subcontract).ToArray();
        var inbound = stocked.Select(l => new InboundStockLine(
            l.Line.Line.ItemNo,
            l.Line.Line.LocationCode,
            l.Input.Quantity,
            l.Value,
            l.Input.Bin,
            l.Input.Lot,
            l.Input.LotExpiry,
            l.Input.Serials,
            l.Setup.GrniAccount,
            l.Line.Line.Dimensions,
            party,
            OrderRules.Line(l.Index),
            OrderRules.At(l.Index, "orderLineNo")) { LotAttributes = l.Input.LotAttributes }).ToArray();
        var plan = inbound.Length == 0 ? null : StockPostings.Inbound(c.PostingDate, inbound, OrderRules.Name<PostPurchaseReceipt>(), reads, errors);
        if ((plan is null && inbound.Length > 0) || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var names = priced.Select(l => l.Setup.GrniAccount).Distinct(StringComparer.Ordinal)
            .ToDictionary(a => a, a => PostingSetup.AccountName(company, a, reads), StringComparer.Ordinal);
        var deliveryNote = string.IsNullOrWhiteSpace(c.VendorDeliveryNote) ? null : c.VendorDeliveryNote.Trim();
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, OrderNumberSeries.PurchaseReceiptKind, OrderNumberSeries.PurchaseReceipt, OrderRules.Name<PostPurchaseReceipt>(), c.PostingDate, c.PostingDate, party, order.LocationCode, order.Currency));
        return Decision.WithNumber(series, no =>
        {
            var posted = plan?.Post(no.Value, StockMovementKind.PurchaseReceipt);
            var postedLines = posted?.Lines ?? [];
            var k = 0;
            var receiptLines = priced.Select((l, i) =>
            {
                if (l.Subcontract)
                {
                    // No stock: the item is the production order's output, the location empty (erratum E52); Manufacturing's
                    // contributor posts the WIP debit against this GRNI account.
                    return new PurchaseReceiptPostedLine(
                        i + 1,
                        l.Line.Line.LineNo,
                        l.ItemNo,
                        string.Empty,
                        null,
                        null,
                        null,
                        null,
                        l.Input.Quantity,
                        l.Line.Line.UnitPrice,
                        currency.Code,
                        rate.Rate,
                        l.Source,
                        l.Value,
                        l.ProductGroup,
                        l.Setup.GrniAccount,
                        l.Line.Line.Dimensions,
                        string.Empty,
                        0,
                        0)
                    {
                        Kind = PurchaseOrderLineKind.Subcontract,
                        ProductionOrderNo = l.Line.Line.ProductionOrderNo,
                        OperationNo = l.Line.Line.OperationNo,
                        ForUnit = l.Input.ForUnit,
                    };
                }

                var p = postedLines[k++];
                return new PurchaseReceiptPostedLine(
                    i + 1,
                    l.Line.Line.LineNo,
                    l.Line.Line.ItemNo,
                    l.Line.Line.LocationCode,
                    l.Input.Bin,
                    l.Input.Lot,
                    l.Input.LotExpiry,
                    l.Input.Serials,
                    l.Input.Quantity,
                    l.Line.Line.UnitPrice,
                    currency.Code,
                    rate.Rate,
                    l.Source,
                    l.Value,
                    l.ProductGroup,
                    l.Setup.GrniAccount,
                    l.Line.Line.Dimensions,
                    p.AdjustmentAccount,
                    p.Version,
                    p.Line,
                    p.Standard,
                    p.PurchasePriceVarianceAccount,
                    p.Difference);
            }).ToArray();

            var journal = new List<JournalLine>();
            journal.AddRange(postedLines.Select(l => l.InventoryLine(no.Value, accounting)));

            // A standard item's stock takes the rule's value; what the receipt is worth beyond it is the purchase price
            // variance, with the vendor (docs/specs/manufacturing.md MF41).
            foreach (var group in receiptLines.Where(l => l.PurchasePriceVariance != 0m).GroupBy(l => l.PurchasePriceVarianceAccount!, StringComparer.Ordinal))
            {
                journal.Add(new JournalLine(
                    group.Key,
                    new Money(group.Sum(l => l.PurchasePriceVariance), accounting),
                    Dimensions.None,
                    Description: $"{no.Value} {PostingSetup.AccountName(company, group.Key, reads)}",
                    Party: party));
            }
            foreach (var group in receiptLines.Where(l => l.Kind == PurchaseOrderLineKind.Item).GroupBy(l => (l.GrniAccount, l.GrniDimensions)))
            {
                var value = group.Sum(l => l.Value);
                var source = group.Sum(l => l.SourceValue);
                journal.Add(new JournalLine(
                    group.Key.GrniAccount,
                    new Money(-value, accounting),
                    group.Key.GrniDimensions,
                    SourceAmount: rate.IsBaseCurrency ? null : new Money(-source, currency),
                    Description: $"{no.Value} {names[group.Key.GrniAccount]}",
                    Party: party));
            }

            // An opening receipt turns legacy balances into referenced ones (OR40): the stock it brings in comes out of the
            // inventory account's unreferenced part, and its GRNI out of the GRNI account's part with no party.
            if (c.Opening)
            {
                foreach (var group in postedLines.GroupBy(l => l.InventoryAccount))
                {
                    journal.Add(new JournalLine(group.Key, new Money(-group.Sum(l => l.Value), accounting), Dimensions.None, Description: $"{no.Value} {PostingSetup.AccountName(company, group.Key, reads)}"));
                }

                foreach (var group in receiptLines.Where(l => l.Kind == PurchaseOrderLineKind.Item).GroupBy(l => l.GrniAccount))
                {
                    journal.Add(new JournalLine(group.Key, new Money(group.Sum(l => l.Value), accounting), Dimensions.None, Description: $"{no.Value} {names[group.Key]}"));
                }
            }

            var decision = Decision
                .Emit(OrderStreams.PurchaseReceipt(company, no.Value), new PurchaseReceiptPosted(no.Value, order.No, order.VendorId, c.PostingDate, deliveryNote, c.Opening, receiptLines))
                .AndEmit(OrderStreams.PurchaseOrder(company, order.No), new PurchaseOrderReceived(order.No, no.Value, [.. receiptLines.Select(l => new OrderLineQuantity(l.OrderLineNo, l.Quantity))]));
            foreach (var e in posted?.Events ?? [])
            {
                decision = decision.AndEmit(e.Stream, e.Event);
            }

            return OrderRules.AndPost(decision, c.PostingDate, journal, no.Value);
        });
    }

    public static Decision Reverse(ReversePurchaseReceipt c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var receipt = OrderRules.Receipt(company, c.ReceiptNo, reads);
        if (receipt is null)
        {
            return Decision.Refuse(new TypedError(OrderErrors.ReceiptNotFound, $"There is no purchase receipt {c.ReceiptNo}.", "receiptNo", "receipt-exists", args: ErrorArgs.Of(("no", c.ReceiptNo))));
        }

        if (receipt.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(OrderErrors.ReceiptAlreadyReversed, $"Receipt {receipt.No} is already reversed.", "receiptNo", "receipt-reversed-once", args: ErrorArgs.Of(("receipt", receipt.No))));
        }

        if (c.PostingDate < receipt.PostingDate)
        {
            return Decision.Refuse(new TypedError(OrderErrors.ReverseBeforeReceipt, "The reversal cannot be dated before the receipt.", "postingDate", "reversal-not-before-receipt", args: ErrorArgs.Of(("date", ErrorArgs.Date(receipt.PostingDate)))));
        }

        if (receipt.Lines.Any(l => l.Returned > 0m))
        {
            var returns = string.Join(", ", receipt.Returns ?? []);
            return Decision.Refuse(new TypedError(
                OrderErrors.ReceiptReturned,
                $"Receipt {receipt.No} has goods returned by {returns}.",
                "receiptNo",
                "receipt-not-returned-before-reversal",
                new SuggestedCommand(OrderRules.Name<ReversePurchaseReturnShipment>(), "Reverse the return first."),
                ErrorArgs.Of(("receipt", receipt.No), ("returns", returns))));
        }

        var invoices = receipt.Lines.SelectMany(l => l.Takes).Select(t => t.InvoiceNo).Distinct(StringComparer.Ordinal).ToArray();
        if (invoices.Length > 0 || receipt.Lines.Any(l => l.NotInvoicedQuantity != l.Line.Quantity))
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.ReceiptInvoiced,
                $"Receipt {receipt.No} is invoiced by {string.Join(", ", invoices)}.",
                "receiptNo",
                "receipt-not-invoiced-before-reversal",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(PostPurchaseCreditMemo))!, "Credit the invoice first."),
                ErrorArgs.Of(("receipt", receipt.No), ("invoices", string.Join(", ", invoices)))));
        }

        // A landed-cost charge still on the receipt (review M3, erratum E37): the receipt's layer carries it, so the charge is
        // credited first.
        var charged = receipt.Lines.Where(l => l.Charged != 0m).Select(l => l.Line.LineNo).ToArray();
        if (charged.Length > 0)
        {
            var lines = string.Join(", ", charged.Select(OrderRules.Number));
            return Decision.Refuse(new TypedError(
                OrderErrors.ReceiptChargedUncredited,
                $"Receipt {receipt.No} has landed-cost charges on line {lines} that are not credited.",
                "receiptNo",
                "receipt-charges-credited-before-reversal",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(PostStandalonePurchaseCreditMemo))!, "Credit the charges first: a vendor credit memo line naming the charge's receipt and line."),
                ErrorArgs.Of(("receipt", receipt.No), ("lines", lines))));
        }

        var party = PurchaseStreams.Party(receipt.VendorId);
        var errors = new List<TypedError>();
        var subcontracts = receipt.Lines.Where(l => l.Line.Kind == PurchaseOrderLineKind.Subcontract).ToArray();
        if (subcontracts.Length > 0)
        {
            // Manufacturing checks the production orders (closed, backdated); its contributor posts the reversal's WIP and GRNI.
            var answer = reads.Provide(
                OrderSlots.SubcontractLink,
                new SubcontractLinkRequest(
                    receipt.VendorId,
                    SubcontractLinkPurpose.ReceiptReversal,
                    c.PostingDate,
                    [.. subcontracts.Select(l => new SubcontractLinkLine(l.Line.LineNo - 1, l.Line.ProductionOrderNo!, l.Line.OperationNo!.Value, l.Line.ForUnit))],
                    "receiptNo"));
            if (answer is null)
            {
                return Decision.Refuse(PurchaseOrderHandlers.SubcontractUnavailable(subcontracts[0].Line.LineNo - 1));
            }

            if (answer.Errors.Count > 0)
            {
                return Decision.Refuse(answer.Errors);
            }
        }

        var items = receipt.Lines.Where(l => l.Line.Kind == PurchaseOrderLineKind.Item).ToArray();
        var reversed = items.Select(l => new ReversedStockLine(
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
            l.Line.AdjustmentAccount,
            // A standard item's line says what it moved: its value less its purchase price variance.
            MovedValue: l.Line.StandardCost is null ? null : l.Line.Value - l.Line.PurchasePriceVariance)).ToArray();
        var plan = reversed.Length == 0 ? null : StockPostings.ReverseInbound(c.PostingDate, reversed, OrderRules.Name<ReversePurchaseReceipt>(), "receiptNo", reads, errors);
        if ((plan is null && reversed.Length > 0) || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var posted = plan?.Post(receipt.No, StockMovementKind.Reversal);
        var postedLines = posted?.Lines ?? [];
        var foreign = receipt.Currency != accounting.Code;
        var currency = foreign ? new Currency(receipt.Currency, OrderRules.CurrencyDecimals(company, receipt.Currency, accounting, reads) ?? 2) : accounting;
        var journal = new List<JournalLine>();
        foreach (var group in items.GroupBy(l => (l.Line.GrniAccount, l.Line.GrniDimensions)))
        {
            journal.Add(new JournalLine(
                group.Key.GrniAccount,
                new Money(group.Sum(l => l.Line.Value), accounting),
                group.Key.GrniDimensions,
                SourceAmount: foreign ? new Money(group.Sum(l => l.Line.SourceValue), currency) : null,
                Description: $"{receipt.No} {PostingSetup.AccountName(company, group.Key.GrniAccount, reads)}",
                Party: party));
        }

        journal.AddRange(postedLines.Select(l => l.InventoryLine(receipt.No, accounting)));

        // A standard line gives its purchase price variance back exactly, with the vendor (MF43).
        foreach (var group in postedLines.Where(l => l.Difference != 0m).GroupBy(l => l.PurchasePriceVarianceAccount!, StringComparer.Ordinal))
        {
            journal.Add(new JournalLine(
                group.Key,
                new Money(group.Sum(l => l.Difference), accounting),
                Dimensions.None,
                Description: $"{receipt.No} {PostingSetup.AccountName(company, group.Key, reads)}",
                Party: party));
        }

        // A capped reversal still clears the receipt's whole GRNI; what the stock no longer holds goes to the adjustment
        // account (for a standard line, the rule's difference to the value it added).
        var adjustments = items.Select((l, i) => (l.Line.AdjustmentAccount, Amount: -(l.Line.Value + postedLines[i].Value + postedLines[i].Difference)))
            .Where(a => a.Amount != 0m)
            .GroupBy(a => a.AdjustmentAccount);
        foreach (var group in adjustments)
        {
            journal.Add(new JournalLine(group.Key, new Money(group.Sum(a => a.Amount), accounting), Dimensions.None, Description: $"{receipt.No} {PostingSetup.AccountName(company, group.Key, reads)}"));
        }

        if (receipt.Opening)
        {
            // Review B1: the reversal mirrors the opening receipt. Its unreferenced inventory and GRNI offsets are at the
            // receipt value V, as posted; the referenced stock line leaves at what the stock still holds (v′), and the
            // capped part V − v′ went to the adjustment account above.
            foreach (var group in items.Select((l, i) => (postedLines[i].InventoryAccount, l.Line.Value)).GroupBy(l => l.InventoryAccount))
            {
                journal.Add(new JournalLine(group.Key, new Money(group.Sum(l => l.Value), accounting), Dimensions.None, Description: $"{receipt.No} {PostingSetup.AccountName(company, group.Key, reads)}"));
            }

            foreach (var group in items.GroupBy(l => l.Line.GrniAccount))
            {
                journal.Add(new JournalLine(group.Key, new Money(-group.Sum(l => l.Line.Value), accounting), Dimensions.None, Description: $"{receipt.No} {PostingSetup.AccountName(company, group.Key, reads)}"));
            }
        }

        var decision = Decision
            .Emit(OrderStreams.PurchaseReceipt(company, receipt.No), new PurchaseReceiptReversed(receipt.No, c.PostingDate))
            .AndEmit(
                OrderStreams.PurchaseOrder(company, receipt.OrderNo),
                new PurchaseOrderReceiptReversed(receipt.OrderNo, receipt.No, [.. receipt.Lines.Select(l => new OrderLineQuantity(l.Line.OrderLineNo, -l.Line.Quantity))]));
        foreach (var e in posted?.Events ?? [])
        {
            decision = decision.AndEmit(e.Stream, e.Event);
        }

        return OrderRules.AndPost(decision, c.PostingDate, journal, receipt.No);
    }

    /// <summary>
    /// Answers <see cref="InventorySlots.DocumentSources"/>: a purchase receipt is reversed with
    /// <c>purchase.reverse-receipt</c> (docs/specs/orders.md I3).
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

            return reads.Use<PurchaseReceiptState, bool>(OrderStreams.PurchaseReceipt(request.Company, request.DocumentNo), s => s is not null)
                ? OrderRules.Name<ReversePurchaseReceipt>()
                : null;
        }
    }
}
