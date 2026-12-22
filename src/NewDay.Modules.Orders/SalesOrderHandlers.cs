using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// Sales orders (docs/specs/orders.md, "Sales orders (O2)"): create, change, release, cancel, close and reopen, as purchase
/// orders with shipments in place of receipts. An order posts nothing; its version counts the order commands.
/// </summary>
internal static class SalesOrderHandlers
{
    public static Decision Create(CreateSalesOrder c, IReadContext reads)
    {
        OrderRules.PrefetchOrder(SalesStreams.Customer(reads.Context.Company, c.CustomerId), c.LocationCode, (c.Lines ?? []).Select(l => l?.ItemNo), reads);
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        Customer(company, c.CustomerId, "customerId", reads, errors);
        var currency = string.IsNullOrWhiteSpace(c.Currency) ? accounting.Code : c.Currency.Trim();
        var decimals = OrderRules.CurrencyDecimals(company, currency, accounting, reads);
        if (decimals is null)
        {
            errors.Add(OrderRules.CurrencyNotFound(currency, "currency"));
        }

        OrderRules.Location(company, c.LocationCode, "locationCode", reads, errors);
        var registrations = new List<EmittedEvent>();
        var lines = Lines(company, c.Lines, c.LocationCode, decimals ?? 2, null, 1, reads, errors, registrations);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var actor = reads.Context.Actor;
        var series = reads.SeriesFor(new NumberSeriesRequest(
            company, OrderNumberSeries.SalesOrderKind, OrderNumberSeries.SalesOrder, OrderRules.Name<CreateSalesOrder>(), c.OrderDate, null, SalesStreams.Party(c.CustomerId), c.LocationCode, currency));
        return Decision.WithNumber(series, no =>
        {
            var decision = Decision.None;
            foreach (var registration in registrations)
            {
                decision = decision.AndEmit(registration.Stream, registration.Event);
            }

            return decision.AndEmit(
                OrderStreams.SalesOrder(company, no.Value),
                new SalesOrderCreated(no.Value, c.CustomerId, c.OrderDate, currency, c.LocationCode, c.RequestedDate, Blank(c.CustomerReference), lines!, lines!.Sum(l => l.Amount), actor));
        });
    }

    public static Decision Change(ChangeSalesOrder c, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Decision.Refuse(OrderRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var order = Order(company, c.OrderNo, reads);
        if (order is null)
        {
            return Decision.Refuse(OrderNotFound(c.OrderNo));
        }

        switch (order.Status)
        {
            case SalesOrderStatus.Cancelled:
                return Decision.Refuse(OrderCancelled(order.No));
            case SalesOrderStatus.Closed:
                return Decision.Refuse(OrderClosed(order.No));
        }

        if (c.ExpectedVersion is { } expected && expected != order.Version)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.SalesOrderVersionConflict,
                $"The order is at version {order.Version}; reload it and change it again.",
                "expectedVersion",
                "order-version-current",
                args: ErrorArgs.Of(("version", OrderRules.Number(order.Version)))));
        }

        var errors = new List<TypedError>();
        var customer = c.CustomerId ?? order.CustomerId;
        if (customer != order.CustomerId)
        {
            // #194 O2 decision 1: what was ever shipped locks the customer, as receipts lock the vendor.
            if (order.EverShipped)
            {
                errors.Add(new TypedError(OrderErrors.SalesOrderCustomerLocked, "The order has shipments; its customer cannot change.", "customerId", "order-customer-fixed-after-shipment"));
            }
            else
            {
                Customer(company, customer, "customerId", reads, errors);
            }
        }

        var currency = string.IsNullOrWhiteSpace(c.Currency) ? order.Currency : c.Currency.Trim();
        int? decimals = 2;
        if (currency != order.Currency && order.EverShipped)
        {
            errors.Add(new TypedError(OrderErrors.SalesOrderCurrencyLocked, "The order has shipments; its currency cannot change.", "currency", "order-currency-fixed-after-shipment"));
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

        // Lines with shipments stay, with their item and location, and keep at least what was shipped.
        var registrations = new List<EmittedEvent>();
        var lines = Lines(company, c.Lines, location, decimals ?? 2, order, order.NextLineNo, reads, errors, registrations);
        if (c.Lines is not null)
        {
            var kept = c.Lines.Where(l => l?.LineNo is not null).Select(l => l!.LineNo!.Value).ToHashSet();
            foreach (var held in order.Lines.Where(l => l.Shipped != 0m && !kept.Contains(l.Line.LineNo)))
            {
                errors.Add(new TypedError(
                    OrderErrors.SalesOrderLineHasShipments,
                    $"Line {held.Line.LineNo} has shipments and cannot be removed.",
                    "lines",
                    "order-line-with-shipments-stays",
                    args: ErrorArgs.Of(("lineNo", OrderRules.Number(held.Line.LineNo)))));
            }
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
            OrderStreams.SalesOrder(company, order.No),
            new SalesOrderChanged(
                order.No,
                customer,
                c.OrderDate ?? order.OrderDate,
                currency,
                location,
                c.RequestedDate ?? order.RequestedDate,
                c.CustomerReference is null ? order.CustomerReference : Blank(c.CustomerReference),
                lines!,
                lines!.Sum(l => l.Amount),
                reads.Context.Actor));
    }

    public static Decision Release(ReleaseSalesOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.Status == SalesOrderStatus.Closed)
        {
            return Decision.Refuse(OrderClosed(order.No));
        }

        if (order.Status == SalesOrderStatus.Released && !order.ChangedSinceRelease)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.SalesOrderAlreadyReleased,
                $"Order {order.No} is already released and has not changed since.",
                "orderNo",
                "order-released-once-per-version",
                args: ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.SalesOrder(reads.Context.Company, order.No), new SalesOrderReleased(order.No, order.Version + 1, reads.Context.Actor));
    }

    public static Decision Cancel(CancelSalesOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.EverShipped)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.SalesOrderHasShipments,
                $"Order {order.No} has shipments, so it cannot be cancelled.",
                "orderNo",
                "order-cancelled-only-without-shipments",
                new SuggestedCommand(OrderRules.Name<CloseSalesOrder>(), $"Close order {order.No} instead."),
                ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.SalesOrder(reads.Context.Company, order.No), new SalesOrderCancelled(order.No, reads.Context.Actor));
    }

    public static Decision Close(CloseSalesOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.Status == SalesOrderStatus.Closed)
        {
            return Decision.Refuse(OrderClosed(order.No));
        }

        // #194 O2 decision 2: a draft was never confirmed to the customer; it is cancelled, not closed.
        if (order.Status == SalesOrderStatus.Draft)
        {
            return Decision.Refuse(NotReleased(order.No, $"Order {order.No} is a draft; cancel it instead of closing it.", OrderRules.Name<CancelSalesOrder>(), $"Cancel order {order.No}."));
        }

        return Decision.Emit(OrderStreams.SalesOrder(reads.Context.Company, order.No), new SalesOrderClosed(order.No, reads.Context.Actor));
    }

    public static Decision Reopen(ReopenSalesOrder c, IReadContext reads)
    {
        var (order, refusal) = Load(c.OrderNo, reads);
        if (refusal is not null)
        {
            return refusal;
        }

        if (order!.Status != SalesOrderStatus.Closed)
        {
            return Decision.Refuse(new TypedError(
                OrderErrors.SalesOrderNotClosed,
                $"Order {order.No} is not closed.",
                "orderNo",
                "order-reopened-only-when-closed",
                args: ErrorArgs.Of(("no", order.No))));
        }

        return Decision.Emit(OrderStreams.SalesOrder(reads.Context.Company, order.No), new SalesOrderReopened(order.No, reads.Context.Actor));
    }

    /// <summary>A sales order by number, a version read, or null.</summary>
    public static SalesOrderState? Order(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrWhiteSpace(no) ? null : reads.Get<SalesOrderState>(OrderStreams.SalesOrder(company, no));

    /// <summary>A customer that exists and is not blocked, or null with the refusal added.</summary>
    public static CustomerState? Customer(CompanyId company, Guid customerId, string field, IReadContext reads, List<TypedError> errors)
    {
        var customer = reads.Get<CustomerState>(SalesStreams.Customer(company, customerId));
        if (customer is null)
        {
            errors.Add(new TypedError(
                SalesErrors.CustomerNotFound,
                $"Customer {customerId:D} does not exist.",
                field,
                "customer-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCustomer))!, "Create the customer first.")));
            return null;
        }

        if (customer.Blocked)
        {
            errors.Add(new TypedError(SalesErrors.CustomerBlocked, $"Customer {customer.Name} is blocked.", field, "customer-not-blocked"));
            return null;
        }

        return customer;
    }

    public static TypedError OrderNotFound(string no) => new(
        OrderErrors.SalesOrderNotFound,
        $"There is no sales order {no}.",
        "orderNo",
        "order-exists",
        args: ErrorArgs.Of(("no", no)));

    public static TypedError OrderCancelled(string no) => new(OrderErrors.SalesOrderCancelled, $"Order {no} is cancelled.", "orderNo", "order-not-cancelled", args: ErrorArgs.Of(("no", no)));

    public static TypedError OrderClosed(string no) => new(
        OrderErrors.SalesOrderClosed,
        $"Order {no} is closed.",
        "orderNo",
        "order-not-closed",
        new SuggestedCommand(OrderRules.Name<ReopenSalesOrder>(), $"Reopen order {no}."),
        ErrorArgs.Of(("no", no)));

    public static TypedError NotReleased(string no, string message, string command, string why) => new(
        OrderErrors.SalesOrderNotReleased,
        message,
        "orderNo",
        "order-released",
        new SuggestedCommand(command, why),
        ErrorArgs.Of(("no", no)));

    /// <summary>An existing order that is not cancelled, or the refusal.</summary>
    private static (SalesOrderState? Order, Decision? Refusal) Load(string orderNo, IReadContext reads)
    {
        if (OrderRules.AccountingCurrency(reads) is null)
        {
            return (null, Decision.Refuse(OrderRules.CompanyNotFound()));
        }

        var order = Order(reads.Context.Company, orderNo, reads);
        if (order is null)
        {
            return (null, Decision.Refuse(OrderNotFound(orderNo)));
        }

        return order.Status == SalesOrderStatus.Cancelled ? (null, Decision.Refuse(OrderCancelled(order.No))) : (order, null);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// The checked lines of a create or change: new lines (no line number) are numbered from <paramref name="next"/>; on a
    /// change, a numbered line must exist, and a line with shipments keeps its item, location and at least what was shipped.
    /// </summary>
    private static List<SalesOrderLine>? Lines(
        CompanyId company,
        IReadOnlyList<SalesOrderLineInput>? input,
        string headerLocation,
        int decimals,
        SalesOrderState? order,
        int next,
        IReadContext reads,
        List<TypedError> errors,
        List<EmittedEvent> registrations)
    {
        if (input is null || input.Count == 0)
        {
            errors.Add(new TypedError(OrderErrors.SalesOrderNoLines, "The order needs at least one line.", "lines", "order-has-lines"));
            return null;
        }

        if (input.Count > OrderRules.MaxLines)
        {
            errors.Add(new TypedError(OrderErrors.SalesOrderTooManyLines, "An order has at most 500 lines.", "lines", "order-at-most-500-lines", args: ErrorArgs.Of(("max", OrderRules.Number(OrderRules.MaxLines)))));
            return null;
        }

        var lines = new List<SalesOrderLine>();
        var seen = new HashSet<int>();
        var count = errors.Count;
        for (var i = 0; i < input.Count; i++)
        {
            var line = input[i];
            if (line is null)
            {
                errors.Add(new TypedError(OrderErrors.SalesOrderQuantityInvalid, "The line is missing.", OrderRules.At(i, "quantity"), "order-line-present"));
                continue;
            }

            SalesOrderLineState? existing = null;
            int lineNo;
            if (order is not null && line.LineNo is { } given)
            {
                existing = order.Line(given);
                if (existing is null || !seen.Add(given))
                {
                    errors.Add(new TypedError(
                        OrderErrors.SalesOrderLineNotFound,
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

            var location = string.IsNullOrWhiteSpace(line.LocationCode) ? headerLocation : line.LocationCode;
            if (existing is { Shipped: not 0m } held)
            {
                if (line.ItemNo != held.Line.ItemNo)
                {
                    errors.Add(Locked(held, OrderRules.At(i, "itemNo")));
                }

                if (location != held.Line.LocationCode)
                {
                    errors.Add(Locked(held, OrderRules.At(i, "locationCode")));
                }

                if (line.Quantity < held.Shipped)
                {
                    errors.Add(new TypedError(
                        OrderErrors.SalesOrderQuantityBelowShipped,
                        $"Line {lineNo} has {OrderRules.Number(held.Shipped)} shipped; the quantity cannot be less.",
                        OrderRules.At(i, "quantity"),
                        "order-quantity-at-least-shipped",
                        args: ErrorArgs.Of(("lineNo", OrderRules.Number(lineNo)), ("shipped", OrderRules.Number(held.Shipped)))));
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
                    OrderErrors.SalesOrderQuantityInvalid,
                    "The quantity must be above 0 with at most 6 decimals, and whole for a serial item.",
                    OrderRules.At(i, "quantity"),
                    "order-quantity-valid"));
            }

            if (line.UnitPrice is not { } price)
            {
                errors.Add(OrderPriceErrors.SalesPriceRequired(i, item?.No ?? line.ItemNo?.Trim(), line.PriceRule));
            }
            else if (price < 0 || OrderRules.DecimalsOf(price) > OrderRules.Decimals6)
            {
                errors.Add(new TypedError(
                    OrderErrors.SalesOrderUnitPriceInvalid,
                    "The unit price must be 0 or more with at most 6 decimals.",
                    OrderRules.At(i, "unitPrice"),
                    "order-unit-price-valid"));
            }

            var taxCategory = string.IsNullOrWhiteSpace(line.TaxCategory) ? null : line.TaxCategory.Trim();
            if (taxCategory is not null
                && !(FinanceCodes.IsValid(taxCategory) && reads.Use<TaxCategoryState, bool>(FinanceStreams.TaxCategory(company, taxCategory), s => s is not null)))
            {
                errors.Add(new TypedError(
                    FinanceErrors.TaxCategoryNotFound,
                    $"Tax category '{taxCategory}' does not exist.",
                    OrderRules.At(i, "taxCategory"),
                    "tax-category-exists",
                    args: ErrorArgs.Of(("category", taxCategory))));
            }

            var values = line.Dimensions ?? [];
            var dimensions = DimensionSets.Resolve(company, values, OrderRules.At(i, "dimensions"), reads);
            errors.AddRange(dimensions.Errors);
            if (dimensions.Registration is { } registration && registrations.All(r => r.Stream != registration.Stream))
            {
                registrations.Add(registration);
            }

            if (errors.Count > count || item is null || dimensions.Dimensions is null || line.UnitPrice is not { } unitPrice)
            {
                continue;
            }

            var description = string.IsNullOrWhiteSpace(line.Description) ? item.Description : line.Description.Trim();
            lines.Add(new SalesOrderLine(
                lineNo,
                item.No,
                location,
                description,
                line.Quantity,
                unitPrice,
                OrderRules.Round(line.Quantity * unitPrice, decimals),
                item.ProductGroup,
                taxCategory,
                [.. values],
                dimensions.Dimensions)
            {
                PriceRule = line.PriceRule,
            });
        }

        return errors.Count > count ? null : lines;
    }

    private static TypedError Locked(SalesOrderLineState held, string field) => new(
        OrderErrors.SalesOrderLineLocked,
        $"Line {held.Line.LineNo} has shipments; its item and location cannot change.",
        field,
        "order-line-fixed-after-shipment",
        args: ErrorArgs.Of(("lineNo", OrderRules.Number(held.Line.LineNo))));
}
