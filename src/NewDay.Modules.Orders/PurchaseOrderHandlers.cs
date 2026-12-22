using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>
/// Purchase orders (docs/specs/orders.md §2): create, change, issue, cancel, close and reopen. An order posts nothing;
/// its version counts the order commands, and the lines keep what was received against them.
/// </summary>
internal static class PurchaseOrderHandlers
{
    /// <summary>The longest <c>sourceRef</c> (docs/specs/planning.md PE33).</summary>
    private const int MaxSourceRef = 50;

    public static Decision Create(CreatePurchaseOrder c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        OrderRules.PrefetchOrder(PurchaseStreams.Vendor(company, c.VendorId), c.LocationCode, (c.Lines ?? []).Select(l => l?.ItemNo), reads);
        OrderRules.Vendor(company, c.VendorId, "vendorId", reads, errors);
        var currency = string.IsNullOrWhiteSpace(c.Currency) ? accounting.Code : c.Currency.Trim();
        var decimals = OrderRules.CurrencyDecimals(company, currency, accounting, reads);
        if (decimals is null)
        {
            errors.Add(OrderRules.CurrencyNotFound(currency, "currency"));
        }

        OrderRules.Location(company, c.LocationCode, "locationCode", reads, errors);
        if (c.SourceRef is { Length: > MaxSourceRef })
        {
            errors.Add(new TypedError(
                OrderErrors.SourceRefInvalid,
                $"The source can be at most {MaxSourceRef} characters.",
                "sourceRef",
                "max-length",
                new SuggestedCommand(OrderRules.Name<CreatePurchaseOrder>(), $"Create the order with a source of at most {MaxSourceRef} characters, or without one."),
                ErrorArgs.Of(("max", "50"))));
        }

        var registrations = new List<EmittedEvent>();
        var lines = Lines(company, c.Lines, c.LocationCode, decimals ?? 2, null, 1, reads, errors, registrations);
        if (lines is not null && errors.Count == 0)
        {
            Link(c.VendorId, c.Lines!, null, false, reads, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var actor = reads.Context.Actor;
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, OrderNumberSeries.PurchaseOrderKind, OrderNumberSeries.PurchaseOrder, OrderRules.Name<CreatePurchaseOrder>(), c.OrderDate, null, PurchaseStreams.Party(c.VendorId), c.LocationCode, currency));
        return Decision.WithNumber(series, no =>
        {
            var decision = Decision.None;
            foreach (var registration in registrations)
            {
                decision = decision.AndEmit(registration.Stream, registration.Event);
            }

            return decision.AndEmit(
                OrderStreams.PurchaseOrder(company, no.Value),
                new PurchaseOrderCreated(no.Value, c.VendorId, c.OrderDate, currency, c.LocationCode, c.ExpectedDate, Blank(c.VendorReference), lines!, lines!.Sum(l => l.Amount), actor)
                {
                    SourceRef = Blank(c.SourceRef),
                });
        });
    }

    public static Decision Change(ChangePurchaseOrder c, IReadContext reads)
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
        }

        if (c.ExpectedVersion is { } expected && expected != order.Version)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.OrderVersionConflict,
                $"The order is at version {order.Version}; reload it and change it again.",
                "expectedVersion",
                "order-version-current",
                args: ErrorArgs.Of(("version", OrderRules.Number(order.Version)))));
        }

        var errors = new List<TypedError>();
        var vendor = c.VendorId ?? order.VendorId;
        if (vendor != order.VendorId)
        {
            if (order.EverReceived)
            {
                errors.Add(new TypedError(OrderErrors.OrderVendorLocked, "The order has receipts; its vendor cannot change.", "vendorId", "order-vendor-fixed-after-receipt"));
            }
            else
            {
                OrderRules.Vendor(company, vendor, "vendorId", reads, errors);
            }
        }

        var currency = string.IsNullOrWhiteSpace(c.Currency) ? order.Currency : c.Currency.Trim();
        int? decimals = 2;
        if (currency != order.Currency && order.EverReceived)
        {
            errors.Add(new TypedError(OrderErrors.OrderCurrencyLocked, "The order has receipts; its currency cannot change.", "currency", "order-currency-fixed-after-receipt"));
        }
        else
        {
            decimals = OrderRules.CurrencyDecimals(company, currency, accounting, reads);
            if (decimals is null)
            {
                errors.Add(OrderRules.CurrencyNotFound(currency, "currency"));
            }
        }

        var location = c.LocationCode ?? order.LocationCode;
        if (location != order.LocationCode)
        {
            OrderRules.Location(company, location, "locationCode", reads, errors);
        }

        // Lines with receipts stay, with their item and location, and keep at least what was received.
        var registrations = new List<EmittedEvent>();
        var lines = Lines(company, c.Lines, location, decimals ?? 2, order, order.NextLineNo, reads, errors, registrations);
        if (c.Lines is not null)
        {
            var kept = c.Lines.Where(l => l?.LineNo is not null).Select(l => l!.LineNo!.Value).ToHashSet();
            foreach (var held in order.Lines.Where(l => l.Received != 0m && !kept.Contains(l.Line.LineNo)))
            {
                errors.Add(new TypedError(
                    OrderErrors.OrderLineHasReceipts,
                    $"Line {held.Line.LineNo} has receipts and cannot be removed.",
                    "lines",
                    "order-line-with-receipts-stays",
                    args: ErrorArgs.Of(("lineNo", OrderRules.Number(held.Line.LineNo)))));
            }
        }

        if (lines is not null && errors.Count == 0)
        {
            Link(vendor, c.Lines!, order, vendor != order.VendorId, reads, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var decision = Decision.None;
        foreach (var registration in registrations)
        {
            decision = decision.AndEmit(registration.Stream, registration.Event);
        }

        return decision.AndEmit(
            OrderStreams.PurchaseOrder(company, order.No),
            new PurchaseOrderChanged(
                order.No,
                vendor,
                c.OrderDate ?? order.OrderDate,
                currency,
                location,
                c.ExpectedDate ?? order.ExpectedDate,
                c.VendorReference is null ? order.VendorReference : Blank(c.VendorReference),
                lines!,
                lines!.Sum(l => l.Amount),
                reads.Context.Actor));
    }

    public static Decision Issue(IssuePurchaseOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.Status == PurchaseOrderStatus.Closed)
        {
            return Decision.Refuse(OrderRules.OrderClosed(order.No));
        }

        if (order.Status == PurchaseOrderStatus.Issued && !order.ChangedSinceIssue)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.OrderAlreadyIssued,
                $"Order {order.No} is already issued and has not changed since.",
                "orderNo",
                "order-issued-once-per-version",
                args: ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.PurchaseOrder(reads.Context.Company, order.No), new PurchaseOrderIssued(order.No, order.Version + 1, reads.Context.Actor));
    }

    public static Decision Cancel(CancelPurchaseOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.EverReceived)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.OrderHasReceipts,
                $"Order {order.No} has receipts, so it cannot be cancelled.",
                "orderNo",
                "order-cancelled-only-without-receipts",
                new SuggestedCommand(OrderRules.Name<ClosePurchaseOrder>(), $"Close order {order.No} instead."),
                ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.PurchaseOrder(reads.Context.Company, order.No), new PurchaseOrderCancelled(order.No, reads.Context.Actor));
    }

    public static Decision Close(ClosePurchaseOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.Status == PurchaseOrderStatus.Closed)
        {
            return Decision.Refuse(OrderRules.OrderClosed(order.No));
        }

        // Review M2: a draft was never sent to the vendor, so nothing is expected; it is cancelled, not closed.
        if (order.Status == PurchaseOrderStatus.Draft)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.OrderNotIssued,
                $"Order {order.No} is a draft; cancel it instead of closing it.",
                "orderNo",
                "order-closed-only-when-issued",
                new SuggestedCommand(OrderRules.Name<CancelPurchaseOrder>(), $"Cancel order {order.No}."),
                ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.PurchaseOrder(reads.Context.Company, order.No), new PurchaseOrderClosed(order.No, reads.Context.Actor));
    }

    public static Decision Reopen(ReopenPurchaseOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.Status != PurchaseOrderStatus.Closed)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.OrderNotClosed,
                $"Order {order.No} is not closed.",
                "orderNo",
                "order-reopened-only-when-closed",
                args: ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.PurchaseOrder(reads.Context.Company, order.No), new PurchaseOrderReopened(order.No, reads.Context.Actor));
    }

    /// <summary>An existing order that is not cancelled, or the refusal.</summary>
    private static (PurchaseOrderState? Order, Decision? Refusal) Load(string orderNo, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is null)
        {
            return (null, Decision.Refuse(OrderRules.CompanyNotFound()));
        }

        var order = OrderRules.Order(reads.Context.Company, orderNo, reads);
        if (order is null)
        {
            return (null, Decision.Refuse(OrderRules.OrderNotFound(orderNo)));
        }

        return order.Status == PurchaseOrderStatus.Cancelled ? (null, Decision.Refuse(OrderRules.OrderCancelled(order.No))) : (order, null);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Asks <see cref="OrderSlots.SubcontractLink"/> about the subcontract lines (docs/specs/manufacturing.md M4, erratum
    /// E44): on a create every one; on a change those added or relinked, and every one for the vendor when it changes.
    /// Without a provider each is refused <c>purchase.subcontract-unavailable</c> on its kind.
    /// </summary>
    private static void Link(Guid vendor, IReadOnlyList<PurchaseOrderLineInput> input, PurchaseOrderState? order, bool vendorChanged, IReadContext reads, List<TypedError> errors)
    {
        var lines = new List<SubcontractLinkLine>();
        for (var i = 0; i < input.Count; i++)
        {
            if (input[i] is not { Kind: PurchaseOrderLineKind.Subcontract, ProductionOrderNo: { } named, OperationNo: { } operation } line
                || string.IsNullOrWhiteSpace(named))
            {
                continue;
            }

            // Stored trimmed (Subcontract below), so linked and compared trimmed. A line whose order, operation, quantity or
            // price changed is checked in full (review minor 3); an unchanged one only for a new vendor.
            var productionOrder = named.Trim();
            var existing = order is not null && line.LineNo is { } lineNo ? order.Line(lineNo)?.Line : null;
            var same = existing is { Kind: PurchaseOrderLineKind.Subcontract }
                && existing.ProductionOrderNo == productionOrder
                && existing.OperationNo == operation
                && existing.Quantity == line.Quantity
                && existing.UnitPrice == line.UnitPrice;
            if (same && !vendorChanged)
            {
                continue;
            }

            lines.Add(new SubcontractLinkLine(i, productionOrder, operation, VendorOnly: same));
        }

        if (lines.Count == 0)
        {
            return;
        }

        var answer = reads.Provide(OrderSlots.SubcontractLink, new SubcontractLinkRequest(vendor, SubcontractLinkPurpose.OrderLines, default, lines));
        if (answer is null)
        {
            errors.AddRange(lines.Select(l => SubcontractUnavailable(l.Index)));
            return;
        }

        errors.AddRange(answer.Errors);
    }

    /// <summary>The refusal of a subcontract line on a system without Manufacturing.</summary>
    internal static TypedError SubcontractUnavailable(int index) => new(
        OrderErrors.SubcontractUnavailable,
        "Subcontract lines need the manufacturing module, which this system does not have.",
        OrderRules.At(index, "kind"),
        "subcontract-needs-manufacturing");

    /// <summary>
    /// The checked lines of a create or change: new lines (no line number) are numbered from <paramref name="next"/>; on a
    /// change, a numbered line must exist, and a line with receipts keeps its item, location and at least what was received.
    /// </summary>
    private static List<PurchaseOrderLine>? Lines(
        CompanyId company,
        IReadOnlyList<PurchaseOrderLineInput>? input,
        string headerLocation,
        int decimals,
        PurchaseOrderState? order,
        int next,
        IReadContext reads,
        List<TypedError> errors,
        List<EmittedEvent> registrations)
    {
        if (input is null || input.Count == 0)
        {
            errors.Add(new TypedError(OrderErrors.OrderNoLines, "The order needs at least one line.", "lines", "order-has-lines"));
            return null;
        }

        if (input.Count > OrderRules.MaxLines)
        {
            errors.Add(new TypedError(OrderErrors.OrderTooManyLines, "An order has at most 500 lines.", "lines", "order-at-most-500-lines", args: ErrorArgs.Of(("max", OrderRules.Number(OrderRules.MaxLines)))));
            return null;
        }

        var lines = new List<PurchaseOrderLine>();
        var seen = new HashSet<int>();
        var count = errors.Count;
        for (var i = 0; i < input.Count; i++)
        {
            var line = input[i];
            if (line is null)
            {
                errors.Add(new TypedError(OrderErrors.OrderQuantityInvalid, "The line is missing.", OrderRules.At(i, "quantity"), "order-line-present"));
                continue;
            }

            PurchaseOrderLineState? existing = null;
            int lineNo;
            if (order is not null && line.LineNo is { } given)
            {
                existing = order.Line(given);
                if (existing is null || !seen.Add(given))
                {
                    errors.Add(new TypedError(
                        OrderErrors.OrderLineNotFound,
                        $"The order has no line {given}.",
                        OrderRules.At(i, "lineNo"),
                        "order-line-exists",
                        args: ErrorArgs.Of(("lineNo", OrderRules.Number(given)))));
                    continue;
                }

                lineNo = given;
            }
            else
            {
                lineNo = next++;
            }

            if (line.Kind == PurchaseOrderLineKind.Subcontract || existing?.Line.Kind == PurchaseOrderLineKind.Subcontract)
            {
                if (Subcontract(company, line, i, lineNo, existing, decimals, reads, errors, registrations) is { } subcontract)
                {
                    lines.Add(subcontract);
                }

                continue;
            }

            if (string.IsNullOrWhiteSpace(line.ItemNo))
            {
                errors.Add(new TypedError(
                    OrderErrors.OrderLineItemRequired,
                    "An item line names its item.",
                    OrderRules.At(i, "itemNo"),
                    "item-line-names-item",
                    new SuggestedCommand(OrderRules.Name<CreatePurchaseOrder>(), "Give the item, or make the line a subcontract line (kind subcontract).")));
                continue;
            }

            var location = string.IsNullOrWhiteSpace(line.LocationCode) ? headerLocation : line.LocationCode;
            if (existing is { Received: not 0m } held)
            {
                if (line.ItemNo != held.Line.ItemNo)
                {
                    errors.Add(Locked(held, OrderRules.At(i, "itemNo")));
                }

                if (location != held.Line.LocationCode)
                {
                    errors.Add(Locked(held, OrderRules.At(i, "locationCode")));
                }

                if (line.Quantity < held.Received)
                {
                    errors.Add(new TypedError(
                        OrderErrors.OrderQuantityBelowReceived,
                        $"Line {lineNo} has {OrderRules.Number(held.Received)} received; the quantity cannot be less.",
                        OrderRules.At(i, "quantity"),
                        "order-quantity-at-least-received",
                        args: ErrorArgs.Of(("lineNo", OrderRules.Number(lineNo)), ("received", OrderRules.Number(held.Received)))));
                }
            }

            var item = OrderRules.Item(company, line.ItemNo, OrderRules.At(i, "itemNo"), reads, errors);
            if (!string.IsNullOrWhiteSpace(line.LocationCode))
            {
                OrderRules.Location(company, location, OrderRules.At(i, "locationCode"), reads, errors);
            }

            var whole = item?.Tracking is ItemTracking.Serial;
            if (line.Quantity <= 0 || OrderRules.DecimalsOf(line.Quantity) > OrderRules.Decimals6 || (whole && line.Quantity != decimal.Truncate(line.Quantity)))
            {
                errors.Add(new TypedError(
                    OrderErrors.OrderQuantityInvalid,
                    "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.",
                    OrderRules.At(i, "quantity"),
                    "order-quantity-valid"));
            }

            if (line.UnitPrice is not { } price)
            {
                errors.Add(OrderPriceErrors.PurchasePriceRequired(i, line.ItemNo, location, line.PriceRule));
                continue;
            }

            if (price < 0 || OrderRules.DecimalsOf(price) > OrderRules.Decimals6)
            {
                errors.Add(new TypedError(
                    OrderErrors.OrderUnitPriceInvalid,
                    "The unit price must be 0 or more with at most 6 decimals.",
                    OrderRules.At(i, "unitPrice"),
                    "order-unit-price-valid"));
            }

            var values = line.Dimensions ?? [];
            var dimensions = DimensionSets.Resolve(company, values, OrderRules.At(i, "dimensions"), reads);
            errors.AddRange(dimensions.Errors);
            if (dimensions.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
            {
                registrations.Add(registration);
            }

            if (errors.Count > count || item is null || dimensions.Dimensions is null)
            {
                continue;
            }

            var description = string.IsNullOrWhiteSpace(line.Description) ? item.Description : line.Description.Trim();
            lines.Add(new PurchaseOrderLine(
                lineNo,
                item.No,
                location,
                description,
                line.Quantity,
                price,
                OrderRules.Round(line.Quantity * price, decimals),
                line.ExpectedDate,
                [.. values],
                dimensions.Dimensions)
            {
                PriceRule = line.PriceRule,
            });
        }

        return errors.Count > count ? null : lines;
    }

    /// <summary>
    /// A subcontract line (docs/specs/manufacturing.md M4, erratum E51): a production order and an operation, no item and
    /// no location; quantity and unit price as any line. A line with receipts keeps its kind, order and operation.
    /// </summary>
    private static PurchaseOrderLine? Subcontract(
        CompanyId company,
        PurchaseOrderLineInput line,
        int i,
        int lineNo,
        PurchaseOrderLineState? existing,
        int decimals,
        IReadContext reads,
        List<TypedError> errors,
        List<EmittedEvent> registrations)
    {
        var count = errors.Count;
        if (existing is { Received: not 0m } held
            && (line.Kind != held.Line.Kind || line.ProductionOrderNo != held.Line.ProductionOrderNo || line.OperationNo != held.Line.OperationNo))
        {
            errors.Add(Locked(held, OrderRules.At(i, line.Kind != held.Line.Kind ? "kind" : "productionOrderNo")));
        }

        if (line.Kind != PurchaseOrderLineKind.Subcontract)
        {
            // An item line in place of a subcontract line: the kind is fixed. A line with receipts is already refused as
            // locked above; one without gets the kind refusal here.
            if (existing is { Received: not 0m })
            {
                return null;
            }

            errors.Add(new TypedError(
                OrderErrors.OrderLineLocked,
                $"Line {lineNo} is a subcontract line; add a new line for the item instead.",
                OrderRules.At(i, "kind"),
                "order-line-kind-fixed",
                args: ErrorArgs.Of(("lineNo", OrderRules.Number(lineNo)))));
            return null;
        }

        if (!string.IsNullOrWhiteSpace(line.ItemNo))
        {
            errors.Add(SubcontractExtra(i, "itemNo"));
        }

        if (!string.IsNullOrWhiteSpace(line.LocationCode))
        {
            errors.Add(SubcontractExtra(i, "locationCode"));
        }

        if (string.IsNullOrWhiteSpace(line.ProductionOrderNo))
        {
            errors.Add(SubcontractReference(i, "productionOrderNo"));
        }

        if (line.OperationNo is null)
        {
            errors.Add(SubcontractReference(i, "operationNo"));
        }

        if (line.Quantity <= 0 || OrderRules.DecimalsOf(line.Quantity) > OrderRules.Decimals6)
        {
            errors.Add(new TypedError(
                OrderErrors.OrderQuantityInvalid,
                "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.",
                OrderRules.At(i, "quantity"),
                "order-quantity-valid"));
        }

        if (existing is { Received: not 0m } kept && line.Quantity < kept.Received)
        {
            errors.Add(new TypedError(
                OrderErrors.OrderQuantityBelowReceived,
                $"Line {lineNo} has {OrderRules.Number(kept.Received)} received; the quantity cannot be less.",
                OrderRules.At(i, "quantity"),
                "order-quantity-at-least-received",
                args: ErrorArgs.Of(("lineNo", OrderRules.Number(lineNo)), ("received", OrderRules.Number(kept.Received)))));
        }

        if (line.UnitPrice is not { } price)
        {
            errors.Add(new TypedError(
                OrderErrors.SubcontractUnitPriceRequired,
                "Give the unit price of the subcontracted work.",
                OrderRules.At(i, "unitPrice"),
                "order-unit-price-given",
                args: ErrorArgs.Of(("order", line.ProductionOrderNo?.Trim()), ("operation", line.OperationNo is { } op ? OrderRules.Number(op) : null))));
            return null;
        }

        if (price < 0 || OrderRules.DecimalsOf(price) > OrderRules.Decimals6)
        {
            errors.Add(new TypedError(
                OrderErrors.OrderUnitPriceInvalid,
                "The unit price must be 0 or more with at most 6 decimals.",
                OrderRules.At(i, "unitPrice"),
                "order-unit-price-valid"));
        }

        var values = line.Dimensions ?? [];
        var dimensions = DimensionSets.Resolve(company, values, OrderRules.At(i, "dimensions"), reads);
        errors.AddRange(dimensions.Errors);
        if (dimensions.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
        {
            registrations.Add(registration);
        }

        if (errors.Count > count || dimensions.Dimensions is null)
        {
            return null;
        }

        var description = string.IsNullOrWhiteSpace(line.Description)
            ? $"{line.ProductionOrderNo} {OrderRules.Number(line.OperationNo!.Value)}"
            : line.Description.Trim();
        return new PurchaseOrderLine(
            lineNo,
            string.Empty,
            string.Empty,
            description,
            line.Quantity,
            price,
            OrderRules.Round(line.Quantity * price, decimals),
            line.ExpectedDate,
            [.. values],
            dimensions.Dimensions)
        {
            Kind = PurchaseOrderLineKind.Subcontract,
            ProductionOrderNo = line.ProductionOrderNo!.Trim(),
            OperationNo = line.OperationNo,
        };
    }

    private static TypedError SubcontractExtra(int index, string member) => new(
        OrderErrors.SubcontractLineItemNotAllowed,
        "A subcontract line names a production order and an operation, not an item or a location.",
        OrderRules.At(index, member),
        "subcontract-line-without-item",
        args: ErrorArgs.Of(("field", member)));

    private static TypedError SubcontractReference(int index, string member) => new(
        OrderErrors.SubcontractLineReferenceRequired,
        "A subcontract line names the production order and the operation it works on.",
        OrderRules.At(index, member),
        "subcontract-line-names-operation",
        args: ErrorArgs.Of(("field", member)));

    private static TypedError Locked(PurchaseOrderLineState held, string field) => new(
        OrderErrors.OrderLineLocked,
        $"Line {held.Line.LineNo} has receipts; its item and location cannot change.",
        field,
        "order-line-fixed-after-receipt",
        args: ErrorArgs.Of(("lineNo", OrderRules.Number(held.Line.LineNo))));
}
