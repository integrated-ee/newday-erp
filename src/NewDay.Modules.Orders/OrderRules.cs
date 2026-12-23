using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>The provider slots and decision rules the orders module declares.</summary>
public static class OrderSlots
{
    /// <summary>
    /// True when the orders module is part of the system: it answers true, the default is false. A country pack skips its
    /// order setup steps without it, so a system without orders can still apply the pack (docs/specs/orders.md OR63).
    /// </summary>
    public static readonly ProviderSlot<CompanyId, bool> Registered =
        ProviderSlot.Chained<CompanyId, bool>("order.registered", _ => false);

    /// <summary>
    /// Links subcontract lines of purchase orders, receipts and receipt reversals to operations of production orders
    /// (docs/specs/manufacturing.md, "Subcontracting (M4)"): Manufacturing provides it. Declared chained from null so that
    /// "no provider" is an answer: without one a subcontract line is refused <c>purchase.subcontract-unavailable</c>. A later
    /// provider keeps every error: each refuses its line (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<SubcontractLinkRequest, SubcontractLinkAnswer?> SubcontractLink =
        ProviderSlot.Chained<SubcontractLinkRequest, SubcontractLinkAnswer?>("purchase.subcontract-link", _ => null, keeps: answer => KeptAnswer.OfErrors(answer!.Errors));

    /// <summary>
    /// <c>sales.price</c> (docs/specs/price-rules.md): the unit price of a sales order line given without one. A decision
    /// rule; its built-in rule gives no price, so an unbound company's line without a price is refused
    /// <c>sales.order-unit-price-required</c> (decision 3).
    /// </summary>
    public static readonly ProviderSlot<SalesPriceRequest, SalesPriceAnswer> SalesPrice =
        ProviderSlot.Chained<SalesPriceRequest, SalesPriceAnswer>("sales.price", _ => new SalesPriceAnswer(null), OrderPriceRules.CheckSales);

    /// <summary>
    /// <c>purchase.price</c> (docs/specs/price-rules.md): the unit price of a purchase order line given without one. A
    /// decision rule; its built-in rule is the stock cost in the order currency the defaulter computed into the request
    /// (decision 2).
    /// </summary>
    public static readonly ProviderSlot<PurchasePriceRequest, PurchasePriceAnswer> PurchasePrice =
        ProviderSlot.Chained<PurchasePriceRequest, PurchasePriceAnswer>("purchase.price", r => new PurchasePriceAnswer(r.StockUnitCostInCurrency), OrderPriceRules.CheckPurchase);
}

/// <summary>Answers <see cref="OrderSlots.Registered"/>.</summary>
internal sealed class OrdersRegisteredProvider : IChainedProvider<CompanyId, bool>
{
    public bool Provide(CompanyId request, bool previous, IReadContext reads) => true;
}

/// <summary>Shared checks and texts of the orders handlers. Pure.</summary>
internal static class OrderRules
{
    /// <summary>The most lines of one order or receipt.</summary>
    public const int MaxLines = 500;

    /// <summary>The most decimals of a quantity and a unit price.</summary>
    public const int Decimals6 = 6;

    /// <summary>The contract name of a command type.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>A number as invariant text.</summary>
    public static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>An integer as invariant text.</summary>
    public static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A JSON path with an index, e.g. <c>lines[2].quantity</c>.</summary>
    public static string At(int index, string member) => string.Create(CultureInfo.InvariantCulture, $"lines[{index}].{member}");

    /// <summary>The JSON path of a line, e.g. <c>lines[2]</c>.</summary>
    public static string Line(int index) => string.Create(CultureInfo.InvariantCulture, $"lines[{index}]");

    /// <summary>
    /// A standard item's lines whose stated value differs from the rule's (docs/specs/manufacturing.md, "A standard item's
    /// value rule"): the difference on the inventory adjustment account, without a party.
    /// </summary>
    public static IEnumerable<JournalLine> StandardDifferences(CompanyId company, string no, IReadOnlyList<PostedStockLine> lines, Currency accounting, IReadContext reads) =>
        lines.Where(l => l.Difference != 0m)
            .GroupBy(l => l.AdjustmentAccount, StringComparer.Ordinal)
            .Select(g => (Account: g.Key, Amount: g.Sum(l => l.Difference)))
            .Where(g => g.Amount != 0m)
            .Select(g => new JournalLine(g.Account, new Money(g.Amount, accounting), Dimensions.None, Description: $"{no} {PostingSetup.AccountName(company, g.Account, reads)}"));

    /// <summary>
    /// Posts the lines that carry an amount as one entry; nothing when none does (a line at price 0 moves stock without
    /// value).
    /// </summary>
    public static Decision AndPost(Decision decision, DateOnly date, IEnumerable<JournalLine> lines, string documentNo)
    {
        var kept = lines.Where(l => l.Amount.Amount != 0m).ToArray();
        return kept.Length == 0 ? decision : decision.AndPost(new JournalEntry(date, kept, documentNo));
    }

    /// <summary>A code of the item alphabet.</summary>
    public static bool IsCode(string? value) => FinanceCodes.IsValid(value) && value!.Length <= 20;

    /// <summary>Half away from zero to the currency's precision.</summary>
    public static decimal Round(decimal amount, int decimals) => decimal.Round(amount, decimals, MidpointRounding.AwayFromZero);

    /// <summary>The number of significant decimals.</summary>
    public static int DecimalsOf(decimal value)
    {
        var scaled = value;
        var decimals = 0;
        while (scaled != decimal.Truncate(scaled) && decimals < 29)
        {
            scaled *= 10;
            decimals++;
        }

        return decimals;
    }

    /// <summary>The company's accounting currency, or null when the company does not exist.</summary>
    public static Currency? AccountingCurrency(IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(reads.Context.Company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals)) is { } c
            ? new Currency(c.Code, c.Decimals)
            : null;

    /// <summary>
    /// Names what creating an order reads (docs/adr/0047-prefetch-hint.md): the company, the party, the header's location
    /// and each line's item. Codes that are not valid are left out; the order refuses them.
    /// </summary>
    public static void PrefetchOrder(StreamId party, string? location, IEnumerable<string?> items, IReadContext reads)
    {
        var company = reads.Context.Company;
        var soon = new List<StreamId> { FinanceStreams.Company(company), party };
        if (IsCode(location))
        {
            soon.Add(InventoryStreams.Location(company, location!));
        }

        soon.AddRange(items.Where(i => IsCode(i)).Distinct(StringComparer.Ordinal).Take(MaxLines).Select(i => InventoryStreams.Item(company, i!)));
        reads.Prefetch(soon);
    }

    /// <summary>The refusal of a command whose company does not exist.</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCompany))!, "Create the company first."));

    /// <summary>A known currency's decimals, or null.</summary>
    public static int? CurrencyDecimals(CompanyId company, string code, Currency accounting, IReadContext reads)
    {
        if (code == accounting.Code)
        {
            return accounting.Decimals;
        }

        return code.Length == 3 && code.All(char.IsAsciiLetterUpper)
            ? reads.Use<CurrencyState, int?>(FinanceStreams.Currency(company, code), s => s?.Decimals)
            : null;
    }

    /// <summary>The refusal of an unknown currency.</summary>
    public static TypedError CurrencyNotFound(string code, string field) => new(
        FinanceErrors.CurrencyNotFound,
        $"Currency '{code}' does not exist.",
        field,
        "currency-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCurrency))!, "Create the currency first."),
        ErrorArgs.Of(("currency", code)));

    /// <summary>The refusal of an unknown vendor.</summary>
    public static TypedError VendorNotFound(Guid vendorId, string field) => new(
        PurchaseErrors.VendorNotFound,
        "The vendor does not exist.",
        field,
        "vendor-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateVendor))!, "Create the vendor first."),
        ErrorArgs.Of(("vendorId", vendorId.ToString("D"))));

    /// <summary>A vendor that exists and is not blocked, or null with the refusal added.</summary>
    public static VendorState? Vendor(CompanyId company, Guid vendorId, string field, IReadContext reads, List<TypedError> errors)
    {
        var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, vendorId));
        if (vendor is null)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorNotFound,
                "The vendor does not exist.",
                field,
                "vendor-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateVendor))!, "Create the vendor first."),
                ErrorArgs.Of(("vendorId", vendorId.ToString("D")))));
            return null;
        }

        if (vendor.Blocked)
        {
            errors.Add(new TypedError(PurchaseErrors.VendorBlocked, "The vendor is blocked.", field, "vendor-not-blocked", args: ErrorArgs.Of(("vendorId", vendorId.ToString("D")))));
            return null;
        }

        return vendor;
    }

    /// <summary>An item that exists and is not blocked, or null with the refusal added.</summary>
    public static ItemState? Item(CompanyId company, string? itemNo, string field, IReadContext reads, List<TypedError> errors)
    {
        var item = IsCode(itemNo) ? reads.Get<ItemState>(InventoryStreams.Item(company, itemNo!)) : null;
        if (item is null)
        {
            errors.Add(new TypedError(
                InventoryErrors.ItemNotFound,
                $"There is no item '{itemNo}'.",
                field,
                "item-exists",
                new SuggestedCommand(Name<CreateItem>(), "Create the item first."),
                ErrorArgs.Of(("item", itemNo))));
            return null;
        }

        if (item.Blocked)
        {
            errors.Add(new TypedError(InventoryErrors.ItemBlocked, $"Item {item.No} is blocked.", field, "item-not-blocked", args: ErrorArgs.Of(("item", item.No))));
            return null;
        }

        return item;
    }

    /// <summary>A location that exists and is not blocked, or false with the refusal added.</summary>
    public static bool Location(CompanyId company, string? code, string field, IReadContext reads, List<TypedError> errors)
    {
        var location = IsCode(code) ? reads.Get<LocationState>(InventoryStreams.Location(company, code!)) : null;
        if (location is null)
        {
            errors.Add(new TypedError(
                InventoryErrors.LocationNotFound,
                $"There is no location '{code}'.",
                field,
                "location-exists",
                new SuggestedCommand(Name<CreateLocation>(), "Create the location first."),
                ErrorArgs.Of(("location", code))));
            return false;
        }

        if (location.Blocked)
        {
            errors.Add(new TypedError(InventoryErrors.LocationBlocked, $"Location {location.Code} is blocked.", field, "location-not-blocked", args: ErrorArgs.Of(("location", location.Code))));
            return false;
        }

        return true;
    }

    /// <summary>The order posting setup of a product group, a value read, or null.</summary>
    public static OrderPostingSetupState? Setup(CompanyId company, string productGroup, IReadContext reads) =>
        FinanceCodes.IsValid(productGroup) ? reads.Get<OrderPostingSetupState>(OrderStreams.PostingSetup(company, productGroup)) : null;

    /// <summary>The refusal of a missing order posting setup.</summary>
    public static TypedError SetupMissing(string productGroup, string field) => new(
        OrderErrors.SetupMissing,
        $"Product posting group {productGroup} has no order posting setup.",
        field,
        "order-setup-exists",
        new SuggestedCommand(Name<SetOrderPostingSetup>(), $"Set the order posting setup of {productGroup}."),
        ErrorArgs.Of(("productGroup", productGroup)));

    /// <summary>The refusal of an unknown order.</summary>
    public static TypedError OrderNotFound(string no) => new(
        OrderErrors.OrderNotFound,
        $"There is no purchase order {no}.",
        "orderNo",
        "order-exists",
        args: ErrorArgs.Of(("no", no)));

    /// <summary>The refusal of a cancelled order.</summary>
    public static TypedError OrderCancelled(string no) => new(OrderErrors.OrderCancelled, $"Order {no} is cancelled.", "orderNo", "order-not-cancelled", args: ErrorArgs.Of(("no", no)));

    /// <summary>The refusal of a closed order.</summary>
    public static TypedError OrderClosed(string no) => new(
        OrderErrors.OrderClosed,
        $"Order {no} is closed.",
        "orderNo",
        "order-not-closed",
        new SuggestedCommand(Name<ReopenPurchaseOrder>(), $"Reopen order {no}."),
        ErrorArgs.Of(("no", no)));

    /// <summary>A purchase order by number, a version read, or null.</summary>
    public static PurchaseOrderState? Order(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrWhiteSpace(no) ? null : reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(company, no));

    /// <summary>A purchase receipt by number, a version read, or null.</summary>
    public static PurchaseReceiptState? Receipt(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrWhiteSpace(no) ? null : reads.Get<PurchaseReceiptState>(OrderStreams.PurchaseReceipt(company, no));
}
