using NewDay.Kernel;

namespace NewDay.Modules.Orders;

/// <summary>The pure folds of the sales order and shipment streams and the sales order invoiced row. Replaying the log rebuilds identical state.</summary>
internal static class SalesOrderFolds
{
    private static readonly string CreateName = OrderRules.Name<CreateSalesOrder>();
    private static readonly string ChangeName = OrderRules.Name<ChangeSalesOrder>();
    private static readonly string ReleaseName = OrderRules.Name<ReleaseSalesOrder>();
    private static readonly string CancelName = OrderRules.Name<CancelSalesOrder>();
    private static readonly string CloseName = OrderRules.Name<CloseSalesOrder>();
    private static readonly string ReopenName = OrderRules.Name<ReopenSalesOrder>();

    /// <summary>The sales order stream.</summary>
    public static SalesOrderState? Order(SalesOrderState? state, Event e)
    {
        if (e is SalesOrderCreated created)
        {
            return new SalesOrderState(
                created.No,
                created.CustomerId,
                created.OrderDate,
                created.Currency,
                created.LocationCode,
                created.RequestedDate,
                created.CustomerReference,
                SalesOrderStatus.Draft,
                1,
                null,
                false,
                false,
                created.Lines.Count == 0 ? 1 : created.Lines.Max(l => l.LineNo) + 1,
                created.NetTotal,
                [.. created.Lines.Select(l => new SalesOrderLineState(l, 0m, 0m))],
                [],
                [new SalesOrderVersion(1, CreateName, created.Actor, created.NetTotal, created.Lines)]);
        }

        if (state is null)
        {
            return state;
        }

        switch (e)
        {
            case SalesOrderChanged c:
            {
                var shipped = state.Lines.ToDictionary(l => l.Line.LineNo, l => l.Shipped);
                var version = state.Version + 1;
                return state with
                {
                    CustomerId = c.CustomerId,
                    OrderDate = c.OrderDate,
                    Currency = c.Currency,
                    LocationCode = c.LocationCode,
                    RequestedDate = c.RequestedDate,
                    CustomerReference = c.CustomerReference,
                    Version = version,
                    ChangedSinceRelease = state.ReleasedVersion is not null,
                    NextLineNo = Math.Max(state.NextLineNo, c.Lines.Count == 0 ? 0 : c.Lines.Max(l => l.LineNo) + 1),
                    NetTotal = c.NetTotal,
                    Lines = [.. c.Lines.Select(l => new SalesOrderLineState(l, shipped.GetValueOrDefault(l.LineNo), 0m))],
                    Versions = [.. state.Versions, new SalesOrderVersion(version, ChangeName, c.Actor, c.NetTotal, c.Lines)],
                };
            }

            case SalesOrderReleased r:
                return Next(state, ReleaseName, r.Actor) with { Status = SalesOrderStatus.Released, ReleasedVersion = r.ReleasedVersion, ChangedSinceRelease = false };

            case SalesOrderCancelled x:
                return Next(state, CancelName, x.Actor) with { Status = SalesOrderStatus.Cancelled };

            case SalesOrderClosed x:
                return Next(state, CloseName, x.Actor) with
                {
                    Status = SalesOrderStatus.Closed,
                    Lines = [.. state.Lines.Select(l => l with { ClosedQuantity = Math.Max(0m, l.Line.Quantity - l.Shipped) })],
                };

            case SalesOrderReopened x:
                return Next(state, ReopenName, x.Actor) with
                {
                    Status = SalesOrderStatus.Released,
                    Lines = [.. state.Lines.Select(l => l with { ClosedQuantity = 0m })],
                };

            case SalesOrderShipped s:
                return state with
                {
                    EverShipped = true,
                    Shipments = [.. state.Shipments, s.ShipmentNo],
                    Lines = Add(state, s.Lines, 1m),
                };

            case SalesOrderShipmentReversed r:
                return state with { Lines = Add(state, r.Lines, -1m) };

            default:
                return state;
        }
    }

    private static SalesOrderState Next(SalesOrderState state, string command, Actor actor)
    {
        var version = state.Version + 1;
        return state with
        {
            Version = version,
            Versions = [.. state.Versions, new SalesOrderVersion(version, command, actor, state.NetTotal, [.. state.Lines.Select(l => l.Line)])],
        };
    }

    /// <summary>Adds shipped quantities (a reversal's taken back by their absolute value).</summary>
    private static IReadOnlyList<SalesOrderLineState> Add(SalesOrderState state, IReadOnlyList<OrderLineQuantity> quantities, decimal sign) =>
        [.. state.Lines.Select(l =>
        {
            var moved = quantities.Where(q => q.LineNo == l.Line.LineNo).Sum(q => Math.Abs(q.Quantity));
            return moved == 0m ? l : l with { Shipped = l.Shipped + (sign * moved) };
        })];

    /// <summary>The sales shipment stream: lines, what is not yet invoiced, and the reversal.</summary>
    public static SalesShipmentState? Shipment(SalesShipmentState? state, Event e)
    {
        if (e is SalesShipmentPosted p)
        {
            return new SalesShipmentState(p.No, p.OrderNo, p.CustomerId, p.PostingDate, p.Currency, null, [.. p.Lines.Select(l => new SalesShipmentLineState(l, l.Quantity, l.Value, []))]);
        }

        if (state is null)
        {
            return state;
        }

        switch (e)
        {
            case SalesShipmentReversed r:
                return state with { ReversedOn = r.PostingDate };

            case SalesShipmentReturnPosted r:
                return state with
                {
                    Returns = [.. state.Returns ?? [], r.ReturnReceiptNo],
                    Lines = Returned(state.Lines, r.Lines, 1m),
                };

            case SalesShipmentReturnReversed r:
                return state with
                {
                    Returns = [.. (state.Returns ?? []).Where(n => n != r.ReturnReceiptNo)],
                    Lines = Returned(state.Lines, r.Lines, -1m),
                };

            case SalesShipmentInvoiced i:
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
                                NotInvoicedValue = l.NotInvoicedValue - takes.Sum(t => t.Value),
                                Takes = [.. l.Takes, .. takes.Select(t => new ShipmentTake(i.InvoiceNo, t.Quantity, t.Value, t.CogsAccount, t.Dimensions))],
                            };
                    })],
                };

            case SalesShipmentInvoiceCredited c:
                return state with
                {
                    CreditBacks = [.. state.CreditBacks ?? [], .. c.Lines.GroupBy(l => (l.LineNo, l.CogsAccount, l.Dimensions)).Select(g => new ShipmentCreditBack(c.CreditMemoNo, g.Key.LineNo, g.Sum(l => l.Quantity), g.Key.CogsAccount, g.Key.Dimensions))],
                    Lines = [.. state.Lines.Select(l =>
                    {
                        var back = c.Lines.Where(t => t.LineNo == l.Line.LineNo).ToArray();
                        if (back.Length == 0)
                        {
                            return l;
                        }

                        // A partial credit memo (S4) leaves the invoice holding the rest: one take of what is left.
                        var held = l.Takes.Where(t => t.InvoiceNo == c.InvoiceNo).ToArray();
                        var quantity = held.Sum(t => t.Quantity) - back.Sum(t => t.Quantity);
                        var value = held.Sum(t => t.Value) - back.Sum(t => t.Value);
                        var others = l.Takes.Where(t => t.InvoiceNo != c.InvoiceNo);
                        return l with
                        {
                            NotInvoicedQuantity = l.NotInvoicedQuantity + back.Sum(t => t.Quantity),
                            NotInvoicedValue = l.NotInvoicedValue + back.Sum(t => t.Value),
                            Takes = quantity > 0m && held.Length > 0 ? [.. others, held[0] with { Quantity = quantity, Value = value }] : [.. others],
                        };
                    })],
                };

            default:
                return state;
        }
    }

    /// <summary>A customer return takes (sign 1) or its reversal gives back (sign −1) what it took of shipment lines.</summary>
    private static IReadOnlyList<SalesShipmentLineState> Returned(IReadOnlyList<SalesShipmentLineState> lines, IReadOnlyList<ShipmentReturnedLine> returned, decimal sign) =>
        [.. lines.Select(l =>
        {
            var taken = returned.Where(r => r.LineNo == l.Line.LineNo).ToArray();
            return taken.Length == 0
                ? l
                : l with
                {
                    Returned = l.Returned + (sign * taken.Sum(r => r.Quantity)),
                    ReturnedValue = l.ReturnedValue + (sign * taken.Sum(r => r.Value)),
                    NotInvoicedQuantity = l.NotInvoicedQuantity - (sign * taken.Sum(r => r.UninvoicedQuantity)),
                    NotInvoicedValue = l.NotInvoicedValue - (sign * taken.Sum(r => r.UninvoicedValue)),
                };
        })];

    /// <summary>The sales return stream: lines, what credit memos credited of them, and the reversal (O3).</summary>
    public static SalesReturnState? SalesReturn(SalesReturnState? state, Event e)
    {
        if (e is SalesReturnReceiptPosted p)
        {
            return new SalesReturnState(p.No, p.CustomerId, p.PostingDate, null, [.. p.Lines.Select(l => new SalesReturnLineState(l, 0m))]);
        }

        if (state is null)
        {
            return state;
        }

        return e switch
        {
            SalesReturnReceiptReversed r => state with { ReversedOn = r.PostingDate },
            SalesReturnReceiptCredited c => state with { Lines = Credited(state.Lines, c.CreditMemoNo, c.Lines, 1m) },
            SalesReturnReceiptCreditReversed c => state with { Lines = Credited(state.Lines, c.CreditMemoNo, c.Lines, -1m) },
            _ => state,
        };
    }

    private static IReadOnlyList<SalesReturnLineState> Credited(IReadOnlyList<SalesReturnLineState> lines, string memo, IReadOnlyList<ReturnLineQuantity> credited, decimal sign) =>
        [.. lines.Select(l =>
        {
            var quantity = credited.Where(c => c.LineNo == l.Line.LineNo).Sum(c => c.Quantity);
            if (quantity == 0m)
            {
                return l;
            }

            // A credit memo's credits on a line, net of its reversal; a fully reversed memo drops out.
            var credits = (l.Credits ?? []).ToList();
            var held = credits.Where(c => c.CreditMemoNo == memo).Sum(c => c.Quantity) + (sign * quantity);
            credits.RemoveAll(c => c.CreditMemoNo == memo);
            if (held != 0m)
            {
                credits.Add(new ReturnLineCredit(memo, held));
            }

            return l with { Credited = l.Credited + (sign * quantity), Credits = credits.Count == 0 ? null : credits };
        })];

    /// <summary>The invoiced row's key: the shipment's company and order.</summary>
    public static string? InvoicedKey(StreamId stream, Event e) => e switch
    {
        SalesShipmentInvoiced i => OrderStreams.InvoicedKey(OrderStreams.CompanyOf(stream), i.OrderNo),
        SalesShipmentInvoiceCredited c => OrderStreams.InvoicedKey(OrderStreams.CompanyOf(stream), c.OrderNo),
        _ => null,
    };

    /// <summary>What was invoiced per order line and per invoice: an invoice adds its quantities, a credit memo takes them back.</summary>
    public static SalesOrderInvoicedRow? Invoiced(SalesOrderInvoicedRow? row, SyncFoldInput input)
    {
        var (orderNo, invoiceNo, lines, sign) = input.Event switch
        {
            SalesShipmentInvoiced i => (i.OrderNo, i.InvoiceNo, i.Lines, 1m),
            SalesShipmentInvoiceCredited c => (c.OrderNo, c.InvoiceNo, c.Lines, -1m),
            _ => (null!, null!, (IReadOnlyList<ShipmentInvoicedLine>)[], 0m),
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

        var invoices = (row?.Invoices ?? []).ToList();
        var at = invoices.FindIndex(i => i.InvoiceNo == invoiceNo);
        var quantity = sign * lines.Sum(l => l.Quantity);
        if (at < 0)
        {
            invoices.Add(new OrderInvoiceQuantity(invoiceNo, quantity));
        }
        else
        {
            invoices[at] = invoices[at] with { Quantity = invoices[at].Quantity + quantity };
        }

        return new SalesOrderInvoicedRow(orderNo, [.. totals.OrderBy(t => t.Key).Select(t => new OrderLineQuantity(t.Key, t.Value))], invoices);
    }
}
