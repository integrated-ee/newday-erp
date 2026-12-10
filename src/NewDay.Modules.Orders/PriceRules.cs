using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Orders;

// Price rules (docs/specs/price-rules.md, #549, ADR 0041): the decision rules sales.price and purchase.price, their
// records, the check, and the two order defaulters that ask them.

/// <summary>The request of <c>sales.price</c>: a sales order line given without a unit price (price-rules decision 5).</summary>
/// <param name="Company">The company.</param>
/// <param name="CustomerId">The order's customer.</param>
/// <param name="ItemNo">The line's item (trimmed).</param>
/// <param name="Quantity">The line's quantity.</param>
/// <param name="LocationCode">The line's location, else the order's.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="RequestedDate">The order's requested date, or null.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="BaseCurrency">The company's base currency.</param>
[ContractName("sales.price-request")]
public sealed record SalesPriceRequest(
    CompanyId Company,
    Guid CustomerId,
    string ItemNo,
    decimal Quantity,
    string LocationCode,
    DateOnly OrderDate,
    DateOnly? RequestedDate,
    string Currency,
    string BaseCurrency) : IRuleRequest;

/// <summary>The result of <c>sales.price</c>: one unit price in the order currency, net of VAT, or none (decision 6).</summary>
/// <param name="UnitPrice">The unit price, or null for no price.</param>
[ContractName("sales.price-result")]
public sealed record SalesPriceAnswer(decimal? UnitPrice);

/// <summary>The request of <c>purchase.price</c>, with today's stock-cost figures computed by the defaulter (decision 5).</summary>
/// <param name="Company">The company.</param>
/// <param name="VendorId">The order's vendor.</param>
/// <param name="ItemNo">The line's item (trimmed).</param>
/// <param name="Quantity">The line's quantity.</param>
/// <param name="LocationCode">The line's location, else the order's.</param>
/// <param name="OrderDate">The order date.</param>
/// <param name="ExpectedDate">The line's expected date, else the order's, or null.</param>
/// <param name="Currency">The order currency.</param>
/// <param name="BaseCurrency">The company's base currency.</param>
/// <param name="StockUnitCost">The average unit cost on hand at the location in the base currency (round6), or null without stock.</param>
/// <param name="StockUnitCostInCurrency">That cost in the order currency (round6), or null without stock or a rate.</param>
[ContractName("purchase.price-request")]
public sealed record PurchasePriceRequest(
    CompanyId Company,
    Guid VendorId,
    string ItemNo,
    decimal Quantity,
    string LocationCode,
    DateOnly OrderDate,
    DateOnly? ExpectedDate,
    string Currency,
    string BaseCurrency,
    decimal? StockUnitCost,
    decimal? StockUnitCostInCurrency) : IRuleRequest;

/// <summary>The result of <c>purchase.price</c>: one unit price in the order currency, or none.</summary>
/// <param name="UnitPrice">The unit price, or null for no price.</param>
[ContractName("purchase.price-result")]
public sealed record PurchasePriceAnswer(decimal? UnitPrice);

/// <summary>The check of both price rules (price-rules <i>Model</i>, "Checks"). Pure; never throws.</summary>
public static class OrderPriceRules
{
    /// <summary>Check 1.</summary>
    public const string Negative = "The unit price must be 0 or more.";

    /// <summary>Check 2.</summary>
    public const string TooManyDecimals = "The unit price may have at most 6 decimals.";

    /// <summary>The check of a <c>sales.price</c> result: null when acceptable, else the first problem.</summary>
    /// <param name="request">The request.</param>
    /// <param name="answer">The provider's answer.</param>
    public static string? CheckSales(SalesPriceRequest request, SalesPriceAnswer answer) => Check(answer?.UnitPrice);

    /// <summary>The check of a <c>purchase.price</c> result: null when acceptable, else the first problem.</summary>
    /// <param name="request">The request.</param>
    /// <param name="answer">The provider's answer.</param>
    public static string? CheckPurchase(PurchasePriceRequest request, PurchasePriceAnswer answer) => Check(answer?.UnitPrice);

    private static string? Check(decimal? price) => price switch
    {
        null => null,
        < 0m => Negative,
        { } p when OrderRules.DecimalsOf(p) > OrderRules.Decimals6 => TooManyDecimals,
        _ => null,
    };

    /// <summary>
    /// The marker of a line the rule was asked for (decision 9): the bound provider's name when the company's binding names
    /// one other than <c>built-in</c>, else null. Reads the binding record, which the rule ask reads anyway.
    /// </summary>
    internal static string? Bound(string slot, IReadContext reads)
    {
        var provider = reads.Get<RuleBindingState>(RuleBindings.RecordOf(reads.Context.Company, slot))?.Provider;
        return provider is null || provider == RuleBindings.BuiltIn ? null : provider;
    }

    /// <summary>Two prices are the same when numerically equal (20.00 equals 20.000000).</summary>
    internal static bool Same(decimal? given, decimal stored) => given is null || given.Value == stored;
}

/// <summary>
/// Prices a sales order line given without a unit price by asking <see cref="OrderSlots.SalesPrice"/> (price-rules decision
/// 4, cases a, b and c of <i>Model</i>). Sets <c>priceRule</c> on every line. Pure.
/// </summary>
internal sealed class SalesOrderPriceDefaulter : ICommandDefaulter<CreateSalesOrder>, ICommandDefaulter<ChangeSalesOrder>
{
    public CreateSalesOrder Default(CreateSalesOrder command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (command.Lines is null)
        {
            return command;
        }

        var header = new Header(command.CustomerId, command.LocationCode, command.Currency, command.OrderDate, command.RequestedDate, null);
        return command with { Lines = [.. command.Lines.Select(l => Priced(l, header, reads))] };
    }

    public ChangeSalesOrder Default(ChangeSalesOrder command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (command.Lines is null)
        {
            return command;
        }

        var order = string.IsNullOrWhiteSpace(command.OrderNo)
            ? null
            : reads.Get<SalesOrderState>(OrderStreams.SalesOrder(reads.Context.Company, command.OrderNo));
        if (order is null)
        {
            return command with { Lines = [.. command.Lines.Select(Cleared)] };
        }

        var header = new Header(
            command.CustomerId ?? order.CustomerId,
            command.LocationCode ?? order.LocationCode,
            string.IsNullOrWhiteSpace(command.Currency) ? order.Currency : command.Currency,
            command.OrderDate ?? order.OrderDate,
            command.RequestedDate ?? order.RequestedDate,
            order);
        return command with { Lines = [.. command.Lines.Select(l => Priced(l, header, reads))] };
    }

    private static SalesOrderLineInput Cleared(SalesOrderLineInput line) =>
        line is null || line.PriceRule is null ? line! : line with { PriceRule = null };

    private static SalesOrderLineInput Priced(SalesOrderLineInput line, Header header, IReadContext reads)
    {
        if (line is null)
        {
            return line!;
        }

        var location = string.IsNullOrWhiteSpace(line.LocationCode) ? header.Location : line.LocationCode;
        var currency = string.IsNullOrWhiteSpace(header.Currency) ? null : header.Currency.Trim();

        // Case (a): an existing line, no price or the stored one, and its item, location and the order currency unchanged.
        if (header.Order is { } order
            && line.LineNo is { } lineNo
            && order.Line(lineNo) is { } existing
            && OrderPriceRules.Same(line.UnitPrice, existing.Line.UnitPrice)
            && string.Equals(line.ItemNo?.Trim(), existing.Line.ItemNo, StringComparison.Ordinal)
            && string.Equals(location, existing.Line.LocationCode, StringComparison.Ordinal)
            && string.Equals(currency ?? order.Currency, order.Currency, StringComparison.Ordinal))
        {
            return line with { UnitPrice = existing.Line.UnitPrice, PriceRule = existing.Line.PriceRule };
        }

        // Case (c): an explicit price, or a line the handler refuses anyway.
        if (line.UnitPrice is not null
            || header.Order is { Status: SalesOrderStatus.Cancelled or SalesOrderStatus.Closed }
            || !OrderRules.IsCode(line.ItemNo?.Trim())
            || !OrderRules.IsCode(location?.Trim())
            || line.Quantity <= 0m
            || OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Cleared(line);
        }

        // Case (b): ask the rule.
        var request = new SalesPriceRequest(
            reads.Context.Company,
            header.Customer,
            line.ItemNo!.Trim(),
            line.Quantity,
            location!.Trim(),
            header.OrderDate,
            header.RequestedDate,
            currency ?? accounting.Code,
            accounting.Code);
        var answer = reads.Provide(OrderSlots.SalesPrice, request);
        return line with { UnitPrice = answer?.UnitPrice, PriceRule = OrderPriceRules.Bound(OrderSlots.SalesPrice.Name, reads) };
    }

    private sealed record Header(Guid Customer, string? Location, string? Currency, DateOnly OrderDate, DateOnly? RequestedDate, SalesOrderState? Order);
}

/// <summary>
/// Prices a purchase order line given without a unit price by asking <see cref="OrderSlots.PurchasePrice"/>, whose
/// built-in rule is today's default: the average unit cost on hand at the line's location, converted to the order
/// currency at the order date's rate (docs/specs/orders.md OR12, price-rules decision 2). A changed line keeps its price
/// (case a). Sets <c>priceRule</c> on every line. Pure.
/// </summary>
internal sealed class PurchaseOrderPriceDefaulter : ICommandDefaulter<CreatePurchaseOrder>, ICommandDefaulter<ChangePurchaseOrder>
{
    public CreatePurchaseOrder Default(CreatePurchaseOrder command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (command.Lines is null)
        {
            return command;
        }

        var header = new Header(command.VendorId, command.LocationCode, command.Currency, command.OrderDate, command.ExpectedDate, null);
        return command with { Lines = [.. command.Lines.Select(l => Priced(l, header, reads))] };
    }

    public ChangePurchaseOrder Default(ChangePurchaseOrder command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (command.Lines is null)
        {
            return command;
        }

        var order = string.IsNullOrWhiteSpace(command.OrderNo)
            ? null
            : reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(reads.Context.Company, command.OrderNo));
        if (order is null)
        {
            return command with { Lines = [.. command.Lines.Select(Cleared)] };
        }

        var header = new Header(
            command.VendorId ?? order.VendorId,
            command.LocationCode ?? order.LocationCode,
            command.Currency ?? order.Currency,
            command.OrderDate ?? order.OrderDate,
            command.ExpectedDate ?? order.ExpectedDate,
            order);
        return command with { Lines = [.. command.Lines.Select(l => Priced(l, header, reads))] };
    }

    private static PurchaseOrderLineInput Cleared(PurchaseOrderLineInput line) =>
        line is null || line.PriceRule is null ? line! : line with { PriceRule = null };

    private static PurchaseOrderLineInput Priced(PurchaseOrderLineInput line, Header header, IReadContext reads)
    {
        if (line is null)
        {
            return line!;
        }

        // Case (a): an existing line keeps its price whatever else changed, as before #549; its marker only while its item
        // and the order currency are unchanged.
        if (header.Order is { } order
            && line.LineNo is { } lineNo
            && order.Line(lineNo) is { } existing
            && OrderPriceRules.Same(line.UnitPrice, existing.Line.UnitPrice))
        {
            var currency = string.IsNullOrWhiteSpace(header.Currency) ? order.Currency : header.Currency.Trim();
            var keep = string.Equals(line.ItemNo?.Trim() ?? string.Empty, existing.Line.ItemNo, StringComparison.Ordinal)
                && string.Equals(currency, order.Currency, StringComparison.Ordinal);
            return line with { UnitPrice = existing.Line.UnitPrice, PriceRule = keep ? existing.Line.PriceRule : null };
        }

        var location = string.IsNullOrWhiteSpace(line.LocationCode) ? header.Location : line.LocationCode;

        // Case (c): an explicit price, or a line the handler refuses anyway.
        if (line.UnitPrice is not null
            || header.Order is { Status: PurchaseOrderStatus.Cancelled or PurchaseOrderStatus.Closed }
            || line.Kind != PurchaseOrderLineKind.Item
            || !OrderRules.IsCode(line.ItemNo)
            || !OrderRules.IsCode(location)
            || OrderRules.AccountingCurrency(reads) is not { } accounting)
        {
            return Cleared(line);
        }

        // Case (b): today's stock figures into the request, then ask the rule. The stock and the rate are read exactly as
        // before #549 (the rate only when there is stock, with the currency as the command gives it).
        var company = reads.Context.Company;
        var stock = reads.Use<StockState, (decimal Quantity, decimal Value)?>(InventoryStreams.Stock(company, line.ItemNo!, location!), s => s is null ? null : (s.Quantity, s.Value));
        decimal? unitCost = null;
        decimal? inCurrency = null;
        if (stock is { Quantity: > 0 } onHand)
        {
            var cost = OrderRules.Round(onHand.Value / onHand.Quantity, OrderRules.Decimals6);
            unitCost = cost;
            var rate = ExchangeRates.Lookup(company, header.Currency, header.OrderDate, "currency", reads);
            if (rate.Found)
            {
                inCurrency = rate.IsBaseCurrency ? cost : OrderRules.Round(cost / rate.Rate, OrderRules.Decimals6);
            }
        }

        var request = new PurchasePriceRequest(
            company,
            header.Vendor,
            line.ItemNo!.Trim(),
            line.Quantity,
            location!.Trim(),
            header.OrderDate,
            line.ExpectedDate ?? header.ExpectedDate,
            string.IsNullOrWhiteSpace(header.Currency) ? accounting.Code : header.Currency.Trim(),
            accounting.Code,
            unitCost,
            inCurrency);
        var answer = reads.Provide(OrderSlots.PurchasePrice, request);
        return line with { UnitPrice = answer?.UnitPrice, PriceRule = OrderPriceRules.Bound(OrderSlots.PurchasePrice.Name, reads) };
    }

    private sealed record Header(Guid Vendor, string? Location, string? Currency, DateOnly OrderDate, DateOnly? ExpectedDate, PurchaseOrderState? Order);
}

/// <summary>The two <c>unit-price-required</c> refusals (docs/specs/price-rules.md decision 8, <i>Errors</i>). Pure.</summary>
internal static class OrderPriceErrors
{
    /// <summary>The rule of both refusals.</summary>
    public const string Rule = "order-unit-price-given";

    /// <summary><c>sales.order-unit-price-required</c> on line <paramref name="index"/>; arg <c>rule</c> when a bound rule was asked.</summary>
    public static TypedError SalesPriceRequired(int index, string? item, string? rule) => new(
        OrderErrors.SalesOrderUnitPriceRequired,
        // The catalogue's template with its optional part (OrderErrors.SalesOrderUnitPriceRequired).
        rule is null
            ? $"Give a unit price for {item}."
            : $"Give a unit price for {item}: the price rule {rule} gave none.",
        OrderRules.At(index, "unitPrice"),
        Rule,
        args: ErrorArgs.Of(("item", item), ("rule", rule)));

    /// <summary><c>purchase.unit-price-required</c> on line <paramref name="index"/>: today's refusal, with arg <c>rule</c> when a bound rule was asked.</summary>
    public static TypedError PurchasePriceRequired(int index, string? item, string? location, string? rule) => new(
        OrderErrors.UnitPriceRequired,
        // The catalogue's one template with its optional part (OrderErrors.UnitPriceRequired): today's text, plus the rule
        // when a bound rule gave none.
        rule is null
            ? $"Give a unit price: {item} has no stock at {location} to take the cost from."
            : $"Give a unit price: {item} has no stock at {location} to take the cost from; the price rule {rule} gave none.",
        OrderRules.At(index, "unitPrice"),
        Rule,
        args: ErrorArgs.Of(("item", item), ("location", location), ("rule", rule)));
}
