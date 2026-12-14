using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Contracts;

/// <summary>Shared reads and checks of the contract handlers. Pure.</summary>
internal static partial class ContractRules
{
    /// <summary>The most decimals of a quantity or unit price.</summary>
    public const int UnitDecimals = 6;

    /// <summary>The most decimals of an indexation percent.</summary>
    public const int PercentDecimals = 4;

    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    public static bool IsCode(string? code) => code is not null && CodePattern().IsMatch(code);

    public static bool HasDecimals(decimal value, int decimals) => decimal.Round(value, decimals) == value;

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static ContractState? Contract(string? code, IReadContext reads) =>
        IsCode(code) ? reads.Get<ContractState>(ContractStreams.Contract(reads.Context.Company, code!)) : null;

    public static ContractBillingState? Billing(string code, IReadContext reads) =>
        reads.Get<ContractBillingState>(ContractStreams.Billing(reads.Context.Company, code));

    /// <summary>The company's base currency code and decimals, or null when the company does not exist.</summary>
    public static (string Code, int Decimals)? BaseCurrency(IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(reads.Context.Company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals));

    /// <summary>The decimals of a currency of the company (its base currency or a defined one), or null when it does not exist.</summary>
    public static int? CurrencyDecimals(string code, IReadContext reads)
    {
        if (BaseCurrency(reads) is { } accounting && accounting.Code == code)
        {
            return accounting.Decimals;
        }

        return FinanceCodes.IsValid(code)
            ? reads.Use<CurrencyState, int?>(FinanceStreams.Currency(reads.Context.Company, code), s => s?.Decimals)
            : null;
    }

    /// <summary>The periods the contract's billing ledger holds an uncredited invoice for, by start.</summary>
    public static HashSet<DateOnly> InvoicedStarts(ContractBillingState? billing) =>
        [.. (billing?.Periods ?? []).Where(p => p.CreditMemoNo is null).Select(p => p.PeriodStart)];

    /// <summary>Every period the contract's billing ledger ever invoiced (credited or not), by start.</summary>
    public static HashSet<DateOnly> EverInvoicedStarts(ContractBillingState? billing) =>
        [.. (billing?.Periods ?? []).Select(p => p.PeriodStart)];

    public static TypedError NotFound(string? code, string field) => new(
        ContractErrors.NotFound,
        $"Contract '{code}' does not exist.",
        field,
        "contract-exists",
        new SuggestedCommand(Name<CreateContract>(), "Create the contract first."));

    public static TypedError CustomerNotFound(Guid customerId, string field) => new(
        SalesErrors.CustomerNotFound,
        $"Customer {customerId:D} does not exist.",
        field,
        "customer-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCustomer))!, "Create the customer first."));

    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCompany))!, "Create the company first."));

    /// <summary>Checks a contract's lines (spec C2): at least one, each with a description, a quantity and price within limits, and known setup.</summary>
    public static void CheckLines(IReadOnlyList<ContractLine>? lines, IReadContext reads, List<TypedError> errors)
    {
        if (lines is null || lines.Count == 0)
        {
            errors.Add(new TypedError(ContractErrors.LinesRequired, "The contract needs at least one line.", "lines", "lines-required"));
            return;
        }

        var company = reads.Context.Company;
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            var at = string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");
            if (line is null)
            {
                errors.Add(new TypedError(ContractErrors.LineDescriptionRequired, "The line is empty.", at + ".description", "line-description-required"));
                continue;
            }

            if (string.IsNullOrWhiteSpace(line.Description))
            {
                errors.Add(new TypedError(ContractErrors.LineDescriptionRequired, "The line needs a description.", at + ".description", "line-description-required"));
            }

            if (line.Quantity <= 0m || !HasDecimals(line.Quantity, UnitDecimals))
            {
                errors.Add(new TypedError(
                    ContractErrors.LineQuantityInvalid,
                    FormattableString.Invariant($"The quantity {line.Quantity} must be more than 0, with at most {UnitDecimals} decimals."),
                    at + ".quantity",
                    "quantity-positive"));
            }

            if (line.UnitPrice < 0m || !HasDecimals(line.UnitPrice, UnitDecimals))
            {
                errors.Add(new TypedError(
                    ContractErrors.LineUnitPriceInvalid,
                    FormattableString.Invariant($"The unit price {line.UnitPrice} must be 0 or more, with at most {UnitDecimals} decimals."),
                    at + ".unitPrice",
                    "unit-price-not-negative"));
            }

            if (!FinanceCodes.IsValid(line.ProductGroup)
                || !reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, line.ProductGroup), s => s is not null))
            {
                errors.Add(new TypedError(
                    FinanceErrors.PostingGroupNotFound,
                    $"Product posting group '{line.ProductGroup}' does not exist.",
                    at + ".productGroup",
                    "product-group-exists",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateProductPostingGroup))!, "Create the product posting group first.")));
            }

            if (line.TaxCategory is { } category
                && (!FinanceCodes.IsValid(category) || !reads.Use<TaxCategoryState, bool>(FinanceStreams.TaxCategory(company, category), s => s is not null)))
            {
                errors.Add(new TypedError(
                    FinanceErrors.TaxCategoryNotFound,
                    $"Tax category '{category}' does not exist.",
                    at + ".taxCategory",
                    "tax-category-exists",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateTaxCategory))!, "Create the tax category first.")));
            }

            if (line.Dimensions is { Count: > 0 } dimensions)
            {
                errors.AddRange(DimensionSets.Resolve(company, dimensions, at + ".dimensions", reads).Errors);
            }
        }
    }

    /// <summary>Checks an end date (spec C2, C5): not before the start and the last day of a period.</summary>
    public static void CheckEndDate(DateOnly start, BillingInterval interval, DateOnly? endDate, List<TypedError> errors)
    {
        if (endDate is not { } end)
        {
            return;
        }

        if (end < start)
        {
            errors.Add(new TypedError(
                ContractErrors.EndDateInvalid,
                $"The end date {Day(end)} is before the start date {Day(start)}.",
                "endDate",
                "end-on-or-after-start"));
        }
        else if (!ContractPeriods.IsPeriodEnd(start, interval, end))
        {
            errors.Add(new TypedError(
                ContractErrors.EndDateNotPeriodEnd,
                $"The end date {Day(end)} is not the last day of a billing period.",
                "endDate",
                "end-on-period-end"));
        }
    }

    /// <summary>
    /// Checks the first period to bill (spec C41–C44): a given bill-from is a period start of the contract, and the first
    /// period to bill (bill-from, else the first period) does not end before the company's first open accounting period.
    /// </summary>
    public static void CheckBillFrom(DateOnly start, BillingInterval interval, DateOnly? endDate, DateOnly? billFrom, string openField, IReadContext reads, List<TypedError> errors)
    {
        if (billFrom is { } from && ContractPeriods.StartingOn(start, interval, endDate, from) is null)
        {
            errors.Add(new TypedError(
                ContractErrors.BillFromNotPeriodStart,
                $"The contract has no billing period starting on {Day(from)}.",
                "billFrom",
                "bill-from-on-period-start"));
            return;
        }

        var first = ContractPeriods.Period(start, interval, 0);
        if (billFrom is { } b)
        {
            first = ContractPeriods.StartingOn(start, interval, endDate, b)!;
        }

        var firstOpen = reads.Use<PeriodCalendar, DateOnly?>(
            Periods.Calendar(reads.Context.Company),
            c => c?.Periods.Where(p => p.Status != PeriodStatus.Closed).Select(p => (DateOnly?)p.Start).Min());
        if (firstOpen is { } open && first.End < open)
        {
            errors.Add(new TypedError(
                ContractErrors.FirstPeriodNotOpen,
                $"The first period to bill, {Day(first.Start)} – {Day(first.End)}, ends before the first open accounting period ({Day(open)}).",
                openField,
                "first-period-open"));
        }
    }

    /// <summary>The first day billed: the bill-from date, else the start date.</summary>
    public static DateOnly FirstBilled(ContractState contract) => contract.BillFrom ?? contract.StartDate;

    /// <summary>
    /// The periods a billing run on <paramref name="billingDate"/> may bill (spec C6–C18): due on or before it, from the
    /// first period to bill, within the end date, and never invoiced (a credited period waits for
    /// <c>contract.bill-period</c>, open question 9). Oldest first, each with its due date.
    /// </summary>
    public static List<(ContractPeriod Period, DateOnly Due)> DuePeriods(ContractState contract, ContractBillingState? billing, DateOnly billingDate)
    {
        var invoiced = EverInvoicedStarts(billing);
        var first = FirstBilled(contract);
        var due = new List<(ContractPeriod Period, DateOnly Due)>();
        foreach (var (_, period) in ContractPeriods.All(contract.StartDate, contract.Interval, contract.EndDate))
        {
            var dueOn = ContractPeriods.Due(period, contract.Timing);
            if (dueOn > billingDate)
            {
                break;
            }

            if (period.Start >= first && !invoiced.Contains(period.Start))
            {
                due.Add((period, dueOn));
            }
        }

        return due;
    }

    /// <summary>
    /// The contract's first period to bill (spec §9 decision 7): its oldest period from the first day billed, within the
    /// end date, that was never invoiced; null when there is none.
    /// </summary>
    public static ContractPeriod? FirstToBill(ContractState contract, ContractBillingState? billing)
    {
        var invoiced = EverInvoicedStarts(billing);
        var first = FirstBilled(contract);
        return ContractPeriods.All(contract.StartDate, contract.Interval, contract.EndDate)
            .Select(p => p.Period)
            .FirstOrDefault(p => p.Start >= first && !invoiced.Contains(p.Start));
    }

    /// <summary>True when two lines are the same (dimensions compared by value).</summary>
    public static bool SameLines(IReadOnlyList<ContractLine> a, IReadOnlyList<ContractLine> b) =>
        a.Count == b.Count && a.Zip(b).All(p =>
            p.First.Description == p.Second.Description
            && p.First.Quantity == p.Second.Quantity
            && p.First.UnitPrice == p.Second.UnitPrice
            && p.First.ProductGroup == p.Second.ProductGroup
            && p.First.TaxCategory == p.Second.TaxCategory
            && (p.First.Dimensions ?? []).SequenceEqual(p.Second.Dimensions ?? []));

    public static Decision? RefuseIfAny(List<TypedError> errors) => errors.Count > 0 ? Decision.Refuse(errors) : null;

    [GeneratedRegex("^[A-Z0-9._-]{1,20}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
