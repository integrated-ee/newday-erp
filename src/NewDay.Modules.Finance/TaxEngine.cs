using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Whether a line is a sale (tax charged to the buyer) or a purchase (tax charged by the seller).</summary>
public enum TaxDirection
{
    /// <summary>A sales line.</summary>
    Sales,

    /// <summary>A purchase line.</summary>
    Purchase,
}

/// <summary>The dates of a document line that may decide its tax date.</summary>
/// <param name="DocumentDate">The document (invoice) date; always known.</param>
/// <param name="SupplyDate">The delivery or service-performed date, when known.</param>
/// <param name="PaymentDate">The date a payment for the line was received or made, when there is one.</param>
/// <param name="BillingPeriodEnd">The last day of the billing period of a continuing service, when there is one.</param>
/// <param name="PostingDate">
/// The document's posting date, when the posting handler knows it. It never decides the tax point; the reporting-date
/// slot (<see cref="TaxSlots.ReportingDate"/>) may use it, e.g. to report a late purchase invoice in the period it
/// arrived in (spec slice-3/tax-returns K27, K32).
/// </param>
public sealed record TaxPointFacts(DateOnly DocumentDate, DateOnly? SupplyDate = null, DateOnly? PaymentDate = null, DateOnly? BillingPeriodEnd = null, DateOnly? PostingDate = null);

/// <summary>Applies tax point rules. Pure.</summary>
public static class TaxDates
{
    /// <summary>The tax date a rule gives for these facts; see <see cref="TaxPointBasis"/> for each rule.</summary>
    /// <param name="rule">The rule.</param>
    /// <param name="facts">The document's dates.</param>
    public static DateOnly Determine(TaxPointRule rule, TaxPointFacts facts)
    {
        ArgumentNullException.ThrowIfNull(rule);
        ArgumentNullException.ThrowIfNull(facts);
        var supply = facts.SupplyDate ?? facts.DocumentDate;
        return rule.Basis switch
        {
            TaxPointBasis.DocumentDate => facts.DocumentDate,
            TaxPointBasis.SupplyDate => supply,
            TaxPointBasis.EarliestOfSupplyAndPayment => facts.PaymentDate is { } paid && paid < supply ? paid : supply,
            TaxPointBasis.BillingPeriodEnd => facts.BillingPeriodEnd ?? supply,
            TaxPointBasis.PaymentDate => facts.PaymentDate ?? facts.DocumentDate,
            TaxPointBasis.DayOfFollowingMonthOrDocumentDate => DayOfFollowingMonth(supply, rule.DayOfFollowingMonth, facts.DocumentDate),
            _ => throw new ArgumentOutOfRangeException(nameof(rule), rule.Basis, "Unknown tax point basis."),
        };
    }

    private static DateOnly DayOfFollowingMonth(DateOnly supply, int? day, DateOnly documentDate)
    {
        if (day is not (>= 1 and <= 28))
        {
            throw new ArgumentOutOfRangeException(nameof(day), day, "The day of the following month must be 1 to 28.");
        }

        var following = new DateOnly(supply.Year, supply.Month, 1).AddMonths(1).AddDays(day.Value - 1);
        return documentDate < following ? documentDate : following;
    }

}

/// <summary>What a posting handler asks the tax engine about one line.</summary>
/// <param name="Company">The company.</param>
/// <param name="Category">The line's tax category code.</param>
/// <param name="Direction">Sale or purchase.</param>
/// <param name="Base">
/// The taxable amount of the line, at <paramref name="Currency"/> precision; negative for a credit
/// memo line, which mirrors every amount of the result.
/// </param>
/// <param name="Currency">The currency of <paramref name="Base"/> and of the result.</param>
/// <param name="Facts">The dates that decide the tax date.</param>
/// <param name="Field">JSON path of the line's tax category in the command (e.g. <c>lines[0].taxCategory</c>), used on errors; null for none.</param>
/// <param name="RateDate">
/// The date whose rate applies, when it is not the tax date. A credit memo passes the original
/// invoice's tax date, so it reverses the tax at the rate that was charged even across a rate change,
/// while its own facts decide its tax date (and so its tax period). Null uses the tax date.
/// </param>
/// <param name="CreditMemo">True for a line of a credit memo; passed to the reporting-date slot (spec slice-3/tax-returns K32).</param>
public sealed record TaxLineRequest(
    CompanyId Company,
    string Category,
    TaxDirection Direction,
    decimal Base,
    Currency Currency,
    TaxPointFacts Facts,
    string? Field = null,
    DateOnly? RateDate = null,
    bool CreditMemo = false);

/// <summary>One tax line to post, debit positive, in the request's currency.</summary>
/// <param name="Account">The tax account.</param>
/// <param name="Amount">Debit positive, credit negative.</param>
public sealed record TaxPosting(string Account, decimal Amount);

/// <summary>
/// The tax of one line, with everything explain needs: the category, the rate and the date it was
/// valid from, the tax date and the base.
/// </summary>
/// <param name="Category">The tax category code.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="TaxDate">The tax date (decides the tax period and the rate).</param>
/// <param name="Rate">The rate in percent used; 0 when the treatment charges no tax.</param>
/// <param name="RateValidFrom">The date the rate row used is valid from; null when no rate row was used.</param>
/// <param name="Base">The taxable amount.</param>
/// <param name="TaxAmount">The tax: base × rate / 100, rounded to the currency's precision half away from zero; for a reverse-charged purchase the self-assessed tax; 0 when none.</param>
/// <param name="ChargedAmount">The tax added to the document total (what the buyer pays the seller); 0 for reverse charge and untaxed treatments.</param>
/// <param name="Postings">The tax lines to post; empty when no tax is posted. Sales normal: payable credited. Purchase normal: deductible debited. Purchase reverse charge: deductible debited and reverse-charge payable credited (sums to zero).</param>
/// <param name="ReportCode">The category's report code, or null.</param>
/// <param name="InvoiceNote">The category's invoice note, or null.</param>
/// <param name="TaxPoint">The tax point when the reporting-date slot reported the line on another date (spec slice-3/tax-returns K27, K32); null when it is <paramref name="TaxDate"/>.</param>
public sealed record TaxCalculation(
    string Category,
    TaxTreatment Treatment,
    DateOnly TaxDate,
    decimal Rate,
    DateOnly? RateValidFrom,
    decimal Base,
    decimal TaxAmount,
    decimal ChargedAmount,
    IReadOnlyList<TaxPosting> Postings,
    string? ReportCode,
    string? InvoiceNote,
    DateOnly? TaxPoint = null);

/// <summary>The tax engine's answer: a calculation, or the errors saying which setup is missing.</summary>
/// <param name="Calculation">The calculation; null when <see cref="Errors"/> is not empty.</param>
/// <param name="Errors">
/// <see cref="FinanceErrors.TaxCategoryNotFound"/> (suggests <c>tax.create-category</c>),
/// <see cref="FinanceErrors.TaxNoRate"/> (suggests <c>tax.set-rate</c>) or
/// <see cref="FinanceErrors.SetupMissingAccount"/> (suggests <c>tax.update-category</c>); empty on success.
/// </param>
public sealed record TaxResult(TaxCalculation? Calculation, IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when the tax was calculated.</summary>
    public bool Succeeded => Errors.Count == 0;
}

/// <summary>What the tax point slot is asked: the line, the category's rule and the facts.</summary>
/// <param name="Company">The company.</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Direction">Sale or purchase.</param>
/// <param name="Rule">The category's tax point rule.</param>
/// <param name="Facts">The document's dates.</param>
public sealed record TaxPointRequest(CompanyId Company, string Category, TaxDirection Direction, TaxPointRule Rule, TaxPointFacts Facts);

/// <summary>What the tax rate slot is asked: the category, the tax date and what the category's own data says.</summary>
/// <param name="Company">The company.</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Direction">Sale or purchase.</param>
/// <param name="TaxDate">The date the rate is read for: the request's rate date when given, otherwise the tax date.</param>
/// <param name="FromTable">The rate row valid on that date from the category's rate table, or null.</param>
/// <param name="ReportCode">The category's report code, or null.</param>
public sealed record TaxRateRequest(CompanyId Company, string Category, TaxDirection Direction, DateOnly TaxDate, TaxRate? FromTable, string? ReportCode);

/// <summary>
/// What the reporting-date slot is asked (spec slice-3/tax-returns): the line's tax point as the tax point slot gave it,
/// its facts and whether it is a credit memo's line. The answer is the date that decides the line's tax period (the
/// posted tax date); the rate stays the one valid on the tax point.
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="Category">The tax category code.</param>
/// <param name="Direction">Sale or purchase.</param>
/// <param name="TaxPoint">The tax point (from <see cref="TaxSlots.TaxPoint"/>).</param>
/// <param name="Facts">The document's dates, including the posting date when the handler gave it.</param>
/// <param name="CreditMemo">True for a credit memo's line.</param>
public sealed record TaxReportingDateRequest(CompanyId Company, string Category, TaxDirection Direction, DateOnly TaxPoint, TaxPointFacts Facts, bool CreditMemo);

/// <summary>
/// What the party-treatment slot is asked: a party's numbers as a posted document recorded them, and the company's
/// country, so a localization can tell a domestic party from one in another member state of the union or outside it
/// (spec slice-3/tax-returns K57).
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="CompanyCountry">The company's country code, or null.</param>
/// <param name="VatNumber">The party's VAT number as recorded, or null.</param>
/// <param name="RegistrationNumber">The party's registration number as recorded, or null.</param>
public sealed record PartyTreatmentRequest(CompanyId Company, string? CompanyCountry, string? VatNumber, string? RegistrationNumber);

/// <summary>The rate and report code a line uses.</summary>
/// <param name="Rate">The rate row; null when none applies (the engine refuses a taxed treatment without one).</param>
/// <param name="ReportCode">The report code, or null.</param>
public sealed record TaxRateAnswer(TaxRate? Rate, string? ReportCode);

/// <summary>
/// The tax engine's extension points (design: "rate and code provider, tax point defaulter"). Both
/// are chained: the core answers from the category's data (rate table, tax point rule, report
/// code), and any installed localization may refine the answer, e.g. a country rule no data row can
/// express. Chained rather than exclusive so one server can host several countries' packs; a
/// provider refines only requests for companies and categories it knows.
/// </summary>
public static class TaxSlots
{
    /// <summary>The tax point (tax date) of a line; starts from <see cref="TaxDates.Determine"/> of the category's rule.</summary>
    public static readonly ProviderSlot<TaxPointRequest, DateOnly> TaxPoint =
        ProviderSlot.Chained<TaxPointRequest, DateOnly>("finance.tax-point", r => TaxDates.Determine(r.Rule, r.Facts));

    /// <summary>The rate and report code of a line; starts from the category's rate table and report code.</summary>
    public static readonly ProviderSlot<TaxRateRequest, TaxRateAnswer> Rate =
        ProviderSlot.Chained<TaxRateRequest, TaxRateAnswer>("finance.tax-rate", r => new TaxRateAnswer(r.FromTable, r.ReportCode));

    /// <summary>
    /// The date that decides a line's tax period (the posted tax date); starts from the tax point. A localization may
    /// move it, e.g. a late purchase invoice into the period it arrived in (spec slice-3/tax-returns K27). The rate is
    /// still read for the tax point.
    /// </summary>
    public static readonly ProviderSlot<TaxReportingDateRequest, DateOnly> ReportingDate =
        ProviderSlot.Chained<TaxReportingDateRequest, DateOnly>("finance.tax-reporting-date", r => r.TaxPoint);

    /// <summary>
    /// A party's VAT treatment derived from its recorded numbers, for tax returns (spec slice-3/tax-returns K57);
    /// starts from none. The EU localization answers it from the VAT number's prefix.
    /// </summary>
    public static readonly ProviderSlot<PartyTreatmentRequest, PartyVatTreatment?> PartyTreatment =
        ProviderSlot.Chained<PartyTreatmentRequest, PartyVatTreatment?>("finance.party-vat-treatment", _ => null);
}

/// <summary>The tax point of a credit memo's line and the tax date it is reported on (decides its tax period).</summary>
/// <param name="TaxPoint">The category's tax point for the credit memo's own dates.</param>
/// <param name="TaxDate">The date the reporting-date slot gave; the line's tax date.</param>
public readonly record struct CreditMemoTaxDates(DateOnly TaxPoint, DateOnly TaxDate);

/// <summary>The tax date of a credit memo's line, which reverses the invoice's tax and takes only its date from its own facts.</summary>
public static class TaxReporting
{
    /// <summary>
    /// The dates of a credit memo line: the category's tax point for the credit memo's facts, then the reporting-date
    /// slot asked with <see cref="TaxReportingDateRequest.CreditMemo"/> true (spec slice-3/tax-returns K29, K32), as
    /// <see cref="TaxEngine.Calculate"/> asks it for an invoice line. A credit memo is checked against its invoice by
    /// tax point, since an invoice line may be reported later than its tax point (K27).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="category">The line's tax category.</param>
    /// <param name="direction">Sale or purchase.</param>
    /// <param name="facts">The credit memo's dates, with its posting date.</param>
    /// <param name="reads">The read context.</param>
    public static CreditMemoTaxDates CreditMemoDates(CompanyId company, TaxCategoryState category, TaxDirection direction, TaxPointFacts facts, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(category);
        ArgumentNullException.ThrowIfNull(reads);
        var taxPoint = reads.Provide(TaxSlots.TaxPoint, new TaxPointRequest(company, category.Code, direction, category.TaxPoint, facts));
        return new CreditMemoTaxDates(
            taxPoint,
            reads.Provide(TaxSlots.ReportingDate, new TaxReportingDateRequest(company, category.Code, direction, taxPoint, facts, CreditMemo: true)));
    }
}

/// <summary>
/// The country-neutral tax engine: from a line's tax category, base and dates to its tax date, rate,
/// tax amount and tax postings. Pure; reads the category through the context, then asks
/// <see cref="TaxSlots"/> for the tax date and the rate.
/// </summary>
public static class TaxEngine
{
    /// <summary>Calculates the tax of one line.</summary>
    /// <param name="request">The line.</param>
    /// <param name="reads">The read context.</param>
    public static TaxResult Calculate(TaxLineRequest request, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        var field = request.Field;
        var category = Rules.IsCode(request.Category)
            ? reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(request.Company, request.Category))
            : null;
        if (category is null)
        {
            return Refused(TaxHandlers.CategoryNotFound(request.Category, field));
        }

        var taxPoint = reads.Provide(TaxSlots.TaxPoint, new TaxPointRequest(request.Company, category.Code, request.Direction, category.TaxPoint, request.Facts));
        var rateDate = request.RateDate ?? taxPoint;
        var answer = reads.Provide(
            TaxSlots.Rate,
            new TaxRateRequest(request.Company, category.Code, request.Direction, rateDate, category.RateOn(rateDate), category.ReportCode));

        // The date that decides the line's tax period; the rate stays the tax point's (spec slice-3/tax-returns K32).
        var taxDate = reads.Provide(
            TaxSlots.ReportingDate,
            new TaxReportingDateRequest(request.Company, category.Code, request.Direction, taxPoint, request.Facts, request.CreditMemo));

        var charges = category.Treatment switch
        {
            TaxTreatment.Normal => true,
            TaxTreatment.ReverseCharge => request.Direction == TaxDirection.Purchase,
            _ => false,
        };

        if (!charges)
        {
            var noRate = category.Treatment == TaxTreatment.ReverseCharge ? null : answer.Rate?.ValidFrom;
            return Calculated(category, taxPoint, taxDate, 0m, noRate, request.Base, 0m, 0m, [], answer.ReportCode);
        }

        var errors = new List<TypedError>();
        if (answer.Rate is null)
        {
            errors.Add(new TypedError(
                FinanceErrors.TaxNoRate,
                FormattableString.Invariant($"Tax category {category.Code} has no rate valid on {rateDate:yyyy-MM-dd}."),
                field,
                "rate-valid-on-tax-date",
                new SuggestedCommand(Rules.Name<SetTaxRate>(), $"Add a rate to tax category {category.Code} valid from the tax date or earlier.")));
        }

        var debitAccount = request.Direction == TaxDirection.Purchase ? category.DeductibleAccount : null;
        var creditAccount = request.Direction == TaxDirection.Sales
            ? category.PayableAccount
            : category.Treatment == TaxTreatment.ReverseCharge ? category.ReverseChargePayableAccount : null;
        if (request.Direction == TaxDirection.Purchase && debitAccount is null)
        {
            errors.Add(MissingAccount(category.Code, "deductible", "deductible-account-set", field));
        }

        if (request.Direction == TaxDirection.Sales && creditAccount is null)
        {
            errors.Add(MissingAccount(category.Code, "payable", "payable-account-set", field));
        }

        if (request.Direction == TaxDirection.Purchase && category.Treatment == TaxTreatment.ReverseCharge && creditAccount is null)
        {
            errors.Add(MissingAccount(category.Code, "reverse-charge payable", "reverse-charge-payable-account-set", field));
        }

        if (errors.Count > 0)
        {
            return new TaxResult(null, errors);
        }

        var rate = answer.Rate!;
        var tax = decimal.Round(request.Base * rate.Percent / 100m, request.Currency.Decimals, MidpointRounding.AwayFromZero);
        var postings = new List<TaxPosting>();
        if (tax != 0m)
        {
            if (debitAccount is not null)
            {
                postings.Add(new TaxPosting(debitAccount, tax));
            }

            if (creditAccount is not null)
            {
                postings.Add(new TaxPosting(creditAccount, -tax));
            }
        }

        var charged = category.Treatment == TaxTreatment.Normal ? tax : 0m;
        return Calculated(category, taxPoint, taxDate, rate.Percent, rate.ValidFrom, request.Base, tax, charged, postings, answer.ReportCode);
    }

    private static TaxResult Calculated(
        TaxCategoryState category, DateOnly taxPoint, DateOnly taxDate, decimal rate, DateOnly? validFrom, decimal @base, decimal tax, decimal charged, IReadOnlyList<TaxPosting> postings, string? reportCode) =>
        new(new TaxCalculation(category.Code, category.Treatment, taxDate, rate, validFrom, @base, tax, charged, postings, reportCode, category.InvoiceNote, taxPoint == taxDate ? null : taxPoint), []);

    private static TaxResult Refused(TypedError error) => new(null, [error]);

    private static TypedError MissingAccount(string category, string kind, string rule, string? field) => new(
        FinanceErrors.SetupMissingAccount,
        $"Tax category {category} has no {kind} account.",
        field,
        rule,
        new SuggestedCommand(Rules.Name<UpdateTaxCategory>(), $"Set the {kind} account of tax category {category}."),
        ErrorArgs.Of(("setup", category)));
}
