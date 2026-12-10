using NewDay.Kernel;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The test's own model of purchase orders and receipts, folded from the committed events in commit order. It is the
/// oracle of the invariants: it recomputes every GRNI take by the partial-take rule (round(V × q / Q, 2), the last take
/// gets V) and fails as soon as an event's cleared value differs, and it gives "receipts not invoiced" per vendor and as
/// of any date without reading the implementation's read models. From O3 it folds purchase returns too: a return's
/// uninvoiced part is a GRNI take of the receipt line (checked by the same rule), its invoiced part is returned, not
/// credited, until a vendor credit matches it (each credit take checked by the same rule), so GRNI = −(receipts not
/// invoiced − returns not credited).
/// </summary>
public sealed class OrdersModel
{
    public sealed class OrderLine
    {
        public required string Item { get; set; }

        public required string Location { get; set; }

        public decimal Ordered { get; set; }

        public decimal UnitPrice { get; set; }

        public decimal Received { get; set; }
    }

    public sealed class Order
    {
        public required string No { get; init; }

        public Guid Vendor { get; set; }

        public required string Currency { get; set; }

        public PurchaseOrderStatus Status { get; set; }

        public SortedDictionary<int, OrderLine> Lines { get; } = [];
    }

    /// <summary>
    /// One GRNI take (an invoice) or give-back (a credit memo, also one of quantity 0), with its posting date, the share it
    /// moved to or from stock and, for a give-back, the credit memo.
    /// </summary>
    public sealed record Take(DateOnly Date, decimal Quantity, decimal Cleared, bool Credit, string InvoiceNo, decimal Share = 0m, string? CreditMemoNo = null);

    /// <summary>The invoice's takes the product still holds: those after its last give-back (a credit drops them all, OrderFolds).</summary>
    private static Take[] HeldTakes(ReceiptLine line, string invoiceNo)
    {
        var own = line.Takes.Where(t => t.InvoiceNo == invoiceNo).ToList();
        var last = own.FindLastIndex(t => t.Credit);
        return [.. own.Skip(last + 1).Where(t => !t.Credit)];
    }

    /// <summary>The give-backs of the invoice's latest credit memo on the line: the memo a reversal undoes.</summary>
    private static Take[] LatestGiveBacks(ReceiptLine line, string invoiceNo)
    {
        var memo = line.Takes.LastOrDefault(t => t.Credit && t.InvoiceNo == invoiceNo)?.CreditMemoNo;
        return memo is null ? [] : [.. line.Takes.Where(t => t.Credit && t.InvoiceNo == invoiceNo && t.CreditMemoNo == memo)];
    }

    /// <summary>A share moved back is 0, or has the opposite sign of the share it undoes and at most its magnitude.</summary>
    private static bool UndoesAtMost(decimal share, decimal undone) =>
        share == 0 || (Math.Sign(share) == -Math.Sign(undone) && Math.Abs(share) <= Math.Abs(undone));

    public sealed class ReceiptLine
    {
        public required string ReceiptNo { get; init; }

        public int LineNo { get; init; }

        public int OrderLineNo { get; init; }

        public required string Item { get; init; }

        public required string Location { get; init; }

        public string? Bin { get; init; }

        public string? Lot { get; init; }

        public decimal Quantity { get; init; }

        public decimal Value { get; init; }

        public List<Take> Takes { get; } = [];

        /// <summary>The return lines of this receipt line that are not reversed (O3).</summary>
        public List<ReturnLine> Returns { get; } = [];

        public decimal Returned => Returns.Sum(r => r.Quantity);

        public decimal NotInvoicedQuantity => Quantity - Takes.Sum(t => t.Credit ? -t.Quantity : t.Quantity) - Returns.Sum(r => r.UninvoicedQuantity);

        public decimal NotInvoicedValue => Value - Takes.Sum(t => t.Credit ? -t.Cleared : t.Cleared) - Returns.Sum(r => r.UninvoicedValue);
    }

    /// <summary>One vendor credit take of a return line, or its reversal, with its date (O3).</summary>
    public sealed record CreditTake(DateOnly Date, decimal Quantity, decimal Cleared, bool Reversal, string CreditMemoNo);

    /// <summary>A return line (O3): what it took from the receipt line's GRNI, and what is returned, not credited.</summary>
    public sealed class ReturnLine
    {
        public required string ReturnNo { get; init; }

        public int LineNo { get; init; }

        public required string ReceiptNo { get; init; }

        public int ReceiptLineNo { get; init; }

        public DateOnly Date { get; init; }

        public decimal Quantity { get; init; }

        public decimal UninvoicedQuantity { get; init; }

        public decimal UninvoicedValue { get; init; }

        public decimal InvoicedQuantity { get; init; }

        public decimal InvoicedValue { get; init; }

        public List<CreditTake> Credits { get; } = [];

        public decimal NotCreditedQuantity => InvoicedQuantity - Credits.Sum(c => c.Reversal ? -c.Quantity : c.Quantity);

        public decimal NotCreditedValue => InvoicedValue - Credits.Sum(c => c.Reversal ? -c.Cleared : c.Cleared);

        public decimal NotCreditedValueAsOf(DateOnly date) => InvoicedValue - Credits.Where(c => c.Date <= date).Sum(c => c.Reversal ? -c.Cleared : c.Cleared);
    }

    /// <summary>A return shipment to a vendor (O3).</summary>
    public sealed class ReturnShipment
    {
        public required string No { get; init; }

        public Guid Vendor { get; init; }

        public DateOnly Date { get; init; }

        public DateOnly? ReversedOn { get; set; }

        public SortedDictionary<int, ReturnLine> Lines { get; } = [];
    }

    public sealed class Receipt
    {
        public required string No { get; init; }

        public required string OrderNo { get; init; }

        public Guid Vendor { get; init; }

        public required string Currency { get; init; }

        public DateOnly Date { get; init; }

        public DateOnly? ReversedOn { get; set; }

        public SortedDictionary<int, ReceiptLine> Lines { get; } = [];
    }

    public Dictionary<string, Order> Orders { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Receipt> Receipts { get; } = new(StringComparer.Ordinal);

    /// <summary>Return shipments to vendors, by number (O3).</summary>
    public Dictionary<string, ReturnShipment> Returns { get; } = new(StringComparer.Ordinal);

    /// <summary>Posted invoices by number: vendor, currency, posting date, and whether credited (and not re-matched).</summary>
    public Dictionary<string, (Guid Vendor, string Currency, DateOnly Date, bool Credited)> Invoices { get; } = new(StringComparer.Ordinal);

    /// <summary>Credit memos of invoices by number, and whether reversed.</summary>
    public Dictionary<string, (string? InvoiceNo, bool Reversed)> CreditMemos { get; } = new(StringComparer.Ordinal);

    /// <summary>Σ over matched invoices of (D − share), and over credits of (−D − share): what the price-difference account must hold.</summary>
    public decimal PriceDifferenceStays { get; private set; }

    /// <summary>Σ of every share moved to or from stock (the price-difference movements' values).</summary>
    public decimal SharesToStock { get; private set; }

    /// <summary>Every take the model checked.</summary>
    public int TakesChecked { get; private set; }

    public static OrdersModel From(IEnumerable<Event> events)
    {
        var model = new OrdersModel();
        foreach (var e in events)
        {
            model.Apply(e);
        }

        return model;
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    public void Apply(Event e)
    {
        switch (e)
        {
            case PurchaseOrderCreated c:
                var order = new Order { No = c.No, Vendor = c.VendorId, Currency = c.Currency, Status = PurchaseOrderStatus.Draft };
                foreach (var l in c.Lines)
                {
                    order.Lines[l.LineNo] = new OrderLine { Item = l.ItemNo, Location = l.LocationCode, Ordered = l.Quantity, UnitPrice = l.UnitPrice };
                }

                Orders[c.No] = order;
                break;

            case PurchaseOrderChanged c:
                var changed = Orders[c.OrderNo];
                changed.Vendor = c.VendorId;
                changed.Currency = c.Currency;
                var received = changed.Lines.ToDictionary(x => x.Key, x => x.Value.Received);
                changed.Lines.Clear();
                foreach (var l in c.Lines)
                {
                    changed.Lines[l.LineNo] = new OrderLine { Item = l.ItemNo, Location = l.LocationCode, Ordered = l.Quantity, UnitPrice = l.UnitPrice, Received = received.GetValueOrDefault(l.LineNo) };
                }

                Assert.True(received.Where(r => r.Value != 0).All(r => changed.Lines.ContainsKey(r.Key)), $"{c.OrderNo}: a line with receipts was removed.");
                break;

            case PurchaseOrderIssued c:
                Orders[c.OrderNo].Status = PurchaseOrderStatus.Issued;
                break;
            case PurchaseOrderCancelled c:
                Orders[c.OrderNo].Status = PurchaseOrderStatus.Cancelled;
                break;
            case PurchaseOrderClosed c:
                Orders[c.OrderNo].Status = PurchaseOrderStatus.Closed;
                break;
            case PurchaseOrderReopened c:
                Orders[c.OrderNo].Status = PurchaseOrderStatus.Issued;
                break;

            case PurchaseReceiptPosted r:
                var receipt = new Receipt { No = r.No, OrderNo = r.OrderNo, Vendor = r.VendorId, Currency = r.Lines.Count > 0 ? r.Lines[0].Currency : "EUR", Date = r.PostingDate };
                foreach (var l in r.Lines)
                {
                    receipt.Lines[l.LineNo] = new ReceiptLine
                    {
                        ReceiptNo = r.No, LineNo = l.LineNo, OrderLineNo = l.OrderLineNo, Item = l.ItemNo, Location = l.LocationCode,
                        Bin = l.Bin, Lot = l.Lot, Quantity = l.Quantity, Value = l.Value,
                    };
                    Orders[r.OrderNo].Lines[l.OrderLineNo].Received += l.Quantity;
                    Assert.Equal(Round(Round(l.Quantity * l.UnitPrice) * l.Rate), l.Value);
                }

                Receipts[r.No] = receipt;
                break;

            case PurchaseReceiptReversed r:
                var reversed = Receipts[r.ReceiptNo];
                Assert.Null(reversed.ReversedOn);
                Assert.All(reversed.Lines.Values, l => Assert.Empty(l.Returns)); // purchase.receipt-returned
                Assert.All(reversed.Lines.Values, l => Assert.Equal(l.Quantity, l.NotInvoicedQuantity));
                reversed.ReversedOn = r.PostingDate;
                foreach (var l in reversed.Lines.Values)
                {
                    Orders[reversed.OrderNo].Lines[l.OrderLineNo].Received -= l.Quantity;
                }

                break;

            case PurchaseReceiptInvoiced r:
                var givenBack = r.Lines.Select(x => x.LineNo).Distinct().ToDictionary(n => n, n => LatestGiveBacks(Receipts[r.ReceiptNo].Lines[n], r.InvoiceNo));
                var nth = new Dictionary<int, int>();
                foreach (var l in r.Lines)
                {
                    var line = Receipts[r.ReceiptNo].Lines[l.LineNo];
                    var k = nth.GetValueOrDefault(l.LineNo);
                    nth[l.LineNo] = k + 1;
                    if (l.Quantity == 0)
                    {
                        // MJ1: the reversal of a credit memo that gave back nothing for a line whose invoiced units were all
                        // returned and credited re-posts only the invoice's amount: no GRNI take, the whole amount is a
                        // price difference (it undoes the memo's zero line, which moved A to price difference).
                        Assert.True(l.Cleared == 0 && l.ReturnedQuantity > 0 && l.Difference == l.Amount && l.Share == 0, $"{r.ReceiptNo}/{l.LineNo} by {r.InvoiceNo}: a line of quantity 0 must clear nothing and be for returned units: {l}.");
                        PriceDifferenceStays += l.Difference;
                        continue;
                    }

                    Assert.True(l.Quantity > 0 && l.Quantity <= line.NotInvoicedQuantity, $"{r.ReceiptNo}/{l.LineNo}: invoiced {l.Quantity} of {line.NotInvoicedQuantity} not invoiced.");
                    var expected = l.Quantity == line.NotInvoicedQuantity ? line.NotInvoicedValue : Round(line.NotInvoicedValue * l.Quantity / line.NotInvoicedQuantity);
                    Assert.True(expected == l.Cleared, $"{r.ReceiptNo}/{l.LineNo} by {r.InvoiceNo}: the take of {l.Quantity} of ({line.NotInvoicedQuantity}, {line.NotInvoicedValue}) must clear {expected}, not {l.Cleared}.");
                    Assert.Equal(l.Amount - l.Cleared, l.Difference);
                    if (l.ReturnedQuantity == 0)
                    {
                        Assert.True(l.Share == 0 || Math.Sign(l.Share) == Math.Sign(l.Difference), $"{r.ReceiptNo}/{l.LineNo}: share {l.Share} against difference {l.Difference}.");
                        Assert.True(Math.Abs(l.Share) <= Math.Abs(l.Difference), $"{r.ReceiptNo}/{l.LineNo}: share {l.Share} exceeds difference {l.Difference}.");
                    }
                    else
                    {
                        // #591: the reversal of a credit memo that left returned units out re-posts the memo's whole A against
                        // the kept units' C, so its D holds the returned units' double credit too. orders.md (reversal of a
                        // credit memo): it "posts the same events and price-difference rule as the invoice", and the product
                        // moves back into stock at most what the memo moved out: the opposite sign of the memo's share and
                        // at most its magnitude.
                        // The memo reversed is the invoice's latest credit (a credited invoice is not credited again until
                        // that credit is reversed); its k-th give-back on the line is the one this k-th line undoes.
                        var backs = givenBack[l.LineNo];
                        Assert.True(k < backs.Length, $"{r.ReceiptNo}/{l.LineNo}: line {k} of the reversal of {r.InvoiceNo}'s credit, which gave back {backs.Length} lines.");
                        Assert.True(UndoesAtMost(l.Share, backs[k].Share), $"{r.ReceiptNo}/{l.LineNo}: share {l.Share} against the share {backs[k].Share} {backs[k].CreditMemoNo} moved back.");
                    }
                    line.Takes.Add(new Take(r.PostingDate, l.Quantity, l.Cleared, false, r.InvoiceNo, l.Share));
                    PriceDifferenceStays += l.Difference - l.Share;
                    SharesToStock += l.Share;
                    TakesChecked++;
                }

                break;

            case PurchaseReceiptInvoiceCredited r:
                var held = r.Lines.Select(x => x.LineNo).Distinct().ToDictionary(n => n, n => HeldTakes(Receipts[r.ReceiptNo].Lines[n], r.InvoiceNo));
                var kth = new Dictionary<int, int>();
                foreach (var l in r.Lines)
                {
                    var line = Receipts[r.ReceiptNo].Lines[l.LineNo];
                    var k = kth.GetValueOrDefault(l.LineNo);
                    kth[l.LineNo] = k + 1;
                    var invoicedBy = line.Takes.Where(t => t.InvoiceNo == r.InvoiceNo).Sum(t => t.Credit ? -t.Quantity : t.Quantity);
                    Assert.True(l.Quantity <= invoicedBy, $"{r.ReceiptNo}/{l.LineNo}: credited {l.Quantity} of {invoicedBy} invoiced by {r.InvoiceNo}.");

                    // MJ1 (#194 re-review): a credit after a credited return gives back only the units kept, never the
                    // returned, invoiced ones (they left with the return and were credited by the vendor).
                    var returnedInvoiced = line.Returns.Sum(x => x.InvoicedQuantity);
                    Assert.True(l.Quantity <= invoicedBy - returnedInvoiced || line.Takes.Select(t => t.InvoiceNo).Distinct(StringComparer.Ordinal).Count() > 1, $"{r.ReceiptNo}/{l.LineNo}: {r.CreditMemoNo} gives back {l.Quantity}, but only {invoicedBy - returnedInvoiced} of {invoicedBy} invoiced units were kept.");
                    if (l.Quantity == invoicedBy && returnedInvoiced == 0)
                    {
                        // A credit memo credits the whole invoice, so it gives back exactly what the invoice's takes still
                        // hold: after a reversed credit memo re-matched the line at a different C (a C correction), the
                        // second credit gives back the corrected C, not the original one (review B3, PR #464).
                        var clearedBy = line.Takes.Where(t => t.InvoiceNo == r.InvoiceNo).Sum(t => t.Credit ? -t.Cleared : t.Cleared);
                        Assert.True(clearedBy == l.Cleared, $"{r.ReceiptNo}/{l.LineNo}: {r.CreditMemoNo} gives back {l.Cleared}, but {r.InvoiceNo} holds {clearedBy}.");
                    }

                    if (l.ReturnedQuantity == 0)
                    {
                        Assert.True(l.Share == 0 || Math.Sign(l.Share) == -Math.Sign(l.Difference), $"{r.ReceiptNo}/{l.LineNo}: credit share {l.Share} against difference {l.Difference}.");
                    }

                    // #591: orders.md (credit memos): the share moves back "with the opposite sign of the share the invoice
                    // moved in and at most its magnitude"; an invoice whose share was 0 moves nothing back. After a credited
                    // return the memo still credits the invoice's whole A but gives back only the kept units' C, so its D
                    // also holds the returned units' double credit and only this bound applies. The share undone is that of
                    // the k-th take the invoice still holds (taken after its last credit), as the product reads it.
                    var takes = held[l.LineNo];
                    Assert.True(k < takes.Length, $"{r.ReceiptNo}/{l.LineNo}: line {k} of {r.CreditMemoNo}, but {r.InvoiceNo} holds {takes.Length} takes.");
                    Assert.True(UndoesAtMost(l.Share, takes[k].Share), $"{r.ReceiptNo}/{l.LineNo}: credit share {l.Share} against the share {takes[k].Share} {r.InvoiceNo} moved in.");
                    if (l.Quantity == 0)
                    {
                        // MJ1: nothing kept to give back; the invoice's whole amount is the vendor's over-credit.
                        Assert.True(l.Cleared == 0 && l.ReturnedQuantity > 0 && l.Difference == l.Amount, $"{r.ReceiptNo}/{l.LineNo} by {r.CreditMemoNo}: a line of quantity 0 must give back nothing and be for returned units: {l}.");
                    }

                    // A give-back of 0 is recorded too (it changes no sum): it drops the invoice's takes and its reversal undoes it.
                    line.Takes.Add(new Take(r.PostingDate, l.Quantity, l.Cleared, true, r.InvoiceNo, l.Share, r.CreditMemoNo));

                    PriceDifferenceStays += -l.Difference - l.Share;
                    SharesToStock += l.Share;
                }

                break;

            case PurchaseReturnShipmentPosted p:
                var shipment = new ReturnShipment { No = p.No, Vendor = p.VendorId, Date = p.PostingDate };
                foreach (var l in p.Lines)
                {
                    var receiptOf = Receipts[l.ReceiptNo];
                    Assert.Null(receiptOf.ReversedOn);
                    Assert.Equal(receiptOf.Vendor, p.VendorId);
                    var line = receiptOf.Lines[l.ReceiptLineNo];
                    Assert.True(l.Quantity > 0 && l.Quantity <= line.Quantity - line.Returned, $"{p.No}/{l.LineNo}: returned {l.Quantity} of {line.Quantity - line.Returned} left on {l.ReceiptNo}/{l.ReceiptLineNo}.");

                    // The uninvoiced part goes first, at the receipt line's GRNI take; the rest was invoiced.
                    var u = Math.Min(l.Quantity, line.NotInvoicedQuantity);
                    Assert.True(u == l.UninvoicedQuantity, $"{p.No}/{l.LineNo}: uninvoiced part {l.UninvoicedQuantity}, expected min({l.Quantity}, {line.NotInvoicedQuantity}).");
                    var take = u == 0 ? 0m : u == line.NotInvoicedQuantity ? line.NotInvoicedValue : Round(line.NotInvoicedValue * u / line.NotInvoicedQuantity);
                    Assert.True(take == l.UninvoicedValue, $"{p.No}/{l.LineNo}: the GRNI take of {u} of ({line.NotInvoicedQuantity}, {line.NotInvoicedValue}) must be {take}, not {l.UninvoicedValue}.");
                    Assert.Equal(l.Quantity - u, l.InvoicedQuantity);
                    Assert.True(l.InvoicedValue >= 0 && (l.InvoicedQuantity != 0 || l.InvoicedValue == 0), $"{p.No}/{l.LineNo}: invoiced part {l.InvoicedQuantity} at {l.InvoicedValue}.");

                    var returnLine = new ReturnLine
                    {
                        ReturnNo = p.No, LineNo = l.LineNo, ReceiptNo = l.ReceiptNo, ReceiptLineNo = l.ReceiptLineNo, Date = p.PostingDate, Quantity = l.Quantity,
                        UninvoicedQuantity = l.UninvoicedQuantity, UninvoicedValue = l.UninvoicedValue, InvoicedQuantity = l.InvoicedQuantity, InvoicedValue = l.InvoicedValue,
                    };
                    line.Returns.Add(returnLine);
                    shipment.Lines[l.LineNo] = returnLine;
                    TakesChecked++;
                }

                Returns[p.No] = shipment;
                break;

            case PurchaseReturnShipmentReversed r:
                var returned = Returns[r.ReturnShipmentNo];
                Assert.Null(returned.ReversedOn);
                Assert.True(r.PostingDate >= returned.Date, $"{r.ReturnShipmentNo} reversed before it was shipped.");
                Assert.All(returned.Lines.Values, l => Assert.True(l.NotCreditedQuantity == l.InvoicedQuantity, $"{r.ReturnShipmentNo}/{l.LineNo} was reversed while credited (purchase.return-credited)."));
                returned.ReversedOn = r.PostingDate;
                foreach (var l in returned.Lines.Values)
                {
                    Receipts[l.ReceiptNo].Lines[l.ReceiptLineNo].Returns.Remove(l);
                }

                break;

            case PurchaseReturnShipmentCredited c:
                foreach (var l in c.Lines)
                {
                    var line = Returns[c.ReturnShipmentNo].Lines[l.LineNo];
                    Assert.Null(Returns[c.ReturnShipmentNo].ReversedOn);
                    Assert.True(l.Quantity > 0 && l.Quantity <= line.NotCreditedQuantity, $"{c.ReturnShipmentNo}/{l.LineNo}: credited {l.Quantity} of {line.NotCreditedQuantity} not credited.");
                    var expected = l.Quantity == line.NotCreditedQuantity ? line.NotCreditedValue : Round(line.NotCreditedValue * l.Quantity / line.NotCreditedQuantity);
                    Assert.True(expected == l.Cleared, $"{c.ReturnShipmentNo}/{l.LineNo} by {c.CreditMemoNo}: the take of {l.Quantity} of ({line.NotCreditedQuantity}, {line.NotCreditedValue}) must clear {expected}, not {l.Cleared}.");
                    Assert.Equal(l.Amount - l.Cleared, l.Difference);
                    line.Credits.Add(new CreditTake(c.PostingDate, l.Quantity, l.Cleared, false, c.CreditMemoNo));

                    // The credit memo posts −Amount: GRNI −Cleared and the price-difference account −Difference.
                    PriceDifferenceStays -= l.Difference;
                    TakesChecked++;
                }

                break;

            case PurchaseReturnShipmentCreditReversed c:
                foreach (var l in c.Lines)
                {
                    var line = Returns[c.ReturnShipmentNo].Lines[l.LineNo];
                    var heldBy = line.Credits.Where(t => t.CreditMemoNo == c.CreditMemoNo).Sum(t => t.Reversal ? -t.Cleared : t.Cleared);
                    var quantityBy = line.Credits.Where(t => t.CreditMemoNo == c.CreditMemoNo).Sum(t => t.Reversal ? -t.Quantity : t.Quantity);
                    Assert.True((quantityBy, heldBy) == (l.Quantity, l.Cleared), $"{c.ReturnShipmentNo}/{l.LineNo}: reversing {c.CreditMemoNo} gives back ({l.Quantity}, {l.Cleared}), but it holds ({quantityBy}, {heldBy}).");
                    line.Credits.Add(new CreditTake(c.PostingDate, l.Quantity, l.Cleared, true, c.CreditMemoNo));
                    PriceDifferenceStays += l.Difference;
                }

                break;

            case PurchaseInvoicePosted i:
                Invoices[i.No] = (i.VendorId, i.Currency, i.PostingDate, false);
                break;
            case PurchaseCreditMemoPosted c:
                CreditMemos[c.No] = (c.InvoiceNo, false);
                if (c.InvoiceNo is { } credited && Invoices.TryGetValue(credited, out var inv))
                {
                    Invoices[credited] = inv with { Credited = true };
                }

                break;
            case PurchaseCreditMemoReversed c:
                var memo = CreditMemos[c.No];
                CreditMemos[c.No] = memo with { Reversed = true };

                // The invoice is matched again, so it can be credited again (review B3, PR #464).
                if (memo.InvoiceNo is { } recredit && Invoices.TryGetValue(recredit, out var again))
                {
                    Invoices[recredit] = again with { Credited = false };
                }

                break;
        }
    }

    public IEnumerable<ReceiptLine> OpenLines() =>
        Receipts.Values.Where(r => r.ReversedOn is null).SelectMany(r => r.Lines.Values);

    /// <summary>Return lines of returns that are not reversed (O3).</summary>
    public IEnumerable<ReturnLine> OpenReturnLines() =>
        Returns.Values.Where(r => r.ReversedOn is null).SelectMany(r => r.Lines.Values);

    /// <summary>
    /// Receipts not invoiced less returns not credited, by vendor: what minus the GRNI balance of that vendor must be
    /// (O3: "GRNI = receipts not invoiced − returns not credited").
    /// </summary>
    public decimal NotInvoiced(Guid? vendor = null) =>
        Receipts.Values.Where(r => r.ReversedOn is null && (vendor is null || r.Vendor == vendor)).SelectMany(r => r.Lines.Values).Sum(l => l.NotInvoicedValue)
        - Returns.Values.Where(r => r.ReversedOn is null && (vendor is null || r.Vendor == vendor)).SelectMany(r => r.Lines.Values).Sum(l => l.NotCreditedValue);

    /// <summary>
    /// The same as of the end of a date: receipts, takes, returns, credits and reversals dated on or before it. A return
    /// reversed later still counts on the dates before its reversal.
    /// </summary>
    public decimal NotInvoicedAsOf(DateOnly date, Guid? vendor = null)
    {
        var receipts = Receipts.Values
            .Where(r => r.Date <= date && (r.ReversedOn is null || r.ReversedOn > date) && (vendor is null || r.Vendor == vendor))
            .SelectMany(r => r.Lines.Values)
            .Sum(l => l.Value - l.Takes.Where(t => t.Date <= date).Sum(t => t.Credit ? -t.Cleared : t.Cleared));
        var returns = Returns.Values
            .Where(r => r.Date <= date && (r.ReversedOn is null || r.ReversedOn > date) && (vendor is null || r.Vendor == vendor))
            .SelectMany(r => r.Lines.Values)
            .Sum(l => l.UninvoicedValue + l.NotCreditedValueAsOf(date));
        return receipts - returns;
    }

    public IEnumerable<DateOnly> Dates() =>
        Receipts.Values.Select(r => r.Date)
            .Concat(Receipts.Values.Where(r => r.ReversedOn is not null).Select(r => r.ReversedOn!.Value))
            .Concat(Receipts.Values.SelectMany(r => r.Lines.Values).SelectMany(l => l.Takes).Select(t => t.Date))
            .Concat(Returns.Values.Select(r => r.Date))
            .Concat(Returns.Values.Where(r => r.ReversedOn is not null).Select(r => r.ReversedOn!.Value))
            .Concat(Returns.Values.SelectMany(r => r.Lines.Values).SelectMany(l => l.Credits).Select(c => c.Date))
            .Distinct()
            .Order();

    /// <summary>
    /// The quantity bounds of the spec: 0 ≤ received − returned ≤ ordered per order line, 0 ≤ returned ≤ received and
    /// 0 ≤ not invoiced ≤ received per receipt line, 0 ≤ credited ≤ returned per return line (O3).
    /// </summary>
    public void AssertBounds()
    {
        foreach (var order in Orders.Values)
        {
            foreach (var (no, line) in order.Lines)
            {
                var returned = OpenLines().Where(l => Receipts[l.ReceiptNo].OrderNo == order.No && l.OrderLineNo == no).Sum(l => l.Returned);
                Assert.True(line.Received - returned >= 0 && line.Received - returned <= line.Ordered, $"{order.No}/{no}: received {line.Received}, returned {returned} of {line.Ordered} ordered.");
            }
        }

        foreach (var line in OpenLines())
        {
            Assert.True(line.Returned >= 0 && line.Returned <= line.Quantity, $"{line.ReceiptNo}/{line.LineNo}: returned {line.Returned} of {line.Quantity} received.");

            // MJ1: only kept units can be received and not invoiced; a credit never makes returned goods invoiceable again.
            Assert.True(line.NotInvoicedQuantity <= line.Quantity - line.Returned, $"{line.ReceiptNo}/{line.LineNo}: not invoiced {line.NotInvoicedQuantity}, but only {line.Quantity - line.Returned} of {line.Quantity} were kept.");
        }

        foreach (var line in OpenReturnLines())
        {
            Assert.True(line.NotCreditedQuantity >= 0 && line.NotCreditedQuantity <= line.InvoicedQuantity, $"{line.ReturnNo}/{line.LineNo}: not credited {line.NotCreditedQuantity} of {line.InvoicedQuantity} returned invoiced.");
            Assert.True(line.NotCreditedValue >= 0, $"{line.ReturnNo}/{line.LineNo}: not credited value {line.NotCreditedValue}.");
            if (line.NotCreditedQuantity == 0)
            {
                // No cent is created or lost by the credit takes.
                Assert.Equal(0m, line.NotCreditedValue);
            }
        }

        foreach (var line in Receipts.Values.SelectMany(r => r.Lines.Values))
        {
            Assert.True(line.NotInvoicedQuantity >= 0 && line.NotInvoicedQuantity <= line.Quantity, $"{line.ReceiptNo}/{line.LineNo}: not invoiced {line.NotInvoicedQuantity} of {line.Quantity}.");
            Assert.True(line.NotInvoicedValue >= 0 || line.Value < 0, $"{line.ReceiptNo}/{line.LineNo}: not invoiced value {line.NotInvoicedValue}.");
            if (line.NotInvoicedQuantity == 0)
            {
                // Cost is conserved: a fully invoiced line has cleared exactly its receipt value.
                Assert.Equal(0m, line.NotInvoicedValue);
            }
        }
    }
}
