using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// Sales invoices matched to shipments (docs/specs/orders.md, "Invoicing from shipments (O2)"): the
/// <see cref="SalesSlots.ShipmentMatch"/> provider that checks each matched line and gives its shipment's date, and the
/// contributors of the invoice, its credit memo and the credit memo's reversal that record the take on the shipment and
/// move it between shipped not invoiced and the cost of goods sold. Sales posts the revenue as on any line. Pure.
/// </summary>
internal static class ShipmentMatching
{
    /// <summary>Answers <see cref="SalesSlots.ShipmentMatch"/>: checks every matched line; the lines of one invoice add up.</summary>
    internal sealed class Provider : IChainedProvider<ShipmentMatchRequest, ShipmentMatchAnswer?>
    {
        public ShipmentMatchAnswer? Provide(ShipmentMatchRequest request, ShipmentMatchAnswer? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;

            // Chained: another provider's refusals stay.
            var errors = new List<TypedError>(previous?.Errors ?? []);
            var matches = new List<ShipmentMatch>();
            var remaining = new Dictionary<(string Shipment, int Line), decimal>();
            foreach (var line in request.Lines)
            {
                var shipmentField = OrderRules.At(line.Index, "shipmentNo");
                var shipment = ShipmentHandlers.Shipment(company, line.ShipmentNo, reads);
                if (shipment is null)
                {
                    errors.Add(new TypedError(
                        OrderErrors.ShipmentNotFound,
                        $"There is no shipment {line.ShipmentNo}.",
                        shipmentField,
                        "shipment-exists",
                        args: ErrorArgs.Of(("shipment", line.ShipmentNo))));
                    continue;
                }

                if (shipment.ReversedOn is not null)
                {
                    errors.Add(Reversed(shipment.No, shipmentField));
                    continue;
                }

                if (shipment.CustomerId != request.CustomerId)
                {
                    errors.Add(new TypedError(
                        OrderErrors.ShipmentCustomerMismatch,
                        $"Shipment {shipment.No} is to another customer.",
                        shipmentField,
                        "shipment-same-customer",
                        args: ErrorArgs.Of(("customer", shipment.CustomerId.ToString("D")))));
                    continue;
                }

                if (!string.Equals(shipment.Currency, request.Currency, StringComparison.Ordinal))
                {
                    errors.Add(new TypedError(
                        OrderErrors.ShipmentCurrencyMismatch,
                        $"Shipment {shipment.No} is in {shipment.Currency}; invoice it in {shipment.Currency}.",
                        shipmentField,
                        "shipment-same-currency",
                        args: ErrorArgs.Of(("currency", shipment.Currency))));
                    continue;
                }

                var shipmentLine = shipment.Line(line.ShipmentLineNo);
                if (shipmentLine is null)
                {
                    errors.Add(new TypedError(
                        OrderErrors.ShipmentLineNotFound,
                        $"Shipment {shipment.No} has no line {line.ShipmentLineNo}.",
                        OrderRules.At(line.Index, "shipmentLineNo"),
                        "shipment-line-exists",
                        args: ErrorArgs.Of(("shipment", shipment.No), ("line", OrderRules.Number(line.ShipmentLineNo)))));
                    continue;
                }

                if (!string.Equals(shipmentLine.Line.ProductGroup, line.ProductGroup, StringComparison.Ordinal))
                {
                    errors.Add(new TypedError(
                        OrderErrors.ShipmentProductGroupMismatch,
                        $"The shipped item is in product posting group {shipmentLine.Line.ProductGroup}; invoice it in that group.",
                        OrderRules.At(line.Index, "productGroup"),
                        "shipment-same-product-group",
                        args: ErrorArgs.Of(("productGroup", shipmentLine.Line.ProductGroup))));
                    continue;
                }

                var key = (shipment.No, shipmentLine.Line.LineNo);
                var q = remaining.TryGetValue(key, out var left) ? left : shipmentLine.NotInvoicedQuantity;
                if (line.Quantity > q)
                {
                    errors.Add(OverInvoiced(q, line.Quantity, OrderRules.At(line.Index, "quantity")));
                    continue;
                }

                if (OrderRules.Setup(company, shipmentLine.Line.ProductGroup, reads) is null)
                {
                    errors.Add(OrderRules.SetupMissing(shipmentLine.Line.ProductGroup, shipmentField));
                    continue;
                }

                remaining[key] = q - line.Quantity;
                matches.Add(new ShipmentMatch(line.Index, shipment.PostingDate));
            }

            return errors.Count > 0 ? new ShipmentMatchAnswer([], errors) : new ShipmentMatchAnswer(matches, []);
        }
    }

    /// <summary>The refusal of a reversed shipment.</summary>
    public static TypedError Reversed(string shipmentNo, string field) => new(
        OrderErrors.ShipmentReversed,
        $"Shipment {shipmentNo} is reversed.",
        field,
        "shipment-not-reversed",
        args: ErrorArgs.Of(("shipment", shipmentNo)));

    /// <summary>The refusal of a take above what is not yet invoiced.</summary>
    public static TypedError OverInvoiced(decimal notInvoiced, decimal requested, string field, params (string Name, string? Value)[] more) => new(
        OrderErrors.ShipmentOverInvoiced,
        $"Only {OrderRules.Number(notInvoiced)} of this shipment line is not yet invoiced.",
        field,
        "invoice-at-most-shipped",
        args: ErrorArgs.Of([.. more, ("notInvoiced", OrderRules.Number(notInvoiced)), ("requested", OrderRules.Number(requested))]));

    /// <summary>One take of a document on a shipment line: quantity, the SNI value moved, the COGS account and dimensions.</summary>
    private sealed record Take(SalesShipmentState Shipment, SalesShipmentLineState Line, decimal Quantity, decimal Value, string CogsAccount, Dimensions CogsDimensions);

    /// <summary>
    /// What a matched document adds: per shipment one event (<paramref name="shipmentEvent"/>), and one entry under the
    /// document's number and date that moves each take between SNI (the shipment line's dimensions) and COGS (the take's),
    /// with the customer as party: COGS debit and SNI credit for <paramref name="sign"/> 1, the other way round for −1.
    /// </summary>
    private static Contribution Build(
        string documentNo,
        DateOnly date,
        Guid customerId,
        IReadOnlyList<Take> takes,
        decimal sign,
        Func<SalesShipmentState, IReadOnlyList<ShipmentInvoicedLine>, Event> shipmentEvent,
        IReadContext reads,
        bool aggregate = false,
        IEnumerable<EmittedEvent>? more = null)
    {
        var extra = more?.ToArray() ?? [];
        if (takes.Count == 0)
        {
            return extra.Length == 0 ? Contribution.None : new Contribution(extra, [], []);
        }

        var company = reads.Context.Company;
        var accounting = OrderRules.AccountingCurrency(reads) ?? throw new InvalidOperationException("The company of a posted document exists.");
        var party = SalesStreams.Party(customerId);
        var events = new List<EmittedEvent>();
        foreach (var group in takes.GroupBy(t => t.Shipment.No, StringComparer.Ordinal))
        {
            var shipment = group.First().Shipment;
            // A credit gives back one line per shipment line and COGS account and dimensions of the takes it gives back
            // (review m-c): what the invoice holds of it (q, v) or its partial take.
            IEnumerable<ShipmentInvoicedLine> lines = aggregate
                ? group.GroupBy(t => (t.Line.Line.LineNo, t.CogsAccount, t.CogsDimensions)).Select(g => new ShipmentInvoicedLine(g.Key.LineNo, g.First().Line.Line.OrderLineNo, g.Sum(t => t.Quantity), g.Sum(t => t.Value), g.Key.CogsAccount, g.Key.CogsDimensions))
                : group.Select(t => new ShipmentInvoicedLine(t.Line.Line.LineNo, t.Line.Line.OrderLineNo, t.Quantity, t.Value, t.CogsAccount, t.CogsDimensions));
            events.Add(new EmittedEvent(OrderStreams.SalesShipment(company, shipment.No), shipmentEvent(shipment, [.. lines])));
        }

        events.AddRange(extra);

        var journal = new List<JournalLine>();
        foreach (var group in takes.GroupBy(t => (t.CogsAccount, t.CogsDimensions)))
        {
            journal.Add(new JournalLine(
                group.Key.CogsAccount,
                new Money(sign * group.Sum(t => t.Value), accounting),
                group.Key.CogsDimensions,
                Description: $"{documentNo} {PostingSetup.AccountName(company, group.Key.CogsAccount, reads)}",
                Party: party));
        }

        foreach (var group in takes.GroupBy(t => (t.Line.Line.SniAccount, t.Line.Line.SniDimensions)))
        {
            journal.Add(new JournalLine(
                group.Key.SniAccount,
                new Money(-sign * group.Sum(t => t.Value), accounting),
                group.Key.SniDimensions,
                Description: $"{documentNo} {PostingSetup.AccountName(company, group.Key.SniAccount, reads)}",
                Party: party));
        }

        var kept = journal.Where(l => l.Amount.Amount != 0m).ToArray();
        return new Contribution(events, kept.Length == 0 ? [] : [new JournalEntry(date, kept, documentNo)], []);
    }

    /// <summary>The shipment and its line a posted document line names, or null for an ordinary line.</summary>
    private static (SalesShipmentState Shipment, SalesShipmentLineState Line)? Named(CompanyId company, PostedSalesLine line, IReadContext reads)
    {
        if (line.Shipment is not { } match)
        {
            return null;
        }

        var shipment = ShipmentHandlers.Shipment(company, match.ShipmentNo, reads) ?? throw new InvalidOperationException($"Shipment {match.ShipmentNo} was matched, so it exists.");
        var shipmentLine = shipment.Line(match.LineNo) ?? throw new InvalidOperationException($"Shipment {match.ShipmentNo} line {match.LineNo} was matched, so it exists.");
        return (shipment, shipmentLine);
    }

    /// <summary>
    /// Takes each matched line from what its shipment line has not yet invoiced, in line order (the partial-take rule):
    /// the COGS account from the product group's current order setup, the COGS dimensions the invoice line's.
    /// </summary>
    private static List<Take>? Takes(
        CompanyId company,
        IEnumerable<PostedSalesLine> lines,
        string field,
        IReadContext reads,
        List<TypedError> errors,
        Func<PostedSalesLine, (string CogsAccount, Dimensions Dimensions)?>? recorded = null)
    {
        var decimals = OrderRules.AccountingCurrency(reads)?.Decimals ?? 2;
        var remaining = new Dictionary<(string Shipment, int Line), (decimal Quantity, decimal Value)>();
        var takes = new List<Take>();
        foreach (var line in lines)
        {
            if (NamesReturn(line) || Named(company, line, reads) is not { } named)
            {
                continue;
            }

            var (shipment, shipmentLine) = named;
            var quantity = line.Shipment!.Quantity;
            if (field.Length > 0 && shipment.ReversedOn is not null)
            {
                errors.Add(Reversed(shipment.No, field));
                continue;
            }

            var key = (shipment.No, shipmentLine.Line.LineNo);
            var (q, v) = remaining.TryGetValue(key, out var left) ? left : (shipmentLine.NotInvoicedQuantity, shipmentLine.NotInvoicedValue);
            if (quantity > q)
            {
                errors.Add(OverInvoiced(q, quantity, field.Length > 0 ? field : "lines", ("shipment", shipment.No), ("line", OrderRules.Number(shipmentLine.Line.LineNo))));
                continue;
            }

            var value = ReceiptMatching.Take(quantity, q, v, decimals);
            remaining[key] = (q - quantity, v - value);
            if (recorded?.Invoke(line) is { } kept)
            {
                takes.Add(new Take(shipment, shipmentLine, quantity, value, kept.CogsAccount, kept.Dimensions));
                continue;
            }

            var setup = OrderRules.Setup(company, shipmentLine.Line.ProductGroup, reads);
            takes.Add(new Take(shipment, shipmentLine, quantity, value, setup?.CogsAccount ?? shipmentLine.Line.CogsAccount, line.Dimensions));
        }

        return errors.Count > 0 ? null : takes;
    }

    /// <summary>A matched invoice: each take moves from SNI to COGS on the invoice's date.</summary>
    internal sealed class InvoiceContributor : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is not { } invoice
                || !invoice.Lines.Any(l => l.Shipment is not null))
            {
                return Contribution.None;
            }

            var errors = new List<TypedError>();
            var takes = Takes(reads.Context.Company, invoice.Lines, string.Empty, reads, errors);
            if (takes is null)
            {
                return new Contribution([], [], errors);
            }

            return Build(
                invoice.No,
                invoice.PostingDate,
                invoice.CustomerId,
                takes,
                1m,
                (shipment, lines) => new SalesShipmentInvoiced(shipment.No, shipment.OrderNo, invoice.No, invoice.PostingDate, lines),
                reads);
        }
    }

    /// <summary>True when a credit memo line names the customer return its goods came back on (O3, S4).</summary>
    private static bool NamesReturn(PostedSalesLine line) => line.Shipment is { } match && (match.ReturnReceiptNo is not null || match.ReturnLineNo is not null);

    /// <summary>
    /// A credit memo of a matched invoice (O2; O3 S4 as amended by review M1/M2, #194). Per memo line on a shipment line:
    /// a line naming a return credits that return line. A line naming none first credits the shipment line's returned,
    /// invoiced units not yet credited, in return-number order; neither moves SNI or COGS (the return already credited
    /// COGS). What is left of a partial memo (lines given) is a price allowance: nothing moves and the goods stay invoiced.
    /// What is left of a full memo goes back from COGS to SNI: the whole rest exactly at what the invoice holds of the line
    /// less the returned, invoiced units (m6), each recorded take keeping its own COGS account and dimensions.
    /// </summary>
    internal sealed class CreditMemoContributor : IContributor<PostSalesCreditMemo>
    {
        public Contribution Contribute(PostSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is not { InvoiceNo: { } invoiceNo } memo
                || !memo.Lines.Any(l => l.Shipment is not null))
            {
                return Contribution.None;
            }

            var company = reads.Context.Company;
            var decimals = OrderRules.AccountingCurrency(reads)?.Decimals ?? 2;
            var partial = command.Lines is { Count: > 0 };
            var errors = new List<TypedError>();
            var rest = new Dictionary<(string Shipment, int Line), (SalesShipmentState Shipment, SalesShipmentLineState Line, decimal Quantity)>();
            var returns = new Dictionary<string, List<ReturnLineQuantity>>(StringComparer.Ordinal);
            var returnLeft = new Dictionary<(string Return, int Line), decimal>();
            // Lines naming a return first, then the others are attributed to what is left (review m-d).
            foreach (var index in Enumerable.Range(0, memo.Lines.Count).OrderBy(i => NamesReturn(memo.Lines[i]) ? 0 : 1))
            {
                var line = memo.Lines[index];
                if (Named(company, line, reads) is not { } match)
                {
                    continue;
                }

                var (shipment, shipmentLine) = match;
                if (NamesReturn(line))
                {
                    CreditReturn(company, line.Shipment!, index, returns, returnLeft, errors, reads);
                    continue;
                }

                var left = Attribute(company, shipment, shipmentLine, line.Shipment!.Quantity, returns, returnLeft, reads);
                if (partial || left <= 0m)
                {
                    continue;
                }

                var key = (shipment.No, shipmentLine.Line.LineNo);
                rest[key] = rest.TryGetValue(key, out var sum) ? sum with { Quantity = sum.Quantity + left } : (shipment, shipmentLine, left);
            }

            if (errors.Count > 0)
            {
                return new Contribution([], [], errors);
            }

            var takes = new List<Take>();
            foreach (var (shipment, shipmentLine, quantity) in rest.Values)
            {
                takes.AddRange(GiveBack(shipment, shipmentLine, invoiceNo, quantity, decimals));
            }

            return Build(
                memo.No,
                memo.PostingDate,
                memo.CustomerId,
                takes,
                -1m,
                (shipment, lines) => new SalesShipmentInvoiceCredited(shipment.No, shipment.OrderNo, invoiceNo, memo.No, memo.PostingDate, lines),
                reads,
                aggregate: true,
                more: returns.Select(r => new EmittedEvent(OrderStreams.SalesReturn(company, r.Key), new SalesReturnReceiptCredited(r.Key, memo.No, memo.PostingDate, r.Value))));
        }

        /// <summary>
        /// Credits up to <paramref name="quantity"/> of the shipment line's returned, invoiced units not yet credited, in
        /// return-number order (review M1); returns what is left.
        /// </summary>
        private static decimal Attribute(
            CompanyId company,
            SalesShipmentState shipment,
            SalesShipmentLineState shipmentLine,
            decimal quantity,
            Dictionary<string, List<ReturnLineQuantity>> returns,
            Dictionary<(string Return, int Line), decimal> left,
            IReadContext reads)
        {
            foreach (var no in (shipment.Returns ?? []).OrderBy(n => n.Length).ThenBy(n => n, StringComparer.Ordinal))
            {
                if (quantity <= 0m)
                {
                    break;
                }

                if (SalesReturnHandlers.Return(company, no, reads) is not { ReversedOn: null } receipt)
                {
                    continue;
                }

                foreach (var line in receipt.Lines.Where(l => l.Line.ShipmentNo == shipment.No && l.Line.ShipmentLineNo == shipmentLine.Line.LineNo))
                {
                    var key = (receipt.No, line.Line.LineNo);
                    var open = left.TryGetValue(key, out var l) ? l : line.Line.InvoicedQuantity - line.Credited;
                    var take = Math.Min(quantity, open);
                    if (take <= 0m)
                    {
                        continue;
                    }

                    left[key] = open - take;
                    quantity -= take;
                    if (!returns.TryGetValue(receipt.No, out var lines))
                    {
                        returns[receipt.No] = lines = [];
                    }

                    lines.Add(new ReturnLineQuantity(line.Line.LineNo, take));
                }
            }

            return quantity;
        }

        /// <summary>
        /// What a full memo gives back to SNI for <paramref name="quantity"/> kept units of a shipment line: the invoice's
        /// holding less the line's returned, invoiced units when the invoice is the line's only one (m6), the whole rest
        /// exactly, a part by the partial-take rule; spread over the invoice's takes, each with its own COGS account and
        /// dimensions, the last take getting the rest.
        /// </summary>
        private static IEnumerable<Take> GiveBack(SalesShipmentState shipment, SalesShipmentLineState line, string invoiceNo, decimal quantity, int decimals)
        {
            var held = line.Takes.Where(t => t.InvoiceNo == invoiceNo).ToArray();
            var heldQuantity = held.Sum(t => t.Quantity);
            var heldValue = held.Sum(t => t.Value);
            if (held.Length == 0 || heldQuantity <= 0m)
            {
                yield break;
            }

            var (baseQuantity, baseValue) = (heldQuantity, heldValue);
            if (line.Takes.Select(t => t.InvoiceNo).Distinct(StringComparer.Ordinal).Count() == 1)
            {
                var takenQuantity = line.Takes.Sum(t => t.Quantity);
                var takenValue = line.Takes.Sum(t => t.Value);
                var returnedQuantity = line.Returned - (line.Line.Quantity - line.NotInvoicedQuantity - takenQuantity);
                var returnedValue = line.ReturnedValue - (line.Line.Value - line.NotInvoicedValue - takenValue);
                (baseQuantity, baseValue) = (heldQuantity - returnedQuantity, heldValue - returnedValue);
            }

            quantity = Math.Min(quantity, baseQuantity);
            if (quantity <= 0m)
            {
                yield break;
            }

            var value = ReceiptMatching.Take(quantity, baseQuantity, baseValue, decimals);
            var (q, v) = (quantity, value);
            for (var i = 0; i < held.Length; i++)
            {
                var t = held[i];
                var last = i == held.Length - 1;
                var tq = last ? q : decimal.Round(quantity * t.Quantity / heldQuantity, 6, MidpointRounding.AwayFromZero);
                var tv = last ? v : decimal.Round(value * t.Quantity / heldQuantity, decimals, MidpointRounding.AwayFromZero);
                (q, v) = (q - tq, v - tv);
                if (tq != 0m || tv != 0m)
                {
                    yield return new Take(shipment, line, tq, tv, t.CogsAccount, t.Dimensions);
                }
            }
        }

        /// <summary>Checks a credit memo line naming a return and records its quantity on the return line.</summary>
        private static void CreditReturn(
            CompanyId company,
            PostedShipmentMatch match,
            int index,
            Dictionary<string, List<ReturnLineQuantity>> returns,
            Dictionary<(string Return, int Line), decimal> left,
            List<TypedError> errors,
            IReadContext reads)
        {
            var returnField = OrderRules.At(index, "returnReceiptNo");
            var lineNo = match.ReturnLineNo ?? 0;
            if (SalesReturnHandlers.Return(company, match.ReturnReceiptNo, reads) is not { } receipt)
            {
                errors.Add(SalesReturnHandlers.NotFound(match.ReturnReceiptNo, returnField));
                return;
            }

            var args = ErrorArgs.Of(("return", receipt.No), ("line", OrderRules.Number(lineNo)));
            if (receipt.ReversedOn is not null)
            {
                errors.Add(new TypedError(OrderErrors.ReturnReceiptReversed, $"Return {receipt.No} is reversed.", returnField, "return-not-reversed", args: ErrorArgs.Of(("return", receipt.No))));
                return;
            }

            if (receipt.Line(lineNo) is not { } line)
            {
                errors.Add(new TypedError(OrderErrors.ReturnReceiptLineNotFound, $"Return {receipt.No} has no line {OrderRules.Number(lineNo)}.", OrderRules.At(index, "returnLineNo"), "return-line-exists", args: args));
                return;
            }

            var key = (receipt.No, lineNo);
            var notCredited = left.TryGetValue(key, out var l) ? l : line.Line.InvoicedQuantity - line.Credited;
            var ofLine = line.Line.ShipmentNo == match.ShipmentNo && line.Line.ShipmentLineNo == match.LineNo;
            if (!ofLine || match.Quantity > notCredited)
            {
                errors.Add(new TypedError(
                    OrderErrors.ReturnNotOfInvoice,
                    $"Return {receipt.No} line {OrderRules.Number(lineNo)} is not of this invoice line, or is credited already.",
                    ofLine ? OrderRules.At(index, "quantity") : returnField,
                    "return-of-invoice-line",
                    args: ErrorArgs.Of(("return", receipt.No), ("line", OrderRules.Number(lineNo)), ("notCredited", OrderRules.Number(Math.Max(0m, notCredited))))));
                return;
            }

            left[key] = notCredited - match.Quantity;
            if (!returns.TryGetValue(receipt.No, out var lines))
            {
                returns[receipt.No] = lines = [];
            }

            lines.Add(new ReturnLineQuantity(lineNo, match.Quantity));
        }
    }

    /// <summary>
    /// The reversal of a matched invoice's credit memo (OR126): the lines are matched again on the reversal's date, as
    /// takes of the original invoice; refused when the shipment was reversed or the quantity was invoiced again.
    /// </summary>
    internal sealed class CreditMemoReversalContributor : IContributor<ReverseSalesCreditMemo>
    {
        public Contribution Contribute(ReverseSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<SalesCreditMemoReversed>().FirstOrDefault() is not { } reversed
                || !reversed.Lines.Any(l => l.Shipment is not null))
            {
                return Contribution.None;
            }

            var company = reads.Context.Company;
            var invoiceNo = reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, reversed.No))?.CreditMemo.InvoiceNo;
            if (invoiceNo is null)
            {
                return Contribution.None;
            }

            // What the memo did, as recorded: the SNI it gave back per shipment line (taken again here by the partial-take
            // rule) and the return lines it credited (given back). A partial memo's allowance moved nothing, so nothing
            // moves back (review M1/M2).
            var errors = new List<TypedError>();
            var named = reversed.Lines.Where(l => l.Shipment is not null).Select(l => (Line: l, Match: Named(company, l, reads))).Where(x => x.Match is not null).ToArray();
            var shipments = named.Select(x => x.Match!.Value.Shipment).DistinctBy(s => s.No).ToArray();
            // Each give-back is taken again with the COGS account and dimensions it credited (review m-c).
            var kept = new Dictionary<PostedSalesLine, (string CogsAccount, Dimensions Dimensions)>(ReferenceEqualityComparer.Instance);
            var lines = new List<PostedSalesLine>();
            foreach (var shipment in shipments)
            {
                foreach (var b in (shipment.CreditBacks ?? []).Where(b => b.CreditMemoNo == reversed.No))
                {
                    var line = named.First(x => x.Match!.Value.Shipment.No == shipment.No && x.Match.Value.Line.Line.LineNo == b.LineNo).Line;
                    var taken = line with { Shipment = line.Shipment! with { Quantity = b.Quantity, ReturnReceiptNo = null, ReturnLineNo = null } };
                    lines.Add(taken);
                    if (b is { CogsAccount: { } account, Dimensions: { } dimensions })
                    {
                        kept[taken] = (account, dimensions);
                    }
                }
            }

            var returns = shipments
                .SelectMany(s => s.Returns ?? [])
                .Distinct(StringComparer.Ordinal)
                .Select(no => SalesReturnHandlers.Return(company, no, reads))
                .OfType<SalesReturnState>()
                .Select(r => (r.No, Lines: r.Lines
                    .Select(l => new ReturnLineQuantity(l.Line.LineNo, (l.Credits ?? []).Where(c => c.CreditMemoNo == reversed.No).Sum(c => c.Quantity)))
                    .Where(l => l.Quantity > 0m)
                    .ToArray()))
                .Where(r => r.Lines.Length > 0)
                .Select(r => new EmittedEvent(OrderStreams.SalesReturn(company, r.No), new SalesReturnReceiptCreditReversed(r.No, reversed.No, reversed.PostingDate, r.Lines)))
                .ToArray();

            // Legacy fallback (review m-a): O2's events carry the credit memo number, so replaying them builds CreditBacks.
            // Only a shipment row stored before O3 and never rebuilt lacks the record of a full O2 memo, which credited
            // no return and no line of the invoice and gave every line back to SNI in full: its lines are taken again as
            // they are. O2 had no partial memos and no allowances, so nothing else can lack a record.
            if (lines.Count == 0 && returns.Length == 0
                && !(reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, invoiceNo))?.Credits ?? []).Any(c => c.CreditMemoNo == reversed.No))
            {
                lines = [.. reversed.Lines.Where(l => l.Shipment is not null && !NamesReturn(l))];
            }

            var takes = Takes(company, lines, "creditMemoNo", reads, errors, l => kept.TryGetValue(l, out var k) ? k : null);
            if (takes is null)
            {
                return new Contribution([], [], errors);
            }

            return Build(
                reversed.No,
                reversed.PostingDate,
                reversed.CustomerId,
                takes,
                1m,
                (shipment, lines) => new SalesShipmentInvoiced(shipment.No, shipment.OrderNo, invoiceNo, reversed.PostingDate, lines),
                reads,
                more: returns);
        }
    }
}
