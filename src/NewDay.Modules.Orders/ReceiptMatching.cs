using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>
/// Purchase invoices matched to receipts (docs/specs/orders.md §4, §5; ADR 0033 item 3): the
/// <see cref="PurchasingSlots.ReceiptMatch"/> provider that checks each matched line and says how much GRNI it clears,
/// and the contributors of the invoice, its credit memo and the credit memo's reversal that record the take on the
/// receipt and move the share of the price difference still on hand to stock. Pure.
/// </summary>
internal static class ReceiptMatching
{
    /// <summary>
    /// C: the take of <paramref name="quantity"/> from what is not yet invoiced (<paramref name="remainingQuantity"/>,
    /// <paramref name="remainingValue"/>): the last take gets exactly the rest, any other round(V × q / Q, 2).
    /// </summary>
    public static decimal Take(decimal quantity, decimal remainingQuantity, decimal remainingValue, int decimals) =>
        quantity <= 0m || remainingQuantity <= 0m ? 0m
        : quantity >= remainingQuantity ? remainingValue
        : OrderRules.Round(remainingValue * quantity / remainingQuantity, decimals);

    /// <summary>Answers <see cref="PurchasingSlots.ReceiptMatch"/>: checks every matched line and takes C in line order.</summary>
    internal sealed class Provider : IChainedProvider<ReceiptMatchRequest, ReceiptMatchAnswer?>
    {
        public ReceiptMatchAnswer? Provide(ReceiptMatchRequest request, ReceiptMatchAnswer? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;
            var decimals = OrderRules.AccountingCurrency(reads)?.Decimals ?? 2;

            // Chained: another provider's refusals stay.
            var errors = new List<TypedError>(previous?.Errors ?? []);
            var matches = new List<ReceiptMatch>();
            var remaining = new Dictionary<(string Receipt, int Line), (decimal Quantity, decimal Value)>();
            var notCredited = new Dictionary<(string Return, int Line), (decimal Quantity, decimal Value)>();
            var charges = new Dictionary<(string Receipt, int Line), decimal>();
            foreach (var line in request.Lines)
            {
                if (line.Charge)
                {
                    if (MatchCharge(company, request, line, charges, reads, errors) is { } charge)
                    {
                        matches.Add(charge);
                    }

                    continue;
                }

                if (line.ReturnShipmentNo is not null)
                {
                    if (MatchReturn(company, request, line, decimals, notCredited, reads, errors) is { } credit)
                    {
                        matches.Add(credit);
                    }

                    continue;
                }

                var receiptField = OrderRules.At(line.Index, "receiptNo");
                var receipt = OrderRules.Receipt(company, line.ReceiptNo, reads);
                if (receipt is null)
                {
                    errors.Add(new TypedError(
                        OrderErrors.ReceiptNotFound,
                        $"There is no purchase receipt {line.ReceiptNo}.",
                        receiptField,
                        "receipt-exists",
                        args: ErrorArgs.Of(("no", line.ReceiptNo))));
                    continue;
                }

                if (receipt.ReversedOn is not null)
                {
                    errors.Add(Reversed(receipt.No, receiptField));
                    continue;
                }

                if (receipt.VendorId != request.VendorId)
                {
                    errors.Add(new TypedError(
                        OrderErrors.ReceiptVendorMismatch,
                        $"Receipt {receipt.No} is from another vendor.",
                        receiptField,
                        "receipt-same-vendor",
                        args: ErrorArgs.Of(("vendor", receipt.VendorId.ToString("D")))));
                    continue;
                }

                if (!string.Equals(receipt.Currency, request.Currency, StringComparison.Ordinal))
                {
                    errors.Add(new TypedError(
                        OrderErrors.ReceiptCurrencyMismatch,
                        $"Receipt {receipt.No} is in {receipt.Currency}; invoice it in {receipt.Currency}.",
                        receiptField,
                        "receipt-same-currency",
                        args: ErrorArgs.Of(("currency", receipt.Currency))));
                    continue;
                }

                var receiptLine = receipt.Line(line.ReceiptLineNo);
                if (receiptLine is null)
                {
                    errors.Add(new TypedError(
                        OrderErrors.ReceiptLineNotFound,
                        $"Receipt {receipt.No} has no line {line.ReceiptLineNo}.",
                        OrderRules.At(line.Index, "receiptLineNo"),
                        "receipt-line-exists",
                        args: ErrorArgs.Of(("receipt", receipt.No), ("line", OrderRules.Number(line.ReceiptLineNo)))));
                    continue;
                }

                var key = (receipt.No, receiptLine.Line.LineNo);
                var (q, v) = remaining.TryGetValue(key, out var left) ? left : (receiptLine.NotInvoicedQuantity, receiptLine.NotInvoicedValue);
                if (line.Quantity > q)
                {
                    errors.Add(OverInvoiced(q, line.Quantity, OrderRules.At(line.Index, "quantity")));
                    continue;
                }

                var setup = OrderRules.Setup(company, receiptLine.Line.ProductGroup, reads);
                if (setup is null)
                {
                    errors.Add(OrderRules.SetupMissing(receiptLine.Line.ProductGroup, receiptField));
                    continue;
                }

                // A subcontract line's difference goes to the price-difference account; Manufacturing moves it to WIP (MF143).
                var differenceAccount = receiptLine.Line.Kind == PurchaseOrderLineKind.Subcontract
                    ? setup.PriceDifferenceAccount
                    : DifferenceAccount(company, receiptLine.Line.ItemNo, receiptLine.Line.ProductGroup, setup, reads);
                if (reads.Use<AccountState, bool>(FinanceStreams.Account(company, differenceAccount), a => a is { Blocked: true }))
                {
                    errors.Add(new TypedError(
                        FinanceErrors.AccountBlocked,
                        $"The price-difference account {differenceAccount} of product group {receiptLine.Line.ProductGroup} is blocked.",
                        receiptField,
                        "price-difference-account-not-blocked",
                        args: ErrorArgs.Of(("account", differenceAccount))));
                    continue;
                }

                var cleared = Take(line.Quantity, q, v, decimals);
                remaining[key] = (q - line.Quantity, v - cleared);
                matches.Add(new ReceiptMatch(line.Index, receiptLine.Line.ProductGroup, receiptLine.Line.GrniAccount, differenceAccount, cleared, receiptLine.Line.GrniDimensions));
            }

            return errors.Count > 0 ? new ReceiptMatchAnswer([], errors) : new ReceiptMatchAnswer(matches, []);
        }
    }

    /// <summary>
    /// A landed-cost charge line (docs/specs/manufacturing.md MF123, MF137): the receipt line must exist and stand; it may be
    /// another vendor's and clears no GRNI. A credit memo's charge credits at most what the line's charges hold not yet
    /// credited (the lines of one memo add up). The whole amount posts to the price-difference account, or a standard
    /// item's PPV (MF135).
    /// </summary>
    private static ReceiptMatch? MatchCharge(
        CompanyId company,
        ReceiptMatchRequest request,
        ReceiptMatchLine line,
        Dictionary<(string Receipt, int Line), decimal> charges,
        IReadContext reads,
        List<TypedError> errors)
    {
        var receiptField = OrderRules.At(line.Index, "chargeReceiptNo");
        var receipt = OrderRules.Receipt(company, line.ReceiptNo, reads);
        if (receipt is null)
        {
            errors.Add(new TypedError(
                OrderErrors.ReceiptNotFound,
                $"There is no purchase receipt {line.ReceiptNo}.",
                receiptField,
                "receipt-exists",
                args: ErrorArgs.Of(("no", line.ReceiptNo))));
            return null;
        }

        if (receipt.ReversedOn is not null)
        {
            errors.Add(Reversed(receipt.No, receiptField));
            return null;
        }

        var receiptLine = receipt.Line(line.ReceiptLineNo);
        if (receiptLine is null)
        {
            errors.Add(new TypedError(
                OrderErrors.ChargeReceiptLineNotFound,
                $"Receipt {receipt.No} has no line {line.ReceiptLineNo} to charge.",
                receiptField,
                "charge-receipt-line-exists",
                args: ErrorArgs.Of(("receipt", receipt.No), ("line", OrderRules.Number(line.ReceiptLineNo)))));
            return null;
        }

        if (receiptLine.Line.Kind == PurchaseOrderLineKind.Subcontract)
        {
            // A subcontract receipt line put no goods into stock: a landed-cost charge has no layer to revalue (review M1).
            errors.Add(new TypedError(
                OrderErrors.ChargeSubcontractLine,
                $"Receipt {receipt.No} line {receiptLine.Line.LineNo} is subcontracted work; a landed-cost charge needs goods received into stock.",
                receiptField,
                "charge-goods-line",
                args: ErrorArgs.Of(("receipt", receipt.No), ("line", OrderRules.Number(receiptLine.Line.LineNo)))));
            return null;
        }

        if (request.Credit)
        {
            var key = (receipt.No, receiptLine.Line.LineNo);
            var left = charges.TryGetValue(key, out var rest) ? rest : receiptLine.Charged;
            if (line.AmountAccounting > left)
            {
                errors.Add(ChargeOverCredited(left, line.AmountAccounting, OrderRules.At(line.Index, "unitPrice")));
                return null;
            }

            charges[key] = left - line.AmountAccounting;
        }

        var setup = OrderRules.Setup(company, receiptLine.Line.ProductGroup, reads);
        if (setup is null)
        {
            errors.Add(OrderRules.SetupMissing(receiptLine.Line.ProductGroup, receiptField));
            return null;
        }

        var account = DifferenceAccount(company, receiptLine.Line.ItemNo, receiptLine.Line.ProductGroup, setup, reads);
        return new ReceiptMatch(line.Index, receiptLine.Line.ProductGroup, account, account, 0m, receiptLine.Line.GrniDimensions);
    }

    /// <summary>The refusal of a charge credit above the charges not yet credited (MF137).</summary>
    private static TypedError ChargeOverCredited(decimal notCredited, decimal requested, string field) => new(
        OrderErrors.ChargeOverCredited,
        $"Only {OrderRules.Number(notCredited)} of the charges on this receipt line is not yet credited.",
        field,
        "credit-at-most-charged",
        args: ErrorArgs.Of(("notCredited", OrderRules.Number(notCredited)), ("requested", OrderRules.Number(requested))));

    /// <summary>A charge line of a document, before the share is known: standard-item and zero-amount requests still flow through <see cref="StockPostings.Revalue"/> to record the movement-date late-cost rule (#528).</summary>
    private sealed record ChargeItem(PurchaseReceiptState Receipt, PurchaseReceiptLineState Line, decimal Amount, RevalueRequest? Request, int? Rule);

    /// <summary>
    /// A document's landed-cost charge lines (MF123, MF137), signed by <paramref name="sign"/>: the receipt must stand
    /// (review M3; errors on <paramref name="field"/>), and with <paramref name="checkCredit"/> the charges of a line may
    /// not go below 0. Each becomes a <c>landed-cost</c> revalue request of the receipt's stock line (standard items
    /// short-circuit inside <see cref="StockPostings.Revalue"/> without moving stock while still recording the
    /// movement-date rule, #528), following the rule of the charge record of <paramref name="compensates"/> when
    /// it compensates one (erratum E36). <see cref="Build"/> moves them with the document's matched takes.
    /// </summary>
    private static (IReadOnlyList<ChargeItem> Items, IReadOnlyList<TypedError> Errors) Charges(
        Guid vendorId, IReadOnlyList<PostedPurchaseLine> lines, decimal sign, string field, IReadContext reads, string? compensates = null, bool checkCredit = false)
    {
        var company = reads.Context.Company;
        var party = PurchaseStreams.Party(vendorId);
        var items = new List<ChargeItem>();
        var errors = new List<TypedError>();
        var left = new Dictionary<(string Receipt, int Line), decimal>();
        foreach (var line in lines.Where(l => l.Receipt is { IsCharge: true }))
        {
            var match = line.Receipt!;
            var receipt = OrderRules.Receipt(company, match.ReceiptNo, reads) ?? throw new InvalidOperationException($"Receipt {match.ReceiptNo} was charged, so it exists.");
            if (receipt.ReversedOn is not null)
            {
                errors.Add(Reversed(receipt.No, field));
                continue;
            }

            var receiptLine = receipt.Line(match.LineNo) ?? throw new InvalidOperationException($"Receipt {match.ReceiptNo} line {match.LineNo} was charged, so it exists.");
            var amount = sign * match.Difference;
            var key = (receipt.No, receiptLine.Line.LineNo);
            var rest = left.TryGetValue(key, out var known) ? known : receiptLine.Charged;
            if (checkCredit && rest + amount < 0m)
            {
                errors.Add(ChargeOverCredited(rest, -amount, field));
                continue;
            }

            left[key] = rest + amount;
            // A compensated record without a rule followed rule 1 (no rule record when it posted).
            var rule = compensates is not null && receiptLine.Charges?.LastOrDefault(c => c.DocumentNo == compensates) is { } original ? original.Rule ?? 1 : (int?)null;
            var stock = receiptLine.Line;
            var request = new RevalueRequest(
                stock.ItemNo,
                stock.LocationCode,
                amount,
                stock.Quantity,
                new StockLineRef(stock.ItemNo, stock.LocationCode, stock.StockVersion, stock.StockLine),
                match.PriceDifferenceAccount,
                line.Dimensions,
                party,
                LandedCost: true,
                Rule: rule);
            items.Add(new ChargeItem(receipt, receiptLine, amount, request, rule));
        }

        return (items, errors);
    }

    /// <summary>A document's charges alone (no matched takes): <see cref="Build"/> with none.</summary>
    private static Contribution ChargesOnly(string documentNo, DateOnly date, Guid vendorId, decimal sign, IReadOnlyList<ChargeItem> charges, string commandName, IReadContext reads) =>
        charges.Count == 0
            ? Contribution.None
            : Build(documentNo, date, vendorId, [], [], sign, (_, _) => throw new InvalidOperationException("A document without takes records none."), commandName, reads, charges);

    /// <summary>Two contributions as one; any error refuses both.</summary>
    private static Contribution Both(Contribution first, Contribution second) =>
        first.Errors.Count > 0 || second.Errors.Count > 0
            ? new Contribution([], [], [.. first.Errors, .. second.Errors])
            : new Contribution([.. first.Events, .. second.Events], [.. first.JournalEntries, .. second.JournalEntries], []);

    /// <summary>
    /// A vendor credit memo line crediting a return line (S3): the return must stand, be the vendor's and in the credit
    /// memo's currency; the quantity at most what is not credited (the lines of one memo add up). It clears the take of the
    /// line's not-credited (quantity, value); the last take exactly the rest.
    /// </summary>
    private static ReceiptMatch? MatchReturn(
        CompanyId company,
        ReceiptMatchRequest request,
        ReceiptMatchLine line,
        int decimals,
        Dictionary<(string Return, int Line), (decimal Quantity, decimal Value)> notCredited,
        IReadContext reads,
        List<TypedError> errors)
    {
        var returnField = OrderRules.At(line.Index, "returnShipmentNo");
        var shipment = PurchaseReturnHandlers.Return(company, line.ReturnShipmentNo, reads);
        if (shipment is null)
        {
            errors.Add(PurchaseReturnHandlers.NotFound(line.ReturnShipmentNo, returnField));
            return null;
        }

        if (shipment.ReversedOn is not null)
        {
            errors.Add(new TypedError(OrderErrors.ReturnShipmentReversed, $"Return {shipment.No} is reversed.", returnField, "return-not-reversed", args: ErrorArgs.Of(("return", shipment.No))));
            return null;
        }

        if (shipment.VendorId != request.VendorId)
        {
            errors.Add(new TypedError(
                OrderErrors.ReturnVendorMismatch,
                $"Return {shipment.No} is to another vendor.",
                returnField,
                "return-same-vendor",
                args: ErrorArgs.Of(("vendor", shipment.VendorId.ToString("D")))));
            return null;
        }

        var returnLine = shipment.Line(line.ReturnLineNo);
        if (returnLine is null)
        {
            errors.Add(new TypedError(
                OrderErrors.ReturnShipmentLineNotFound,
                $"Return {shipment.No} has no line {line.ReturnLineNo}.",
                OrderRules.At(line.Index, "returnLineNo"),
                "return-line-exists",
                args: ErrorArgs.Of(("return", shipment.No), ("line", OrderRules.Number(line.ReturnLineNo)))));
            return null;
        }

        if (!string.Equals(returnLine.Line.Currency, request.Currency, StringComparison.Ordinal))
        {
            errors.Add(new TypedError(
                OrderErrors.ReceiptCurrencyMismatch,
                $"Return {shipment.No} is of goods bought in {returnLine.Line.Currency}; credit it in {returnLine.Line.Currency}.",
                returnField,
                "receipt-same-currency",
                args: ErrorArgs.Of(("currency", returnLine.Line.Currency))));
            return null;
        }

        var key = (shipment.No, returnLine.Line.LineNo);
        var (q, v) = notCredited.TryGetValue(key, out var left) ? left : (returnLine.NotCreditedQuantity, returnLine.NotCreditedValue);
        if (line.Quantity > q)
        {
            errors.Add(new TypedError(
                OrderErrors.ReturnOverCredited,
                $"Only {OrderRules.Number(q)} of this return line is not yet credited.",
                OrderRules.At(line.Index, "quantity"),
                "credit-at-most-returned",
                args: ErrorArgs.Of(("notCredited", OrderRules.Number(q)), ("requested", OrderRules.Number(line.Quantity)))));
            return null;
        }

        var setup = OrderRules.Setup(company, returnLine.Line.ProductGroup, reads);
        if (setup is null)
        {
            errors.Add(OrderRules.SetupMissing(returnLine.Line.ProductGroup, returnField));
            return null;
        }

        var cleared = Take(line.Quantity, q, v, decimals);
        notCredited[key] = (q - line.Quantity, v - cleared);
        return new ReceiptMatch(
            line.Index, returnLine.Line.ProductGroup, returnLine.Line.GrniAccount, DifferenceAccount(company, returnLine.Line.ItemNo, returnLine.Line.ProductGroup, setup, reads), cleared, returnLine.Line.GrniDimensions);
    }

    /// <summary>
    /// Where a matched document's price difference goes: a standard item's purchase price variance account (its stock never
    /// takes the difference, docs/specs/manufacturing.md MF42), else the order posting setup's price-difference account.
    /// </summary>
    private static string DifferenceAccount(CompanyId company, string itemNo, string productGroup, OrderPostingSetupState setup, IReadContext reads) =>
        IsStandard(company, itemNo, reads)
            && reads.Use<InventoryPostingSetupState, string?>(InventoryStreams.PostingSetup(company, productGroup), s => s?.PurchasePriceVarianceAccount) is { } ppv
            ? ppv
            : setup.PriceDifferenceAccount;

    /// <summary>Whether the item is valued at standard cost (a value read).</summary>
    private static bool IsStandard(CompanyId company, string itemNo, IReadContext reads) =>
        reads.Use<ItemState, bool>(InventoryStreams.Item(company, itemNo), i => i is { CostingMethod: CostingMethod.Standard });

    /// <summary>The refusal of a reversed receipt.</summary>
    public static TypedError Reversed(string receiptNo, string field) => new(
        OrderErrors.ReceiptReversed,
        $"Receipt {receiptNo} is reversed.",
        field,
        "receipt-not-reversed",
        args: ErrorArgs.Of(("receipt", receiptNo)));

    /// <summary>The refusal of a take above what is not yet invoiced.</summary>
    public static TypedError OverInvoiced(decimal notInvoiced, decimal requested, string field, params (string Name, string? Value)[] more) => new(
        OrderErrors.ReceiptOverInvoiced,
        $"Only {OrderRules.Number(notInvoiced)} of this receipt line is not yet invoiced.",
        field,
        "invoice-at-most-received",
        args: ErrorArgs.Of([.. more, ("notInvoiced", OrderRules.Number(notInvoiced)), ("requested", OrderRules.Number(requested))]));

    /// <summary>
    /// One take of a document on a receipt line, before the share is known; <paramref name="Limit"/> is the signed share a
    /// credit memo may at most move (minus the invoice's share), null for an invoice.
    /// </summary>
    private sealed record MatchedTake(
        PurchaseReceiptState Receipt,
        PurchaseReceiptLineState Line,
        decimal Quantity,
        decimal Cleared,
        decimal Amount,
        Dimensions LineDimensions,
        string PriceDifferenceAccount,
        decimal? Limit = null,
        decimal ReturnedQuantity = 0m,
        decimal ReturnedValue = 0m,
        int? Rule = null,
        decimal ReturnedCleared = 0m);

    /// <summary>
    /// What a matched document adds: per receipt one event (<paramref name="receiptEvent"/>), the revalue movements of the
    /// shares (difference times <paramref name="shareSign"/>) and their entries per movement date, plus any GRNI correction
    /// against the price-difference account. The document's landed-cost charges (<paramref name="charges"/>) move in the
    /// same revalue call, so one stream gets one movement per document (review M1), and each is recorded as
    /// <c>purchase.receipt-charged</c> with the rule it followed.
    /// </summary>
    private static Contribution Build(
        string documentNo,
        DateOnly date,
        Guid vendorId,
        IReadOnlyList<MatchedTake> takes,
        IReadOnlyList<decimal> postedCleared,
        decimal shareSign,
        Func<PurchaseReceiptState, IReadOnlyList<ReceiptInvoicedLine>, Event> receiptEvent,
        string commandName,
        IReadContext reads,
        IReadOnlyList<ChargeItem>? charges = null)
    {
        charges ??= [];
        var company = reads.Context.Company;
        var accounting = OrderRules.AccountingCurrency(reads) ?? throw new InvalidOperationException("The company of a posted document exists.");
        var party = PurchaseStreams.Party(vendorId);
        var requests = takes.Select(t => new RevalueRequest(
            t.Line.Line.ItemNo,
            t.Line.Line.LocationCode,
            shareSign * (t.Amount - t.Cleared),
            t.Quantity,
            new StockLineRef(t.Line.Line.ItemNo, t.Line.Line.LocationCode, t.Line.Line.StockVersion, t.Line.Line.StockLine),
            t.PriceDifferenceAccount,
            t.LineDimensions,
            party,
            t.Limit,
            Rule: t.Rule)).ToArray();
        var errors = new List<TypedError>();
        var (result, shares) = StockPostings.Revalue(
            documentNo,
            date,
            [.. requests.Where((_, i) => takes[i].Line.Line.Kind == PurchaseOrderLineKind.Item), .. charges.Select(c => c.Request).OfType<RevalueRequest>()],
            commandName,
            reads,
            errors);
        if (errors.Count > 0)
        {
            return new Contribution([], [], errors);
        }

        // The rule each request followed on its movement date (review minor 3): recorded, so a compensation repeats it.
        var moved = new Dictionary<RevalueRequest, PostedStockLine?>(ReferenceEqualityComparer.Instance);
        var followed = new Dictionary<RevalueRequest, int?>(ReferenceEqualityComparer.Instance);
        foreach (var (request, line, rule) in shares)
        {
            moved[request] = line;
            followed[request] = rule;
        }

        var events = new List<EmittedEvent>();
        var today = StockPostings.LateCostRule(date, reads);
        var lines = takes.Select((t, i) =>
        {
            var share = moved.GetValueOrDefault(requests[i]);
            return (Take: t, Share: share, Line: new ReceiptInvoicedLine(
                t.Line.Line.LineNo,
                t.Line.Line.OrderLineNo,
                t.Line.Line.ItemNo,
                t.Line.Line.LocationCode,
                t.Quantity,
                t.Cleared,
                t.Amount,
                t.Amount - t.Cleared,
                share?.Value ?? 0m,
                share?.OnHand ?? 0m,
                t.ReturnedQuantity,
                t.ReturnedValue,
                share?.Rule ?? followed.GetValueOrDefault(requests[i]) ?? t.Rule ?? today,
                t.ReturnedCleared));
        }).ToArray();
        foreach (var group in lines.GroupBy(l => l.Take.Receipt.No, StringComparer.Ordinal))
        {
            var receipt = group.First().Take.Receipt;
            // A take of nothing (a credit memo whose line's invoiced units were all returned and credited, or its reversal)
            // only corrects GRNI; the receipt records it when it leaves returned units out (review MJ1).
            ReceiptInvoicedLine[] recorded = [.. group.Select(l => l.Line).Where(l => l.Quantity != 0m || l.ReturnedQuantity != 0m)];
            if (recorded.Length > 0)
            {
                events.Add(new EmittedEvent(OrderStreams.PurchaseReceipt(company, receipt.No), receiptEvent(receipt, recorded)));
            }
        }

        foreach (var charge in charges)
        {
            var share = charge.Request is null ? null : moved.GetValueOrDefault(charge.Request);
            events.Add(new EmittedEvent(
                OrderStreams.PurchaseReceipt(company, charge.Receipt.No),
                new PurchaseReceiptCharged(charge.Receipt.No, charge.Receipt.OrderNo, documentNo, date, charge.Line.Line.LineNo, charge.Amount, share?.Rule ?? (charge.Request is null ? null : followed.GetValueOrDefault(charge.Request)) ?? charge.Rule ?? today)));
        }

        events.AddRange(result.Events);

        // GRNI corrections: Purchasing posted the C it had; the receipt's take now may differ (a credit memo reversal after
        // other takes). The correction moves between GRNI and the price-difference account on the document's date.
        var entries = new List<JournalEntry>();
        var corrections = new List<JournalLine>();
        for (var i = 0; i < takes.Count; i++)
        {
            var delta = takes[i].Cleared - postedCleared[i];
            if (delta == 0m)
            {
                continue;
            }

            var sign = shareSign;
            corrections.Add(new JournalLine(takes[i].Line.Line.GrniAccount, new Money(sign * delta, accounting), takes[i].Line.Line.GrniDimensions, Description: $"{documentNo} {PostingSetup.AccountName(company, takes[i].Line.Line.GrniAccount, reads)}", Party: party));
            corrections.Add(new JournalLine(takes[i].PriceDifferenceAccount, new Money(-sign * delta, accounting), takes[i].LineDimensions, Description: $"{documentNo} {PostingSetup.AccountName(company, takes[i].PriceDifferenceAccount, reads)}", Party: party));
        }

        if (corrections.Count > 0)
        {
            entries.Add(new JournalEntry(date, corrections, documentNo));
        }

        // The shares (takes' and charges'): stock on hand against the price-difference account, one entry per movement date.
        foreach (var group in shares.Where(s => s.Line is { Value: not 0m }).GroupBy(s => s.Line!.Date))
        {
            var journal = new List<JournalLine>();
            foreach (var (request, share, _) in group)
            {
                journal.Add(share!.InventoryLine(documentNo, accounting));
                journal.Add(new JournalLine(
                    request.OffsetAccount,
                    new Money(-share.Value, accounting),
                    request.OffsetDimensions,
                    Description: $"{documentNo} {PostingSetup.AccountName(company, request.OffsetAccount, reads)}",
                    Party: request.Party));
            }

            entries.Add(new JournalEntry(group.Key, journal, documentNo));
        }

        return new Contribution(events, entries, []);
    }

    /// <summary>The take of a matched invoice line as Purchasing posted it.</summary>
    private static MatchedTake? Posted(CompanyId company, PostedPurchaseLine line, IReadContext reads)
    {
        if (line.Receipt is not { IsReturn: false, IsCharge: false } match)
        {
            return null;
        }

        var receipt = OrderRules.Receipt(company, match.ReceiptNo, reads) ?? throw new InvalidOperationException($"Receipt {match.ReceiptNo} was matched, so it exists.");
        var receiptLine = receipt.Line(match.LineNo) ?? throw new InvalidOperationException($"Receipt {match.ReceiptNo} line {match.LineNo} was matched, so it exists.");
        return new MatchedTake(receipt, receiptLine, match.Quantity, match.Cleared, match.Cleared + match.Difference, line.Dimensions, match.PriceDifferenceAccount);
    }

    /// <summary>A matched invoice: the takes, and the share of each difference still on hand moves to stock.</summary>
    /// <summary>
    /// The vendor's standalone credit memo with lines crediting return lines (S3): the credits recorded in each return's
    /// stream. Purchasing posted GRNI and the price difference; no stock moves.
    /// </summary>
    internal sealed class StandaloneCreditMemoContributor : IContributor<PostStandalonePurchaseCreditMemo>
    {
        public Contribution Contribute(PostStandalonePurchaseCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>().FirstOrDefault() is not { } memo)
            {
                return Contribution.None;
            }

            var (charges, errors) = Charges(memo.VendorId, memo.Lines, -1m, "lines", reads);
            if (errors.Count > 0)
            {
                return new Contribution([], [], errors);
            }

            return Both(ReturnCredits.Credit(memo, reads), ChargesOnly(memo.No, memo.PostingDate, memo.VendorId, -1m, charges, OrderRules.Name<PostStandalonePurchaseCreditMemo>(), reads));
        }
    }

    internal sealed class InvoiceContributor : IContributor<PostPurchaseInvoice>
    {
        public Contribution Contribute(PostPurchaseInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>().FirstOrDefault() is not { } invoice
                || !invoice.Lines.Any(l => l.Receipt is not null))
            {
                return Contribution.None;
            }

            var company = reads.Context.Company;
            var (charges, errors) = Charges(invoice.VendorId, invoice.Lines, 1m, "lines", reads);
            if (errors.Count > 0)
            {
                return new Contribution([], [], errors);
            }

            var takes = invoice.Lines.Select(l => Posted(company, l, reads)).OfType<MatchedTake>().ToArray();
            return Build(
                invoice.No,
                invoice.PostingDate,
                invoice.VendorId,
                takes,
                [.. takes.Select(t => t.Cleared)],
                1m,
                (receipt, lines) => new PurchaseReceiptInvoiced(receipt.No, receipt.OrderNo, invoice.No, invoice.PostingDate, lines),
                OrderRules.Name<PostPurchaseInvoice>(),
                reads,
                charges);
        }
    }

    /// <summary>
    /// A credit memo of a matched invoice: each take goes back to its receipt line, and the share of the difference still
    /// on hand leaves stock again.
    /// </summary>
    internal sealed class CreditMemoContributor : IContributor<PostPurchaseCreditMemo>
    {
        public Contribution Contribute(PostPurchaseCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>().FirstOrDefault() is not { InvoiceNo: { } invoiceNo } memo
                || !memo.Lines.Any(l => l.Receipt is not null))
            {
                return Contribution.None;
            }

            var (charges, chargeErrors) = Charges(memo.VendorId, memo.Lines, -1m, "invoiceNo", reads, compensates: invoiceNo, checkCredit: true);
            if (chargeErrors.Count > 0)
            {
                return new Contribution([], [], chargeErrors);
            }

            // Review B3 and M1: each memo line gives back the take its receipt line recorded for the invoice (the k-th take
            // of that invoice on the line for the k-th memo line naming it): the C the receipt holds now, which a credit memo
            // reversal may have corrected, and at most the share that take moved into stock, with its sign. Purchasing
            // reversed the C on the invoice line; the difference is corrected between GRNI and the price difference.
            var company = reads.Context.Company;

            // Goods of the invoice returned to the vendor are credited by the vendor's credit memo for the return; while
            // such a return is not credited, the invoice is not credited again (O3; review m1: credited returns do not count).
            foreach (var take in memo.Lines.Select(l => Posted(company, l, reads)).OfType<MatchedTake>().Where(t => t.Line.ReturnedInvoicedQuantity > 0m))
            {
                var open = (take.Receipt.Returns ?? [])
                    .Select(no => PurchaseReturnHandlers.Return(company, no, reads))
                    .Where(r => r is { ReversedOn: null }
                        && r.Lines.Any(l => l.Line.ReceiptNo == take.Receipt.No && l.Line.ReceiptLineNo == take.Line.Line.LineNo && l.NotCreditedQuantity > 0m))
                    .Select(r => r!.No)
                    .ToArray();
                if (open.Length > 0)
                {
                    var returns = string.Join(", ", open);
                    return new Contribution([], [], [new TypedError(
                        OrderErrors.ReceiptReturned,
                        $"Receipt {take.Receipt.No} has invoiced goods returned by {returns} that the vendor has not credited yet.",
                        "invoiceNo",
                        "invoice-not-credited-while-returned",
                        new SuggestedCommand(ContractNameAttribute.Of(typeof(PostStandalonePurchaseCreditMemo))!, $"Enter the vendor's credit memo for {returns} first, or reverse the return."),
                        ErrorArgs.Of(("receipt", take.Receipt.No), ("returns", returns)))]);
                }
            }

            // Review MJ1 (as m6 on the sales side): the returned, invoiced units of a line were credited by the vendor's credit
            // memo for the return, so the invoice's take goes back to GRNI less them. Returns are counted against the other
            // invoices' takes first; what is left of them comes off this invoice's takes, in memo-line order, the last exact.
            var decimals = OrderRules.AccountingCurrency(reads)?.Decimals ?? 2;
            var seen = new Dictionary<(string Receipt, int Line), int>();
            var excluded = new Dictionary<(string Receipt, int Line), (decimal Quantity, decimal Cleared, decimal Amount)>();
            var takes = new List<MatchedTake>();
            var posted = new List<decimal>();
            foreach (var line in memo.Lines)
            {
                if (Posted(company, line, reads) is not { } take)
                {
                    continue;
                }

                var key = (take.Receipt.No, take.Line.Line.LineNo);
                var k = seen.GetValueOrDefault(key);
                seen[key] = k + 1;
                var recorded = take.Line.Takes.Where(t => t.InvoiceNo == invoiceNo).ElementAtOrDefault(k);
                // A take a memo's reversal recorded leaves returned units out (#593) and keeps their C (#605): the memo
                // treats it as whole, and below leaves out only what is still returned and invoiced now. A take recorded
                // before #605 has no C of its left-out units, so it keeps the #593 rule: the kept units at their C, the
                // same returned units left out again.
                var given = recorded is null ? take
                    : StoredBefore605(recorded)
                        ? take with { Quantity = take.Quantity - recorded.ReturnedQuantity, Cleared = recorded.Cleared, Limit = -recorded.Share, Rule = recorded.Rule ?? 1, ReturnedQuantity = recorded.ReturnedQuantity, ReturnedValue = recorded.ReturnedValue }
                        : take with { Quantity = recorded.Quantity + recorded.ReturnedQuantity, Cleared = recorded.Cleared + recorded.ReturnedCleared, Limit = -recorded.Share, Rule = recorded.Rule ?? 1 };

                if (!excluded.TryGetValue(key, out var left))
                {
                    left = Excluded(take.Line, invoiceNo, decimals);
                }

                if (left.Quantity > 0m)
                {
                    var q = Math.Min(left.Quantity, given.Quantity);
                    var c = q >= left.Quantity ? left.Cleared : Take(q, left.Quantity, left.Cleared, decimals);
                    var a = q >= left.Quantity ? left.Amount : Take(q, left.Quantity, left.Amount, decimals);
                    // The memo still credits the invoice's whole A: what the vendor credited twice (with the return's credit
                    // memo and again here) stays as the price difference, D = A − C.
                    given = given with { Quantity = given.Quantity - q, Cleared = given.Cleared - c, ReturnedQuantity = given.ReturnedQuantity + q, ReturnedValue = given.ReturnedValue + a, ReturnedCleared = given.ReturnedCleared + c };
                    left = (left.Quantity - q, left.Cleared - c, left.Amount - a);
                }

                excluded[key] = left;
                takes.Add(given);
                posted.Add(take.Cleared);
            }

            return Build(
                memo.No,
                memo.PostingDate,
                memo.VendorId,
                takes,
                posted,
                -1m,
                (receipt, lines) => new PurchaseReceiptInvoiceCredited(receipt.No, receipt.OrderNo, invoiceNo, memo.No, memo.PostingDate, lines),
                OrderRules.Name<PostPurchaseCreditMemo>(),
                reads,
                charges);
        }
    }

    /// <summary>
    /// What a credit memo of <paramref name="invoiceNo"/> leaves out of the line's takes (review MJ1): the returned, invoiced
    /// quantity beyond what the other invoices hold, its GRNI value (C) of this invoice's takes and its invoiced cost (A).
    /// </summary>
    private static (decimal Quantity, decimal Cleared, decimal Amount) Excluded(PurchaseReceiptLineState line, string invoiceNo, int decimals)
    {
        if (line.ReturnedInvoicedQuantity <= 0m)
        {
            return (0m, 0m, 0m);
        }

        // A take a memo's reversal recorded leaves returned units out (#593) and keeps their C (#605): it counts whole, and
        // what is left out comes from the returned, invoiced quantity now, so a return reversed since leaves nothing out.
        // A take recorded before #605 has no C of its left-out units: it keeps the #593 rule, its kept units only, and its
        // left-out units count as already excluded.
        var own = line.Takes.Where(t => t.InvoiceNo == invoiceNo).ToArray();
        var ownQuantity = own.Sum(t => t.Quantity + (StoredBefore605(t) ? 0m : t.ReturnedQuantity));
        var ownOut = own.Where(StoredBefore605).Sum(t => t.ReturnedQuantity);
        var others = line.Takes.Where(t => t.InvoiceNo != invoiceNo).Sum(t => t.Quantity + t.ReturnedQuantity);
        var quantity = Math.Clamp(line.ReturnedInvoicedQuantity - others - ownOut, 0m, ownQuantity);
        return (
            quantity,
            Take(quantity, ownQuantity, own.Sum(t => t.Cleared + t.ReturnedCleared), decimals),
            Take(quantity, line.ReturnedInvoicedQuantity, line.ReturnedInvoicedValue, decimals));
    }

    /// <summary>
    /// Whether a take a credit memo's reversal recorded before #605: it leaves returned units out but carries no C for them
    /// (<see cref="ReceiptTake.ReturnedCleared"/> 0 while its kept units have C), so a later memo keeps the #593 rule for it.
    /// </summary>
    private static bool StoredBefore605(ReceiptTake take) => take is { ReturnedQuantity: > 0m, ReturnedCleared: 0m } && take.Cleared != 0m;

    /// <summary>
    /// The reversal of a matched invoice's credit memo (OR75): the lines are matched again on the reversal's date, as
    /// takes of the original invoice; refused when the receipt was reversed or the quantity was invoiced again.
    /// </summary>
    internal sealed class CreditMemoReversalContributor : IContributor<ReversePurchaseCreditMemo>
    {
        public Contribution Contribute(ReversePurchaseCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseCreditMemoReversed>().FirstOrDefault() is not { } reversed
                || !reversed.Lines.Any(l => l.Receipt is not null))
            {
                return Contribution.None;
            }

            var company = reads.Context.Company;
            var (charges, chargeErrors) = Charges(reversed.VendorId, reversed.Lines, 1m, "creditMemoNo", reads, compensates: reversed.No);
            if (chargeErrors.Count > 0)
            {
                return new Contribution([], [], chargeErrors);
            }

            var invoiceNo = reads.Get<PurchaseCreditMemoState>(PurchaseStreams.CreditMemo(company, reversed.No))?.CreditMemo.InvoiceNo;
            if (invoiceNo is null)
            {
                return Both(ReturnCredits.Reverse(reversed, reads), ChargesOnly(reversed.No, reversed.PostingDate, reversed.VendorId, 1m, charges, OrderRules.Name<ReversePurchaseCreditMemo>(), reads));
            }

            var decimals = OrderRules.AccountingCurrency(reads)?.Decimals ?? 2;
            var errors = new List<TypedError>();
            var takes = new List<MatchedTake>();
            var posted = new List<decimal>();
            var remaining = new Dictionary<(string Receipt, int Line), (decimal Quantity, decimal Value)>();
            var seen = new Dictionary<(string Receipt, int Line), int>();
            foreach (var line in reversed.Lines)
            {
                if (Posted(company, line, reads) is not { } matched)
                {
                    continue;
                }

                // What the memo gave back to this line (review MJ1), the k-th record for the k-th memo line naming it; a
                // receipt row stored before O3 and never rebuilt has no record, and O2 gave back each line whole.
                var recordKey = (matched.Receipt.No, matched.Line.Line.LineNo);
                var k = seen.GetValueOrDefault(recordKey);
                seen[recordKey] = k + 1;
                var back = (matched.Receipt.CreditBacks ?? []).Where(b => b.CreditMemoNo == reversed.No && b.LineNo == matched.Line.Line.LineNo).ElementAtOrDefault(k);
                // A give-back that left returned units out moves back into stock at most what it moved out (its share).
                var take = back is null ? matched
                    : matched with
                    {
                        Quantity = back.Quantity,
                        Amount = back.Amount,
                        Limit = back.ReturnedQuantity > 0m ? -back.Share : null,
                        ReturnedQuantity = back.ReturnedQuantity,
                        ReturnedValue = back.ReturnedValue,
                        ReturnedCleared = back.ReturnedCleared,
                        Rule = back.Rule ?? 1,
                    };
                if (take.Receipt.ReversedOn is not null)
                {
                    errors.Add(Reversed(take.Receipt.No, "creditMemoNo"));
                    continue;
                }

                var key = (take.Receipt.No, take.Line.Line.LineNo);
                var (q, v) = remaining.TryGetValue(key, out var left) ? left : (take.Line.NotInvoicedQuantity, take.Line.NotInvoicedValue);
                if (take.Quantity > q)
                {
                    errors.Add(OverInvoiced(q, take.Quantity, "creditMemoNo", ("receipt", take.Receipt.No), ("line", OrderRules.Number(take.Line.Line.LineNo))));
                    continue;
                }

                var cleared = Take(take.Quantity, q, v, decimals);
                remaining[key] = (q - take.Quantity, v - cleared);
                takes.Add(take with { Cleared = cleared });
                posted.Add(take.Cleared);
            }

            if (errors.Count > 0)
            {
                return new Contribution([], [], errors);
            }

            return Build(
                reversed.No,
                reversed.PostingDate,
                reversed.VendorId,
                takes,
                posted,
                1m,
                (receipt, lines) => new PurchaseReceiptInvoiced(receipt.No, receipt.OrderNo, invoiceNo, reversed.PostingDate, lines),
                OrderRules.Name<ReversePurchaseCreditMemo>(),
                reads,
                charges);
        }
    }
}
