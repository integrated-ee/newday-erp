using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// The test's own model of sales orders and shipments (O2), folded from the committed events in commit order. It is the
/// oracle of the SNI invariant: it recomputes every SNI take by the partial-take rule (round(V × q / Q, 2), the last take
/// gets exactly V) and fails as soon as an event's value differs, and it gives "shipments not invoiced" per customer and
/// as of any date, and the COGS the takes must have posted, without reading the implementation's read models. From O3 it
/// folds return receipts: a return follows its share of the shipment line's not-yet-returned (quantity, value) by the same
/// rule (I7), its uninvoiced part goes first and is an SNI take of the line, its invoiced part (the rest of its value) is
/// credited to COGS. Review M1/M2 (#194): a credit memo first credits returned, invoiced units not yet credited
/// (<c>sales.return-receipt-credited</c>, no SNI or COGS); only a full memo gives the kept rest back to SNI, at what its
/// invoice still holds of the line less the returned, invoiced units (m6); a partial memo's rest is a price allowance.
/// </summary>
public sealed class SalesOrdersModel
{
    public sealed class OrderLine
    {
        public required string Item { get; set; }

        public required string Location { get; set; }

        public decimal Ordered { get; set; }

        public decimal UnitPrice { get; set; }

        public decimal Shipped { get; set; }
    }

    public sealed class Order
    {
        public required string No { get; init; }

        public Guid Customer { get; set; }

        public required string Currency { get; set; }

        public SalesOrderStatus Status { get; set; }

        public SortedDictionary<int, OrderLine> Lines { get; } = [];
    }

    /// <summary>One SNI take (an invoice) or give-back (a credit memo), with its posting date.</summary>
    public sealed record Take(DateOnly Date, decimal Quantity, decimal Value, bool Credit, string InvoiceNo);

    public sealed class ShipmentLine
    {
        public required string ShipmentNo { get; init; }

        public int LineNo { get; init; }

        public int OrderLineNo { get; init; }

        public required string Item { get; init; }

        public required string Location { get; init; }

        public string? Bin { get; init; }

        public decimal Quantity { get; init; }

        public decimal Value { get; init; }

        public List<Take> Takes { get; } = [];

        /// <summary>The return lines of this shipment line that are not reversed (O3).</summary>
        public List<ReturnLine> Returns { get; } = [];

        public decimal Returned => Returns.Sum(r => r.Quantity);

        public decimal ReturnedValue => Returns.Sum(r => r.Value);

        public decimal NotInvoicedQuantity => Quantity - Takes.Sum(t => t.Credit ? -t.Quantity : t.Quantity) - Returns.Sum(r => r.UninvoicedQuantity);

        public decimal NotInvoicedValue => Value - Takes.Sum(t => t.Credit ? -t.Value : t.Value) - Returns.Sum(r => r.UninvoicedValue);
    }

    /// <summary>A return receipt line (O3): the value it brought back, split into its SNI and COGS parts.</summary>
    public sealed record ReturnLine(string ReturnNo, int LineNo, string ShipmentNo, int ShipmentLineNo, DateOnly Date, decimal Quantity, decimal Value, decimal UninvoicedQuantity, decimal UninvoicedValue, decimal InvoicedValue);

    /// <summary>A return receipt from a customer (O3).</summary>
    public sealed class ReturnReceipt
    {
        public required string No { get; init; }

        public Guid Customer { get; init; }

        public DateOnly Date { get; init; }

        public DateOnly? ReversedOn { get; set; }

        public List<ReturnLine> Lines { get; } = [];
    }

    public sealed class Shipment
    {
        public required string No { get; init; }

        public required string OrderNo { get; init; }

        public Guid Customer { get; init; }

        public required string Currency { get; init; }

        public DateOnly Date { get; init; }

        public DateOnly? ReversedOn { get; set; }

        public SortedDictionary<int, ShipmentLine> Lines { get; } = [];
    }

    public Dictionary<string, Order> Orders { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Shipment> Shipments { get; } = new(StringComparer.Ordinal);

    /// <summary>Return receipts, by number (O3).</summary>
    public Dictionary<string, ReturnReceipt> Returns { get; } = new(StringComparer.Ordinal);

    /// <summary>Posted invoice lines: (invoice, line no.) → (quantity, shipment no. or null) (O3, for partial credits).</summary>
    public Dictionary<(string InvoiceNo, int LineNo), (decimal Quantity, string? ShipmentNo, int? ShipmentLineNo)> InvoiceLines { get; } = [];

    /// <summary>Per return line: the quantity credit memos credited and did not reverse (M1/M2).</summary>
    public Dictionary<(string ReturnNo, int LineNo), decimal> ReturnCredited { get; } = [];

    /// <summary>A return line's returned, invoiced quantity not yet credited.</summary>
    public decimal NotCreditedReturned(ReturnLine line) => (line.Quantity - line.UninvoicedQuantity) - ReturnCredited.GetValueOrDefault((line.ReturnNo, line.LineNo));

    /// <summary>Credit memos whose lines credit less than their invoice (O3, S4).</summary>
    public HashSet<string> PartialCreditMemos { get; } = new(StringComparer.Ordinal);

    /// <summary>Posted sales invoices: customer, currency, date, and whether credited (and not re-matched).</summary>
    public Dictionary<string, (Guid Customer, string Currency, DateOnly Date, bool Credited)> Invoices { get; } = new(StringComparer.Ordinal);

    /// <summary>Credit memos of invoices, and whether reversed.</summary>
    public Dictionary<string, (string? InvoiceNo, bool Reversed)> CreditMemos { get; } = new(StringComparer.Ordinal);

    /// <summary>Σ of the SNI takes of invoices minus Σ of the give-backs of credit memos: what COGS must hold (average cost).</summary>
    public decimal Cogs { get; private set; }

    /// <summary>The COGS per customer.</summary>
    public Dictionary<Guid, decimal> CogsByCustomer { get; } = [];

    public int TakesChecked { get; private set; }

    public static SalesOrdersModel From(IEnumerable<Event> events)
    {
        var model = new SalesOrdersModel();
        foreach (var e in events)
        {
            model.Apply(e);
        }

        return model;
    }

    private static decimal Round(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private void AddCogs(Guid customer, decimal value)
    {
        Cogs += value;
        CogsByCustomer[customer] = CogsByCustomer.GetValueOrDefault(customer) + value;
    }

    public void Apply(Event e)
    {
        switch (e)
        {
            case SalesOrderCreated c:
                var order = new Order { No = c.No, Customer = c.CustomerId, Currency = c.Currency, Status = SalesOrderStatus.Draft };
                foreach (var l in c.Lines)
                {
                    order.Lines[l.LineNo] = new OrderLine { Item = l.ItemNo, Location = l.LocationCode, Ordered = l.Quantity, UnitPrice = l.UnitPrice };
                }

                Orders[c.No] = order;
                break;

            case SalesOrderChanged c:
                var changed = Orders[c.OrderNo];
                changed.Customer = c.CustomerId;
                changed.Currency = c.Currency;
                var shipped = changed.Lines.ToDictionary(x => x.Key, x => x.Value.Shipped);
                changed.Lines.Clear();
                foreach (var l in c.Lines)
                {
                    changed.Lines[l.LineNo] = new OrderLine { Item = l.ItemNo, Location = l.LocationCode, Ordered = l.Quantity, UnitPrice = l.UnitPrice, Shipped = shipped.GetValueOrDefault(l.LineNo) };
                }

                Assert.True(shipped.Where(r => r.Value != 0).All(r => changed.Lines.ContainsKey(r.Key)), $"{c.OrderNo}: a line with shipments was removed.");
                break;

            case SalesOrderReleased c:
                Orders[c.OrderNo].Status = SalesOrderStatus.Released;
                break;
            case SalesOrderCancelled c:
                Assert.True(Orders[c.OrderNo].Lines.Values.All(l => l.Shipped == 0), $"{c.OrderNo} was cancelled with shipments.");
                Orders[c.OrderNo].Status = SalesOrderStatus.Cancelled;
                break;
            case SalesOrderClosed c:
                Orders[c.OrderNo].Status = SalesOrderStatus.Closed;
                break;
            case SalesOrderReopened c:
                Orders[c.OrderNo].Status = SalesOrderStatus.Released;
                break;

            case SalesShipmentPosted s:
                var shipmentOrder = Orders[s.OrderNo];
                Assert.True(shipmentOrder.Status == SalesOrderStatus.Released, $"{s.No} shipped {s.OrderNo} in status {shipmentOrder.Status}.");
                Assert.Equal(shipmentOrder.Customer, s.CustomerId);
                var shipment = new Shipment { No = s.No, OrderNo = s.OrderNo, Customer = s.CustomerId, Currency = shipmentOrder.Currency, Date = s.PostingDate };
                foreach (var l in s.Lines)
                {
                    Assert.True(l.Quantity > 0 && l.Value >= 0, $"{s.No}/{l.LineNo}: quantity {l.Quantity}, value {l.Value} (the cost taken out, positive).");
                    shipment.Lines[l.LineNo] = new ShipmentLine
                    {
                        ShipmentNo = s.No, LineNo = l.LineNo, OrderLineNo = l.OrderLineNo, Item = l.ItemNo, Location = l.LocationCode, Bin = l.Bin,
                        Quantity = l.Quantity, Value = l.Value,
                    };
                    shipmentOrder.Lines[l.OrderLineNo].Shipped += l.Quantity;
                }

                Shipments[s.No] = shipment;
                break;

            case SalesShipmentReversed r:
                var reversed = Shipments[r.ShipmentNo];
                Assert.Null(reversed.ReversedOn);
                Assert.All(reversed.Lines.Values, l => Assert.Empty(l.Returns)); // sales.shipment-returned
                Assert.All(reversed.Lines.Values, l => Assert.Equal(l.Quantity, l.NotInvoicedQuantity));
                Assert.True(r.PostingDate >= reversed.Date, $"{r.ShipmentNo} reversed before it was shipped.");
                reversed.ReversedOn = r.PostingDate;
                foreach (var l in reversed.Lines.Values)
                {
                    Orders[reversed.OrderNo].Lines[l.OrderLineNo].Shipped -= l.Quantity;
                }

                break;

            case SalesShipmentInvoiced r:
                foreach (var l in r.Lines)
                {
                    var shipmentOf = Shipments[r.ShipmentNo];
                    Assert.Null(shipmentOf.ReversedOn);
                    var line = shipmentOf.Lines[l.LineNo];
                    Assert.True(l.Quantity > 0 && l.Quantity <= line.NotInvoicedQuantity, $"{r.ShipmentNo}/{l.LineNo}: invoiced {l.Quantity} of {line.NotInvoicedQuantity} not invoiced.");
                    var expected = l.Quantity == line.NotInvoicedQuantity ? line.NotInvoicedValue : Round(line.NotInvoicedValue * l.Quantity / line.NotInvoicedQuantity);
                    Assert.True(expected == l.Value, $"{r.ShipmentNo}/{l.LineNo} by {r.InvoiceNo}: the take of {l.Quantity} of ({line.NotInvoicedQuantity}, {line.NotInvoicedValue}) must be {expected}, not {l.Value}.");
                    line.Takes.Add(new Take(r.PostingDate, l.Quantity, l.Value, false, r.InvoiceNo));
                    AddCogs(shipmentOf.Customer, l.Value);
                    TakesChecked++;
                }

                break;

            case SalesShipmentInvoiceCredited r:
                foreach (var l in r.Lines)
                {
                    var shipmentOf = Shipments[r.ShipmentNo];
                    var line = shipmentOf.Lines[l.LineNo];
                    var invoicedBy = line.Takes.Where(t => t.InvoiceNo == r.InvoiceNo).Sum(t => t.Credit ? -t.Quantity : t.Quantity);
                    var valueBy = line.Takes.Where(t => t.InvoiceNo == r.InvoiceNo).Sum(t => t.Credit ? -t.Value : t.Value);

                    // M2/m6: only the kept units go back to SNI. The base is what the invoice holds less the line's returned,
                    // invoiced units (when the line has one invoice, so the returns are this invoice's); the whole rest is
                    // given back exactly, a part of it is within it (the spec fixes no rule for a full memo after an allowance).
                    var oneInvoice = line.Takes.Select(t => t.InvoiceNo).Distinct(StringComparer.Ordinal).Count() == 1;
                    var baseQuantity = oneInvoice ? invoicedBy - line.Returns.Sum(x => x.Quantity - x.UninvoicedQuantity) : invoicedBy;
                    var baseValue = oneInvoice ? valueBy - line.Returns.Sum(x => x.InvoicedValue) : valueBy;
                    Assert.True(l.Quantity > 0 && l.Quantity <= baseQuantity, $"{r.ShipmentNo}/{l.LineNo}: {r.CreditMemoNo} gives back {l.Quantity} to SNI, but {r.InvoiceNo} holds {baseQuantity} kept units.");
                    if (l.Quantity == baseQuantity)
                    {
                        Assert.True(l.Value == baseValue, $"{r.ShipmentNo}/{l.LineNo}: {r.CreditMemoNo} gives back {l.Value} for the whole rest {l.Quantity}, but {r.InvoiceNo} holds ({baseQuantity}, {baseValue}).");
                    }
                    else
                    {
                        Assert.True(l.Value >= 0 && l.Value <= baseValue, $"{r.ShipmentNo}/{l.LineNo}: {r.CreditMemoNo} gives back {l.Value} of ({baseQuantity}, {baseValue}).");
                    }

                    line.Takes.Add(new Take(r.PostingDate, l.Quantity, l.Value, true, r.InvoiceNo));
                    AddCogs(shipmentOf.Customer, -l.Value);
                }

                break;

            case SalesReturnReceiptPosted p:
                var returnReceipt = new ReturnReceipt { No = p.No, Customer = p.CustomerId, Date = p.PostingDate };
                foreach (var l in p.Lines)
                {
                    var shipmentOf = Shipments[l.ShipmentNo];
                    Assert.Null(shipmentOf.ReversedOn);
                    Assert.Equal(shipmentOf.Customer, p.CustomerId);
                    var line = shipmentOf.Lines[l.ShipmentLineNo];
                    var leftQuantity = line.Quantity - line.Returned;
                    var leftValue = line.Value - line.ReturnedValue;
                    Assert.True(l.Quantity > 0 && l.Quantity <= leftQuantity, $"{p.No}/{l.LineNo}: returned {l.Quantity} of {leftQuantity} left on {l.ShipmentNo}/{l.ShipmentLineNo}.");

                    // I7: the provisional value follows the shipment line's not-yet-returned (quantity, value) by the partial-take rule.
                    var follows = l.Quantity == leftQuantity ? leftValue : Round(leftValue * l.Quantity / leftQuantity);
                    Assert.True(follows == l.Value, $"{p.No}/{l.LineNo}: the follows take of {l.Quantity} of ({leftQuantity}, {leftValue}) must be {follows}, not {l.Value}.");

                    // The uninvoiced part goes first, at the line's SNI take; the invoiced rest of the value goes to COGS.
                    var u = Math.Min(l.Quantity, line.NotInvoicedQuantity);
                    Assert.True(u == l.UninvoicedQuantity, $"{p.No}/{l.LineNo}: uninvoiced part {l.UninvoicedQuantity}, expected min({l.Quantity}, {line.NotInvoicedQuantity}).");
                    var take = u == 0 ? 0m : u == line.NotInvoicedQuantity ? line.NotInvoicedValue : Round(line.NotInvoicedValue * u / line.NotInvoicedQuantity);
                    Assert.True(take == l.UninvoicedValue, $"{p.No}/{l.LineNo}: the SNI take of {u} of ({line.NotInvoicedQuantity}, {line.NotInvoicedValue}) must be {take}, not {l.UninvoicedValue}.");
                    Assert.Equal((l.Quantity - u, l.Value - take), (l.InvoicedQuantity, l.InvoicedValue));

                    var returnLine = new ReturnLine(p.No, l.LineNo, l.ShipmentNo, l.ShipmentLineNo, p.PostingDate, l.Quantity, l.Value, l.UninvoicedQuantity, l.UninvoicedValue, l.InvoicedValue);
                    line.Returns.Add(returnLine);
                    returnReceipt.Lines.Add(returnLine);
                    AddCogs(shipmentOf.Customer, -l.InvoicedValue);
                    TakesChecked++;
                }

                Returns[p.No] = returnReceipt;
                break;

            case SalesReturnReceiptReversed r:
                var returnOf = Returns[r.ReturnReceiptNo];
                Assert.Null(returnOf.ReversedOn);
                Assert.True(r.PostingDate >= returnOf.Date, $"{r.ReturnReceiptNo} reversed before it was received.");
                returnOf.ReversedOn = r.PostingDate;
                foreach (var l in returnOf.Lines)
                {
                    Assert.True(ReturnCredited.GetValueOrDefault((l.ReturnNo, l.LineNo)) == 0, $"{l.ReturnNo}/{l.LineNo} was reversed while credited (sales.return-credited).");
                    Shipments[l.ShipmentNo].Lines[l.ShipmentLineNo].Returns.Remove(l);
                    AddCogs(returnOf.Customer, l.InvoicedValue);
                }

                break;

            case SalesReturnReceiptCredited c:
                foreach (var l in c.Lines)
                {
                    var returnLine = Assert.Single(Returns[c.ReturnReceiptNo].Lines, x => x.LineNo == l.LineNo);
                    Assert.Null(Returns[c.ReturnReceiptNo].ReversedOn);
                    Assert.True(l.Quantity > 0 && l.Quantity <= NotCreditedReturned(returnLine), $"{c.ReturnReceiptNo}/{l.LineNo}: {c.CreditMemoNo} credits {l.Quantity}, but only {NotCreditedReturned(returnLine)} returned, invoiced units are not credited.");
                    ReturnCredited[(c.ReturnReceiptNo, l.LineNo)] = ReturnCredited.GetValueOrDefault((c.ReturnReceiptNo, l.LineNo)) + l.Quantity;
                }

                break;

            case SalesReturnReceiptCreditReversed c:
                foreach (var l in c.Lines)
                {
                    var creditedSoFar = ReturnCredited.GetValueOrDefault((c.ReturnReceiptNo, l.LineNo));
                    Assert.True(l.Quantity > 0 && l.Quantity <= creditedSoFar, $"{c.ReturnReceiptNo}/{l.LineNo}: the reversal of {c.CreditMemoNo} gives back {l.Quantity} of {creditedSoFar} credited.");
                    ReturnCredited[(c.ReturnReceiptNo, l.LineNo)] = creditedSoFar - l.Quantity;
                }

                break;

            case SalesInvoicePosted i:
                Invoices[i.No] = (i.CustomerId, i.Currency, i.PostingDate, false);
                foreach (var l in i.Lines)
                {
                    InvoiceLines[(i.No, l.LineNo)] = (l.Quantity, l.Shipment?.ShipmentNo, l.Shipment?.LineNo);
                }

                break;
            case SalesCreditMemoPosted c:
                if (c.InvoiceNo is { } partOf && c.Lines.Sum(l => Math.Abs(l.Quantity)) < InvoiceLines.Where(x => x.Key.InvoiceNo == partOf).Sum(x => x.Value.Quantity))
                {
                    PartialCreditMemos.Add(c.No);
                }

                CreditMemos[c.No] = (c.InvoiceNo, false);
                if (!PartialCreditMemos.Contains(c.No) && c.InvoiceNo is { } credited && Invoices.TryGetValue(credited, out var inv))
                {
                    Invoices[credited] = inv with { Credited = true };
                }

                break;
            case SalesCreditMemoReversed c:
                var memo = CreditMemos[c.No];
                CreditMemos[c.No] = memo with { Reversed = true };
                if (memo.InvoiceNo is { } again && Invoices.TryGetValue(again, out var invoice))
                {
                    Invoices[again] = invoice with { Credited = false };
                }

                break;
        }
    }

    public IEnumerable<ShipmentLine> OpenLines() =>
        Shipments.Values.Where(s => s.ReversedOn is null).SelectMany(s => s.Lines.Values);

    /// <summary>Shipments not invoiced, by customer: what the SNI balance of that customer must be.</summary>
    public decimal NotInvoiced(Guid? customer = null) =>
        Shipments.Values.Where(s => s.ReversedOn is null && (customer is null || s.Customer == customer)).SelectMany(s => s.Lines.Values).Sum(l => l.NotInvoicedValue);

    /// <summary>Shipments not invoiced as of the end of a date (less the SNI takes of returns received and not yet reversed by then).</summary>
    public decimal NotInvoicedAsOf(DateOnly date, Guid? customer = null) =>
        Shipments.Values
            .Where(s => s.Date <= date && (s.ReversedOn is null || s.ReversedOn > date) && (customer is null || s.Customer == customer))
            .SelectMany(s => s.Lines.Values)
            .Sum(l => l.Value - l.Takes.Where(t => t.Date <= date).Sum(t => t.Credit ? -t.Value : t.Value))
        - Returns.Values
            .Where(r => r.Date <= date && (r.ReversedOn is null || r.ReversedOn > date) && (customer is null || r.Customer == customer))
            .SelectMany(r => r.Lines)
            .Sum(l => l.UninvoicedValue);

    public IEnumerable<DateOnly> Dates() =>
        Shipments.Values.Select(s => s.Date)
            .Concat(Shipments.Values.Where(s => s.ReversedOn is not null).Select(s => s.ReversedOn!.Value))
            .Concat(Shipments.Values.SelectMany(s => s.Lines.Values).SelectMany(l => l.Takes).Select(t => t.Date))
            .Concat(Returns.Values.Select(r => r.Date))
            .Concat(Returns.Values.Where(r => r.ReversedOn is not null).Select(r => r.ReversedOn!.Value))
            .Distinct()
            .Order();

    /// <summary>
    /// The quantity bounds: 0 ≤ shipped − returned ≤ ordered per order line; 0 ≤ returned ≤ shipped and 0 ≤ not invoiced ≤
    /// shipped per shipment line (O3).
    /// </summary>
    public void AssertBounds()
    {
        foreach (var order in Orders.Values)
        {
            foreach (var (no, line) in order.Lines)
            {
                var returned = OpenLines().Where(l => Shipments[l.ShipmentNo].OrderNo == order.No && l.OrderLineNo == no).Sum(l => l.Returned);
                Assert.True(line.Shipped - returned >= 0 && line.Shipped - returned <= line.Ordered, $"{order.No}/{no}: shipped {line.Shipped}, returned {returned} of {line.Ordered} ordered.");
            }
        }

        foreach (var line in OpenLines())
        {
            Assert.True(line.Returned >= 0 && line.Returned <= line.Quantity, $"{line.ShipmentNo}/{line.LineNo}: returned {line.Returned} of {line.Quantity} shipped.");
            Assert.True(line.ReturnedValue <= line.Value, $"{line.ShipmentNo}/{line.LineNo}: returned value {line.ReturnedValue} of {line.Value}.");
            if (line.Returned == line.Quantity)
            {
                // The last return brings back exactly the rest of the line's value.
                Assert.Equal(line.Value, line.ReturnedValue);
            }
        }

        foreach (var line in Shipments.Values.SelectMany(s => s.Lines.Values))
        {
            Assert.True(line.NotInvoicedQuantity >= 0 && line.NotInvoicedQuantity <= line.Quantity, $"{line.ShipmentNo}/{line.LineNo}: not invoiced {line.NotInvoicedQuantity} of {line.Quantity}.");
            Assert.True(line.NotInvoicedValue >= 0, $"{line.ShipmentNo}/{line.LineNo}: not invoiced value {line.NotInvoicedValue}.");

            // M2: a credit never makes returned goods invoiceable again; only kept units are shipped and not invoiced.
            Assert.True(line.NotInvoicedQuantity <= line.Quantity - line.Returned, $"{line.ShipmentNo}/{line.LineNo}: not invoiced {line.NotInvoicedQuantity}, but only {line.Quantity - line.Returned} of {line.Quantity} were kept.");
            if (line.NotInvoicedQuantity == 0)
            {
                // No cent is created or lost by the takes: a fully invoiced line has taken exactly its value.
                Assert.Equal(0m, line.NotInvoicedValue);
            }
        }
    }
}
