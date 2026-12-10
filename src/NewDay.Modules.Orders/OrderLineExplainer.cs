using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// Explains the order lines of an entry (docs/specs/orders.md OR196): a receipt's GRNI line names the receipt, the order,
/// the order line, the quantity and the unit price; a matched invoice's GRNI line names the receipt line, the order, C and
/// D; the inventory line of a price difference names the invoice, the receipt line, Q, q and the share. Pure: reads the
/// posting command's events.
/// </summary>
internal sealed class OrderLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var company = context.Audit.Company;
        var line = context.Line;
        var documentNo = context.Entry.Entry.DocumentNo;
        var events = context.Events.Select(e => e.Event).ToArray();

        // A receipt (or its reversal): the GRNI line of the receipt lines it groups.
        if (events.OfType<PurchaseReceiptPosted>().FirstOrDefault(r => r.No == documentNo) is { } receipt)
        {
            var lines = receipt.Lines.Where(l => l.GrniAccount == line.Account && l.GrniDimensions.DimensionSetId == line.Dimensions.DimensionSetId).ToArray();
            if (lines.Length == 0 && line.Stock is null)
            {
                // A standard item's purchase price variance line (MF184): the receipt lines it groups, and the standard.
                lines = [.. receipt.Lines.Where(l => l.PurchasePriceVariance != 0m && l.PurchasePriceVarianceAccount == line.Account)];
                return lines.Length == 0 ? [] : ReceiptFacts(company, receipt.No, receipt.OrderNo, lines, standard: true);
            }

            return lines.Length == 0 ? [] : ReceiptFacts(company, receipt.No, receipt.OrderNo, lines);
        }

        // A price difference moved to stock: the inventory line of the share.
        if (line.Stock is { } stock && Shares(events).FirstOrDefault(s => s.Line.ItemNo == stock.Item && s.Line.LocationCode == stock.Location && s.Line.Share == line.Amount.Amount) is { ReceiptNo: not null } share)
        {
            var receiptStream = OrderStreams.PurchaseReceipt(company, share.ReceiptNo);
            return
            [
                Fact(OrderLineFacts.Invoice, share.InvoiceNo, PurchaseStreams.Invoice(company, share.InvoiceNo)),
                Fact(OrderLineFacts.Receipt, share.ReceiptNo, receiptStream),
                Fact(OrderLineFacts.ReceiptLine, OrderRules.Number(share.Line.LineNo), receiptStream),
                Fact(OrderLineFacts.OnHand, OrderRules.Number(share.Line.OnHand), InventoryStreams.Stock(company, stock.Item, stock.Location)),
                Fact(OrderLineFacts.MatchedQuantity, OrderRules.Number(share.Line.Quantity), receiptStream),
                Fact(OrderLineFacts.Share, OrderRules.Number(share.Line.Share), InventoryStreams.Stock(company, stock.Item, stock.Location)),
            ];
        }

        // A matched purchase document: its GRNI line of one receipt line.
        var matched = events.OfType<PurchaseInvoicePosted>().SelectMany(i => i.Lines)
            .Concat(events.OfType<PurchaseCreditMemoPosted>().SelectMany(m => m.Lines))
            .Concat(events.OfType<PurchaseCreditMemoReversed>().SelectMany(m => m.Lines))
            .Select(l => l.Receipt)
            .OfType<PostedReceiptMatch>()
            .FirstOrDefault(m => m.GrniAccount == line.Account && m.Cleared == Math.Abs(line.Amount.Amount));
        if (matched is { IsReturn: true })
        {
            // A vendor credit memo line matched to a return line (O3, review m3): the return and its line, not a receipt.
            var returnStream = OrderStreams.PurchaseReturn(company, matched.ReceiptNo);
            List<ExplainFact> facts =
            [
                Fact(OrderLineFacts.ReturnShipment, matched.ReceiptNo, returnStream),
                Fact(OrderLineFacts.ReturnLine, OrderRules.Number(matched.LineNo), returnStream),
            ];
            facts.Add(Fact(OrderLineFacts.Cleared, OrderRules.Number(matched.Cleared), returnStream));
            facts.Add(Fact(OrderLineFacts.Difference, OrderRules.Number(matched.Difference), returnStream));
            return facts;
        }

        if (matched is not null)
        {
            var orderNo = Shares(events).FirstOrDefault(s => s.ReceiptNo == matched.ReceiptNo).OrderNo;
            var receiptStream = OrderStreams.PurchaseReceipt(company, matched.ReceiptNo);
            List<ExplainFact> facts =
            [
                Fact(OrderLineFacts.Receipt, matched.ReceiptNo, receiptStream),
                Fact(OrderLineFacts.ReceiptLine, OrderRules.Number(matched.LineNo), receiptStream),
            ];
            if (orderNo is not null)
            {
                facts.Add(Fact(OrderLineFacts.Order, orderNo, OrderStreams.PurchaseOrder(company, orderNo)));
            }

            facts.Add(Fact(OrderLineFacts.Cleared, OrderRules.Number(matched.Cleared), receiptStream));
            facts.Add(Fact(OrderLineFacts.Difference, OrderRules.Number(matched.Difference), receiptStream));
            return facts;
        }

        // A matched sales document: its COGS line of the shipment lines it took or gave back (O2).
        {
            var mine = SalesTakes(events).Where(t => t.Line.CogsAccount == line.Account && t.Line.Dimensions.DimensionSetId == line.Dimensions.DimensionSetId).ToArray();
            if (mine.Length > 0)
            {
                var shipmentStream = OrderStreams.SalesShipment(company, mine[0].ShipmentNo);
                List<ExplainFact> facts = [Fact(OrderLineFacts.Invoice, mine[0].InvoiceNo, SalesStreams.Invoice(company, mine[0].InvoiceNo))];

                // The shipment only when every take of the line is from it: a COGS line grouped over several shipments
                // names none rather than the first.
                if (mine.All(t => t.ShipmentNo == mine[0].ShipmentNo))
                {
                    facts.Add(Fact(OrderLineFacts.Shipment, mine[0].ShipmentNo, shipmentStream));
                }

                if (mine.Length == 1)
                {
                    facts.Add(Fact(OrderLineFacts.ShipmentLine, OrderRules.Number(mine[0].Line.LineNo), shipmentStream));
                    facts.Add(Fact(OrderLineFacts.Order, mine[0].OrderNo, OrderStreams.SalesOrder(company, mine[0].OrderNo)));
                    facts.Add(Fact(OrderLineFacts.OrderLine, OrderRules.Number(mine[0].Line.OrderLineNo), OrderStreams.SalesOrder(company, mine[0].OrderNo)));
                }

                return facts;
            }
        }

        return [];
    }

    /// <summary>The shipment lines a matched sales document took or gave back, with their shipment, order and invoice.</summary>
    private static IEnumerable<(string ShipmentNo, string OrderNo, string InvoiceNo, ShipmentInvoicedLine Line)> SalesTakes(IEnumerable<Event> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case SalesShipmentInvoiced i:
                    foreach (var l in i.Lines)
                    {
                        yield return (i.ShipmentNo, i.OrderNo, i.InvoiceNo, l);
                    }

                    break;
                case SalesShipmentInvoiceCredited c:
                    foreach (var l in c.Lines)
                    {
                        yield return (c.ShipmentNo, c.OrderNo, c.InvoiceNo, l);
                    }

                    break;
            }
        }
    }

    private static IEnumerable<ExplainFact> ReceiptFacts(CompanyId company, string receiptNo, string orderNo, PurchaseReceiptPostedLine[] lines, bool standard = false)
    {
        var receiptStream = OrderStreams.PurchaseReceipt(company, receiptNo);
        var orderStream = OrderStreams.PurchaseOrder(company, orderNo);
        yield return Fact(OrderLineFacts.Receipt, receiptNo, receiptStream);
        yield return Fact(OrderLineFacts.Order, orderNo, orderStream);
        if (lines.Length == 1)
        {
            yield return Fact(OrderLineFacts.OrderLine, OrderRules.Number(lines[0].OrderLineNo), orderStream);
            yield return Fact(OrderLineFacts.Quantity, OrderRules.Number(lines[0].Quantity), receiptStream);
            yield return Fact(OrderLineFacts.UnitPrice, OrderRules.Number(lines[0].UnitPrice), receiptStream);
            if (standard && lines[0].StandardCost is { } cost)
            {
                yield return Fact(OrderLineFacts.Standard, OrderRules.Number(cost), StandardCostStreams.StandardCost(company, lines[0].ItemNo));
            }
        }
    }

    /// <summary>The receipt lines a matched document took or gave back, with their receipt, order and invoice.</summary>
    private static IEnumerable<(string? ReceiptNo, string? OrderNo, string InvoiceNo, ReceiptInvoicedLine Line)> Shares(IEnumerable<Event> events)
    {
        foreach (var e in events)
        {
            switch (e)
            {
                case PurchaseReceiptInvoiced i:
                    foreach (var l in i.Lines)
                    {
                        yield return (i.ReceiptNo, i.OrderNo, i.InvoiceNo, l);
                    }

                    break;
                case PurchaseReceiptInvoiceCredited c:
                    foreach (var l in c.Lines)
                    {
                        yield return (c.ReceiptNo, c.OrderNo, c.InvoiceNo, l);
                    }

                    break;
            }
        }
    }

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(OrderLineFacts), code), value, source);
}
