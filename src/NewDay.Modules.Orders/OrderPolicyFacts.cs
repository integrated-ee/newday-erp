using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Orders;

/// <summary>
/// The policy facts of a command that makes or issues an order (spec docs/specs/policy-order-totals.md decision 10,
/// <c>order.total-facts</c>): read by policy conditions as <c>derived.netTotal</c>, <c>derived.currency</c>,
/// <c>derived.netTotalBase</c> and <c>derived.baseCurrency</c>. Net of VAT (decision 6).
/// </summary>
/// <param name="NetTotal">The order's net total in its currency: each line's quantity × unit price rounded to the currency, summed.</param>
/// <param name="Currency">The order currency (the base currency when the order leaves it out).</param>
/// <param name="NetTotalBase">The net total converted at the order date's rate, rounded to the base currency; null without a usable rate.</param>
/// <param name="BaseCurrency">The company's base currency.</param>
[ContractName("order.total-facts")]
[Label("en", "Order totals")]
[Label("et", "Tellimuse summad")]
public sealed record OrderTotalFacts(
    [Label("en", "Net total"), Label("et", "Netosumma"), Money("currency")] decimal NetTotal,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference(FinanceReadNames.Currency)] string Currency,
    [Label("en", "Net total in base currency"), Label("et", "Netosumma põhivaluutas"), Money("baseCurrency")] decimal? NetTotalBase,
    [Label("en", "Base currency"), Label("et", "Põhivaluuta"), Reference(FinanceReadNames.Currency)] string BaseCurrency);

/// <summary>
/// The policy facts of an order change (spec docs/specs/policy-order-totals.md decisions 7 and 10,
/// <c>order.change-facts</c>): the order as it will stand after the change, and the change.
/// </summary>
/// <param name="NetTotal">The new net total in the new currency.</param>
/// <param name="Currency">The new currency.</param>
/// <param name="NetTotalBase">The new net total at the new order date's rate, in the base currency; null without a usable rate.</param>
/// <param name="BaseCurrency">The company's base currency.</param>
/// <param name="PreviousNetTotal">The stored order's net total before the change.</param>
/// <param name="PreviousCurrency">The stored order's currency.</param>
/// <param name="NetTotalChange">The new net total less the previous one; the whole new total when the change switches the currency.</param>
[ContractName("order.change-facts")]
[Label("en", "Order change totals")]
[Label("et", "Tellimuse muudatuse summad")]
public sealed record OrderChangeFacts(
    [Label("en", "Net total"), Label("et", "Netosumma"), Money("currency")] decimal NetTotal,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference(FinanceReadNames.Currency)] string Currency,
    [Label("en", "Net total in base currency"), Label("et", "Netosumma põhivaluutas"), Money("baseCurrency")] decimal? NetTotalBase,
    [Label("en", "Base currency"), Label("et", "Põhivaluuta"), Reference(FinanceReadNames.Currency)] string BaseCurrency,
    [Label("en", "Net total before the change"), Label("et", "Netosumma enne muudatust"), Money("previousCurrency")] decimal PreviousNetTotal,
    [Label("en", "Currency before the change"), Label("et", "Valuuta enne muudatust"), Reference(FinanceReadNames.Currency)] string PreviousCurrency,
    [Label("en", "Change in net total"), Label("et", "Netosumma muutus"), Money("currency")] decimal NetTotalChange);

/// <summary>
/// Derives the order facts of the six order commands (spec docs/specs/policy-order-totals.md decisions 5, 7 and 10) from
/// the decided command (after the price defaulters) and the stored order before the step. Pure: reads through the
/// context only. The net total uses the handlers' line rule, so it equals the emitted event's (POT-P1); the base total
/// converts the total, not each line, at Finance's rate on the order date, the rate the purchase price default uses.
/// </summary>
internal sealed class OrderPolicyFacts :
    IPolicyFacts<CreatePurchaseOrder, OrderTotalFacts>,
    IPolicyFacts<ChangePurchaseOrder, OrderChangeFacts>,
    IPolicyFacts<IssuePurchaseOrder, OrderTotalFacts>,
    IPolicyFacts<CreateSalesOrder, OrderTotalFacts>,
    IPolicyFacts<ChangeSalesOrder, OrderChangeFacts>,
    IPolicyFacts<ReleaseSalesOrder, OrderTotalFacts>
{
    /// <summary>Declares the facts on the six commands.</summary>
    public static void Register(IModuleBuilder builder)
    {
        var facts = new OrderPolicyFacts();
        builder
            .PolicyFacts<CreatePurchaseOrder, OrderTotalFacts>(facts)
            .PolicyFacts<ChangePurchaseOrder, OrderChangeFacts>(facts)
            .PolicyFacts<IssuePurchaseOrder, OrderTotalFacts>(facts)
            .PolicyFacts<CreateSalesOrder, OrderTotalFacts>(facts)
            .PolicyFacts<ChangeSalesOrder, OrderChangeFacts>(facts)
            .PolicyFacts<ReleaseSalesOrder, OrderTotalFacts>(facts);
    }

    public OrderTotalFacts Derive(CreatePurchaseOrder decided, IReadContext reads)
    {
        var accounting = Accounting(reads);
        var currency = string.IsNullOrWhiteSpace(decided.Currency) ? accounting.Code : decided.Currency.Trim();
        var total = Total(decided.Lines.Select(l => (l.Quantity, l.UnitPrice)), currency, accounting, reads);
        return new OrderTotalFacts(total, currency, InBase(total, currency, decided.OrderDate, accounting, reads), accounting.Code);
    }

    public OrderChangeFacts Derive(ChangePurchaseOrder decided, IReadContext reads)
    {
        var accounting = Accounting(reads);
        var order = OrderRules.Order(reads.Context.Company, decided.OrderNo, reads) ?? throw new InvalidOperationException($"Purchase order {decided.OrderNo} does not exist.");
        var currency = string.IsNullOrWhiteSpace(decided.Currency) ? order.Currency : decided.Currency.Trim();
        var total = Total(decided.Lines.Select(l => (l.Quantity, l.UnitPrice)), currency, accounting, reads);
        return Change(total, currency, decided.OrderDate ?? order.OrderDate, order.NetTotal, order.Currency, accounting, reads);
    }

    public OrderTotalFacts Derive(IssuePurchaseOrder decided, IReadContext reads)
    {
        var accounting = Accounting(reads);
        var order = OrderRules.Order(reads.Context.Company, decided.OrderNo, reads) ?? throw new InvalidOperationException($"Purchase order {decided.OrderNo} does not exist.");
        return new OrderTotalFacts(order.NetTotal, order.Currency, InBase(order.NetTotal, order.Currency, order.OrderDate, accounting, reads), accounting.Code);
    }

    public OrderTotalFacts Derive(CreateSalesOrder decided, IReadContext reads)
    {
        var accounting = Accounting(reads);
        var currency = string.IsNullOrWhiteSpace(decided.Currency) ? accounting.Code : decided.Currency.Trim();
        var total = Total(decided.Lines.Select(l => (l.Quantity, l.UnitPrice)), currency, accounting, reads);
        return new OrderTotalFacts(total, currency, InBase(total, currency, decided.OrderDate, accounting, reads), accounting.Code);
    }

    public OrderChangeFacts Derive(ChangeSalesOrder decided, IReadContext reads)
    {
        var accounting = Accounting(reads);
        var order = SalesOrderHandlers.Order(reads.Context.Company, decided.OrderNo, reads) ?? throw new InvalidOperationException($"Sales order {decided.OrderNo} does not exist.");
        var currency = string.IsNullOrWhiteSpace(decided.Currency) ? order.Currency : decided.Currency.Trim();
        var total = Total(decided.Lines.Select(l => (l.Quantity, l.UnitPrice)), currency, accounting, reads);
        return Change(total, currency, decided.OrderDate ?? order.OrderDate, order.NetTotal, order.Currency, accounting, reads);
    }

    public OrderTotalFacts Derive(ReleaseSalesOrder decided, IReadContext reads)
    {
        var accounting = Accounting(reads);
        var order = SalesOrderHandlers.Order(reads.Context.Company, decided.OrderNo, reads) ?? throw new InvalidOperationException($"Sales order {decided.OrderNo} does not exist.");
        return new OrderTotalFacts(order.NetTotal, order.Currency, InBase(order.NetTotal, order.Currency, order.OrderDate, accounting, reads), accounting.Code);
    }

    private static Currency Accounting(IReadContext reads) =>
        OrderRules.AccountingCurrency(reads) ?? throw new InvalidOperationException("The company of this context has not been created.");

    /// <summary>The handlers' line rule: each line's quantity × unit price rounded to the currency, summed.</summary>
    private static decimal Total(IEnumerable<(decimal Quantity, decimal? UnitPrice)> lines, string currency, Currency accounting, IReadContext reads)
    {
        var decimals = OrderRules.CurrencyDecimals(reads.Context.Company, currency, accounting, reads) ?? 2;
        return lines.Sum(l => OrderRules.Round(l.Quantity * (l.UnitPrice ?? 0m), decimals));
    }

    /// <summary>The total at the rate valid on the order date, rounded to the base currency; null without a usable rate (decision 5).</summary>
    private static decimal? InBase(decimal total, string currency, DateOnly orderDate, Currency accounting, IReadContext reads)
    {
        if (string.Equals(currency, accounting.Code, StringComparison.Ordinal))
        {
            return total;
        }

        var rate = ExchangeRates.Lookup(reads.Context.Company, currency, orderDate, "currency", reads);
        return !rate.Found ? null
            : rate.IsBaseCurrency ? total
            : OrderRules.Round(total * rate.Rate, accounting.Decimals);
    }

    /// <summary>The change facts (decision 7): the new total, and the change, the whole new total when the currency switches.</summary>
    private static OrderChangeFacts Change(decimal total, string currency, DateOnly orderDate, decimal previous, string previousCurrency, Currency accounting, IReadContext reads) =>
        new(
            total,
            currency,
            InBase(total, currency, orderDate, accounting, reads),
            accounting.Code,
            previous,
            previousCurrency,
            string.Equals(currency, previousCurrency, StringComparison.Ordinal) ? total - previous : total);
}
