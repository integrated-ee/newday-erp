using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>The pure folds of the orders streams and rows. Replaying the log rebuilds identical state.</summary>
internal static class OrderFolds
{
    private static readonly string CreateName = OrderRules.Name<CreatePurchaseOrder>();
    private static readonly string ChangeName = OrderRules.Name<ChangePurchaseOrder>();
    private static readonly string IssueName = OrderRules.Name<IssuePurchaseOrder>();
    private static readonly string CancelName = OrderRules.Name<CancelPurchaseOrder>();
    private static readonly string CloseName = OrderRules.Name<ClosePurchaseOrder>();
    private static readonly string ReopenName = OrderRules.Name<ReopenPurchaseOrder>();

    /// <summary>The purchase order stream.</summary>
    public static PurchaseOrderState? Order(PurchaseOrderState? state, Event e)
    {
        switch (e)
        {
            case PurchaseOrderCreated c:
                return new PurchaseOrderState(
                    c.No,
                    c.VendorId,
                    c.OrderDate,
                    c.Currency,
                    c.LocationCode,
                    c.ExpectedDate,
                    c.VendorReference,
                    PurchaseOrderStatus.Draft,
                    1,
                    null,
                    false,
                    false,
                    c.Lines.Count == 0 ? 1 : c.Lines.Max(l => l.LineNo) + 1,
                    c.NetTotal,
                    [.. c.Lines.Select(l => new PurchaseOrderLineState(l, 0m, 0m))],
                    [],
                    [new PurchaseOrderVersion(1, CreateName, c.Actor, c.NetTotal, c.Lines)])
                {
                    SourceRef = c.SourceRef,
                };
        }

        if (state is null)
        {
            return state;
        }

        switch (e)
        {
            case PurchaseOrderChanged c:
            {
                var received = state.Lines.ToDictionary(l => l.Line.LineNo, l => l.Received);
                var version = state.Version + 1;
                return state with
                {
                    VendorId = c.VendorId,
                    OrderDate = c.OrderDate,
                    Currency = c.Currency,
                    LocationCode = c.LocationCode,
                    ExpectedDate = c.ExpectedDate,
                    VendorReference = c.VendorReference,
                    Version = version,
                    ChangedSinceIssue = state.IssuedVersion is not null,
                    NextLineNo = Math.Max(state.NextLineNo, c.Lines.Count == 0 ? 0 : c.Lines.Max(l => l.LineNo) + 1),
                    NetTotal = c.NetTotal,
                    Lines = [.. c.Lines.Select(l => new PurchaseOrderLineState(l, received.GetValueOrDefault(l.LineNo), 0m))],
                    Versions = [.. state.Versions, new PurchaseOrderVersion(version, ChangeName, c.Actor, c.NetTotal, c.Lines)],
                };
            }

            case PurchaseOrderIssued i:
                return Next(state, IssueName, i.Actor) with { Status = PurchaseOrderStatus.Issued, IssuedVersion = i.IssuedVersion, ChangedSinceIssue = false };

            case PurchaseOrderCancelled x:
                return Next(state, CancelName, x.Actor) with { Status = PurchaseOrderStatus.Cancelled };

            case PurchaseOrderClosed x:
            {
                var closed = Next(state, CloseName, x.Actor);
                return closed with
                {
                    Status = PurchaseOrderStatus.Closed,
                    Lines = [.. state.Lines.Select(l => l with { ClosedQuantity = Math.Max(0m, l.Line.Quantity - l.Received) })],
                };
            }

            case PurchaseOrderReopened x:
                return Next(state, ReopenName, x.Actor) with
                {
                    Status = PurchaseOrderStatus.Issued,
                    Lines = [.. state.Lines.Select(l => l with { ClosedQuantity = 0m })],
                };

            case PurchaseOrderReceived r:
                return state with
                {
                    EverReceived = true,
                    Receipts = [.. state.Receipts, r.ReceiptNo],
                    Lines = Add(state, r.Lines, 1m),
                };

            case PurchaseOrderReceiptReversed r:
                return state with { Lines = Add(state, r.Lines, -1m) };

            default:
                return state;
        }
    }

    private static PurchaseOrderState Next(PurchaseOrderState state, string command, Actor actor)
    {
        var version = state.Version + 1;
        return state with
        {
            Version = version,
            Versions = [.. state.Versions, new PurchaseOrderVersion(version, command, actor, state.NetTotal, [.. state.Lines.Select(l => l.Line)])],
        };
    }

    /// <summary>Adds received quantities (a reversal's taken back by their absolute value).</summary>
    private static IReadOnlyList<PurchaseOrderLineState> Add(PurchaseOrderState state, IReadOnlyList<OrderLineQuantity> quantities, decimal sign) =>
        [.. state.Lines.Select(l =>
        {
            var moved = quantities.Where(q => q.LineNo == l.Line.LineNo).Sum(q => Math.Abs(q.Quantity));
            return moved == 0m ? l : l with { Received = l.Received + (sign * moved) };
        })];

    /// <summary>The purchase receipt stream: lines, what is not yet invoiced, and the reversal.</summary>
    public static PurchaseReceiptState? Receipt(PurchaseReceiptState? state, Event e)
    {
        switch (e)
        {
            case PurchaseReceiptPosted p:
                return new PurchaseReceiptState(
                    p.No,
                    p.OrderNo,
                    p.VendorId,
                    p.PostingDate,
                    p.VendorDeliveryNote,
                    p.Opening,
                    p.Lines.Count > 0 ? p.Lines[0].Currency : "",
                    null,
                    [.. p.Lines.Select(l => new PurchaseReceiptLineState(l, l.Quantity, l.Value, []))]);
        }

        if (state is null)
        {
            return state;
        }

        switch (e)
        {
            case PurchaseReceiptReversed r:
                return state with { ReversedOn = r.PostingDate };

            case PurchaseReceiptReturnPosted r:
                return state with
                {
                    Returns = [.. state.Returns ?? [], r.ReturnShipmentNo],
                    Lines = Returned(state.Lines, r.Lines, 1m),
                };

            case PurchaseReceiptReturnReversed r:
                return state with
                {
                    Returns = [.. (state.Returns ?? []).Where(n => n != r.ReturnShipmentNo)],
                    Lines = Returned(state.Lines, r.Lines, -1m),
                };

            case PurchaseReceiptInvoiced i:
                return state with
                {
                    Lines = [.. state.Lines.Select(l =>
                    {
                        var takes = i.Lines.Where(t => t.LineNo == l.Line.LineNo).ToArray();
                        return takes.Length == 0
                            ? l
                            : l with
                            {
                                NotInvoicedQuantity = l.NotInvoicedQuantity - takes.Sum(t => t.Quantity),
                                NotInvoicedValue = l.NotInvoicedValue - takes.Sum(t => t.Cleared),
                                // A credit memo's reversal takes back only the kept units; the returned units' A it credited
                                // again is not theirs (review MJ1). The returned units the memo left out count as returned
                                // again, and the take remembers it left them out (#593), so a take of no kept units that left
                                // returned units out is recorded too; a take of nothing records no take.
                                Takes = [.. l.Takes, .. takes.Where(t => t.Quantity != 0m || t.ReturnedQuantity != 0m).Select(t => new ReceiptTake(i.InvoiceNo, t.Quantity, t.Cleared, t.Amount - t.ReturnedValue, t.Difference, t.Share, t.Rule, t.ReturnedQuantity, t.ReturnedValue, t.ReturnedCleared))],
                                ReturnedInvoicedQuantity = l.ReturnedInvoicedQuantity + takes.Sum(t => t.ReturnedQuantity),
                                ReturnedInvoicedValue = l.ReturnedInvoicedValue + takes.Sum(t => t.ReturnedValue),
                            };
                    })],
                };

            case PurchaseReceiptCharged charged:
                return state with
                {
                    Lines = [.. state.Lines.Select(l => l.Line.LineNo == charged.LineNo ? l with { Charges = [.. l.Charges ?? [], new ReceiptCharge(charged.DocumentNo, charged.Amount, charged.Rule)] } : l)],
                };

            case PurchaseReceiptInvoiceCredited c:
                return state with
                {
                    CreditBacks = [.. state.CreditBacks ?? [], .. c.Lines.Select(t => new ReceiptCreditBack(c.CreditMemoNo, t.LineNo, t.Quantity, t.Amount, t.Share, t.ReturnedQuantity, t.ReturnedValue, t.Rule, t.ReturnedCleared))],
                    Lines = [.. state.Lines.Select(l =>
                    {
                        var back = c.Lines.Where(t => t.LineNo == l.Line.LineNo).ToArray();
                        return back.Length == 0
                            ? l
                            : l with
                            {
                                NotInvoicedQuantity = l.NotInvoicedQuantity + back.Sum(t => t.Quantity),
                                NotInvoicedValue = l.NotInvoicedValue + back.Sum(t => t.Cleared),
                                Takes = [.. l.Takes.Where(t => t.InvoiceNo != c.InvoiceNo)],
                                ReturnedInvoicedQuantity = l.ReturnedInvoicedQuantity - back.Sum(t => t.ReturnedQuantity),
                                ReturnedInvoicedValue = l.ReturnedInvoicedValue - back.Sum(t => t.ReturnedValue),
                            };
                    })],
                };

            default:
                return state;
        }
    }

    /// <summary>A return takes (sign 1) or its reversal gives back (sign −1) what it took of receipt lines.</summary>
    private static IReadOnlyList<PurchaseReceiptLineState> Returned(IReadOnlyList<PurchaseReceiptLineState> lines, IReadOnlyList<ReceiptReturnedLine> returned, decimal sign) =>
        [.. lines.Select(l =>
        {
            var taken = returned.Where(r => r.LineNo == l.Line.LineNo).ToArray();
            return taken.Length == 0
                ? l
                : l with
                {
                    Returned = l.Returned + (sign * taken.Sum(r => r.Quantity)),
                    NotInvoicedQuantity = l.NotInvoicedQuantity - (sign * taken.Sum(r => r.UninvoicedQuantity)),
                    NotInvoicedValue = l.NotInvoicedValue - (sign * taken.Sum(r => r.UninvoicedValue)),
                    ReturnedInvoicedQuantity = l.ReturnedInvoicedQuantity + (sign * taken.Sum(r => r.InvoicedQuantity)),
                    ReturnedInvoicedValue = l.ReturnedInvoicedValue + (sign * taken.Sum(r => r.InvoicedValue)),
                };
        })];

    /// <summary>The purchase return stream: lines, what the vendor has not credited, and the reversal (O3).</summary>
    public static PurchaseReturnState? PurchaseReturn(PurchaseReturnState? state, Event e)
    {
        switch (e)
        {
            case PurchaseReturnShipmentPosted p:
                return new PurchaseReturnState(p.No, p.VendorId, p.PostingDate, null, [.. p.Lines.Select(l => new PurchaseReturnLineState(l, l.InvoicedQuantity, l.InvoicedValue, []))]);
        }

        if (state is null)
        {
            return state;
        }

        switch (e)
        {
            case PurchaseReturnShipmentReversed r:
                return state with { ReversedOn = r.PostingDate };

            case PurchaseReturnShipmentCredited c:
                return state with
                {
                    Lines = [.. state.Lines.Select(l =>
                    {
                        var credits = c.Lines.Where(t => t.LineNo == l.Line.LineNo).ToArray();
                        return credits.Length == 0
                            ? l
                            : l with
                            {
                                NotCreditedQuantity = l.NotCreditedQuantity - credits.Sum(t => t.Quantity),
                                NotCreditedValue = l.NotCreditedValue - credits.Sum(t => t.Cleared),
                                Credits = [.. l.Credits, .. credits.Select(t => new ReturnCredit(c.CreditMemoNo, t.Quantity, t.Cleared, t.Amount, t.Difference))],
                            };
                    })],
                };

            case PurchaseReturnShipmentCreditReversed c:
                return state with
                {
                    Lines = [.. state.Lines.Select(l =>
                    {
                        var back = c.Lines.Where(t => t.LineNo == l.Line.LineNo).ToArray();
                        return back.Length == 0
                            ? l
                            : l with
                            {
                                NotCreditedQuantity = l.NotCreditedQuantity + back.Sum(t => t.Quantity),
                                NotCreditedValue = l.NotCreditedValue + back.Sum(t => t.Cleared),
                                Credits = [.. l.Credits.Where(t => t.CreditMemoNo != c.CreditMemoNo)],
                            };
                    })],
                };

            default:
                return state;
        }
    }

    /// <summary>The invoiced row's key: the receipt's company and order.</summary>
    public static string? InvoicedKey(StreamId stream, Event e) => e switch
    {
        PurchaseReceiptInvoiced i => OrderStreams.InvoicedKey(OrderStreams.CompanyOf(stream), i.OrderNo),
        PurchaseReceiptInvoiceCredited c => OrderStreams.InvoicedKey(OrderStreams.CompanyOf(stream), c.OrderNo),
        _ => null,
    };

    /// <summary>What was invoiced per order line: an invoice adds its quantities, a credit memo takes them back.</summary>
    public static PurchaseOrderInvoicedRow? Invoiced(PurchaseOrderInvoicedRow? row, SyncFoldInput input)
    {
        var (orderNo, lines, sign) = input.Event switch
        {
            PurchaseReceiptInvoiced i => (i.OrderNo, i.Lines, 1m),
            PurchaseReceiptInvoiceCredited c => (c.OrderNo, c.Lines, -1m),
            _ => (null!, (IReadOnlyList<ReceiptInvoicedLine>)[], 0m),
        };
        if (sign == 0m)
        {
            return row;
        }

        var totals = (row?.Lines ?? []).ToDictionary(l => l.LineNo, l => l.Quantity);
        foreach (var line in lines)
        {
            totals[line.OrderLineNo] = totals.GetValueOrDefault(line.OrderLineNo) + (sign * line.Quantity);
        }

        return new PurchaseOrderInvoicedRow(orderNo, [.. totals.OrderBy(t => t.Key).Select(t => new OrderLineQuantity(t.Key, t.Value))]);
    }
}
