using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>How a tax category treats a line. Country-neutral; a country pack picks the treatment per category.</summary>
public enum TaxTreatment
{
    /// <summary>The seller charges tax at the category's rate; the buyer deducts it.</summary>
    Normal,

    /// <summary>
    /// The buyer accounts for the tax (self-assessment): the seller charges none; the buyer posts
    /// the tax as payable and, when entitled, as deductible in the same period.
    /// </summary>
    ReverseCharge,

    /// <summary>Taxable at 0% (e.g. exports): reported, no tax.</summary>
    ZeroRated,

    /// <summary>Exempt from tax: reported, no tax.</summary>
    Exempt,

    /// <summary>Outside the scope of tax: not reported as a taxable supply, no tax.</summary>
    OutsideScope,
}

/// <summary>Which facts of a document decide its tax date (tax point). Country-neutral building blocks.</summary>
public enum TaxPointBasis
{
    /// <summary>The document (invoice) date.</summary>
    DocumentDate,

    /// <summary>The supply date (delivery or service performed); the document date when unknown.</summary>
    SupplyDate,

    /// <summary>The earlier of the supply date and the payment date; when either is unknown the other (supply falls back to the document date).</summary>
    EarliestOfSupplyAndPayment,

    /// <summary>The end of the billing period (continuing services); the supply date, then the document date, when unknown.</summary>
    BillingPeriodEnd,

    /// <summary>
    /// The given day of the month after the supply (the document date when the supply date is
    /// unknown), or the document date when that is earlier.
    /// </summary>
    DayOfFollowingMonthOrDocumentDate,

    /// <summary>The payment date (cash accounting); the document date when not yet paid.</summary>
    PaymentDate,
}

/// <summary>A tax point rule: data on the tax category, set by the country pack.</summary>
/// <param name="Basis">Which date decides.</param>
/// <param name="DayOfFollowingMonth">For <see cref="TaxPointBasis.DayOfFollowingMonthOrDocumentDate"/>: the day, 1–28; null otherwise.</param>
public sealed record TaxPointRule(
    [Label("en", "Tax date basis"), Label("et", "Maksustamise kuupäeva alus")] TaxPointBasis Basis,
    [Label("en", "Day of following month"), Label("et", "Järgmise kuu päev")] int? DayOfFollowingMonth = null);

/// <summary>One row of a dated rate table: the rate valid from a date until the next row's date.</summary>
/// <param name="ValidFrom">First day the rate applies (by tax date).</param>
/// <param name="Percent">The rate in percent, 0–100, at most 4 decimals, e.g. <c>24</c>.</param>
public sealed record TaxRate(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate %"), Label("et", "Määr %")] decimal Percent);

/// <summary>
/// Creates a tax category: the tax setup a line uses, which decides its treatment, rate (from a
/// dated rate table), tax accounts, tax point rule, report code and invoice note. Country packs
/// create the categories of their country; the core knows none.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Name">The display name; required.</param>
/// <param name="Treatment">How lines in the category are taxed.</param>
/// <param name="Rates">
/// The dated rate table; any order, no two rows on the same date. A normal category needs at least
/// one row. A reverse-charge category needs rows to self-assess purchases (sales charge no tax).
/// Zero-rated, exempt and out-of-scope categories may have none, and any rows they have must be 0.
/// </param>
/// <param name="TaxPoint">The rule that decides the tax date of a line.</param>
/// <param name="PayableAccount">Account for tax charged on sales (output tax); must exist when given.</param>
/// <param name="DeductibleAccount">Account for tax deducted on purchases (input tax); must exist when given.</param>
/// <param name="ReverseChargePayableAccount">Account for self-assessed tax on reverse-charged purchases; must exist when given.</param>
/// <param name="ReportCode">The country's transaction type code for tax returns, e.g. from the tax authority's code list; null when none.</param>
/// <param name="InvoiceNote">Text the invoice must show for this category (legal basis, reverse-charge note); null when none.</param>
[ContractName("tax.create-category")]
[Keywords("en", "vat", "sales tax")]
[Keywords("et", "käibemaks", "km", "maksukategooria")]
[Label("en", "Create tax category")]
[Label("et", "Loo maksukategooria")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateTaxCategory(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Tax treatment"), Label("et", "Maksustamise viis")] TaxTreatment Treatment,
    [Label("en", "Rates"), Label("et", "Määrad")] IReadOnlyList<TaxRate> Rates,
    [Label("en", "Tax point rule"), Label("et", "Maksustamise hetke reegel")] TaxPointRule TaxPoint,
    [Label("en", "Tax payable account"), Label("et", "Tasumisele kuuluva maksu konto")] string? PayableAccount = null,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount = null,
    [Label("en", "Reverse charge payable account"), Label("et", "Pöördmaksustatud maksu konto")] string? ReverseChargePayableAccount = null,
    [Label("en", "Report code"), Label("et", "Aruande kood")] string? ReportCode = null,
    [Label("en", "Invoice note"), Label("et", "Märkus arvel")] string? InvoiceNote = null) : Command(CommandId);

/// <summary>
/// Changes a tax category's settings (not its rates: use <see cref="SetTaxRate"/>). Fields left null
/// stay as they are; every change makes a new version. The treatment cannot change: create a new
/// category instead, so posted lines keep their meaning.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The category code.</param>
/// <param name="Name">The new name, or null to keep it.</param>
/// <param name="TaxPoint">The new tax point rule, or null to keep it.</param>
/// <param name="PayableAccount">The new payable account, or null to keep it.</param>
/// <param name="DeductibleAccount">The new deductible account, or null to keep it.</param>
/// <param name="ReverseChargePayableAccount">The new reverse-charge payable account, or null to keep it.</param>
/// <param name="ReportCode">The new report code, or null to keep it.</param>
/// <param name="InvoiceNote">The new invoice note, or null to keep it.</param>
[ContractName("tax.update-category")]
[Keywords("en", "vat")]
[Keywords("et", "käibemaks", "km")]
[Label("en", "Change tax category")]
[Label("et", "Muuda maksukategooriat")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record UpdateTaxCategory(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood"), Reference(FinanceReadNames.TaxCategory)] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string? Name = null,
    [Label("en", "Tax point rule"), Label("et", "Maksustamise hetke reegel")] TaxPointRule? TaxPoint = null,
    [Label("en", "Tax payable account"), Label("et", "Tasumisele kuuluva maksu konto")] string? PayableAccount = null,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount = null,
    [Label("en", "Reverse charge payable account"), Label("et", "Pöördmaksustatud maksu konto")] string? ReverseChargePayableAccount = null,
    [Label("en", "Report code"), Label("et", "Aruande kood")] string? ReportCode = null,
    [Label("en", "Invoice note"), Label("et", "Märkus arvel")] string? InvoiceNote = null) : Command(CommandId);

/// <summary>
/// Adds a row to a tax category's dated rate table, or replaces the row valid from the same date.
/// Lines already posted keep the rate they were posted with.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Category">The category code.</param>
/// <param name="ValidFrom">First day the rate applies.</param>
/// <param name="Percent">The rate in percent, 0–100, at most 4 decimals; must be 0 for zero-rated, exempt and out-of-scope categories.</param>
[ContractName("tax.set-rate")]
[Keywords("en", "vat", "vat rate")]
[Keywords("et", "käibemaks", "km", "käibemaksumäär")]
[Label("en", "Set tax rate")]
[Label("et", "Määra maksumäär")]
public sealed record SetTaxRate(
    Guid CommandId,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string Category,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate %"), Label("et", "Määr %")] decimal Percent) : Command(CommandId);

/// <summary>A tax category was created (version 1).</summary>
/// <param name="Code">The category code.</param>
/// <param name="Name">The name.</param>
/// <param name="Treatment">The treatment.</param>
/// <param name="Rates">The rate table, ordered by date.</param>
/// <param name="TaxPoint">The tax point rule.</param>
/// <param name="PayableAccount">The payable account, or null.</param>
/// <param name="DeductibleAccount">The deductible account, or null.</param>
/// <param name="ReverseChargePayableAccount">The reverse-charge payable account, or null.</param>
/// <param name="ReportCode">The report code, or null.</param>
/// <param name="InvoiceNote">The invoice note, or null.</param>
[ContractName("tax.category-created")]
[Label("et", "Maksukategooria loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxCategoryCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Tax treatment"), Label("et", "Maksustamise viis")] TaxTreatment Treatment,
    [Label("en", "Rates"), Label("et", "Määrad")] IReadOnlyList<TaxRate> Rates,
    [Label("en", "Tax point rule"), Label("et", "Maksustamise hetke reegel")] TaxPointRule TaxPoint,
    [Label("en", "Tax payable account"), Label("et", "Tasumisele kuuluva maksu konto")] string? PayableAccount,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount,
    [Label("en", "Reverse charge payable account"), Label("et", "Pöördmaksustatud maksu konto")] string? ReverseChargePayableAccount,
    [Label("en", "Report code"), Label("et", "Aruande kood")] string? ReportCode,
    [Label("en", "Invoice note"), Label("et", "Märkus arvel")] string? InvoiceNote) : Event;

/// <summary>A tax category's settings changed; carries the whole new version of the settings (rates are unchanged).</summary>
/// <param name="Code">The category code.</param>
/// <param name="Version">The new version.</param>
/// <param name="Name">The name.</param>
/// <param name="TaxPoint">The tax point rule.</param>
/// <param name="PayableAccount">The payable account, or null.</param>
/// <param name="DeductibleAccount">The deductible account, or null.</param>
/// <param name="ReverseChargePayableAccount">The reverse-charge payable account, or null.</param>
/// <param name="ReportCode">The report code, or null.</param>
/// <param name="InvoiceNote">The invoice note, or null.</param>
[ContractName("tax.category-updated")]
[Label("et", "Maksukategooria muudetud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxCategoryUpdated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Tax point rule"), Label("et", "Maksustamise hetke reegel")] TaxPointRule TaxPoint,
    [Label("en", "Tax payable account"), Label("et", "Tasumisele kuuluva maksu konto")] string? PayableAccount,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount,
    [Label("en", "Reverse charge payable account"), Label("et", "Pöördmaksustatud maksu konto")] string? ReverseChargePayableAccount,
    [Label("en", "Report code"), Label("et", "Aruande kood")] string? ReportCode,
    [Label("en", "Invoice note"), Label("et", "Märkus arvel")] string? InvoiceNote) : Event;

/// <summary>A rate was added to a category's rate table, or replaced the row of the same date.</summary>
/// <param name="Category">The category code.</param>
/// <param name="Version">The category's new version.</param>
/// <param name="ValidFrom">First day the rate applies.</param>
/// <param name="Percent">The rate in percent.</param>
[ContractName("tax.rate-set")]
[Label("et", "Maksumäär määratud")]
public sealed record TaxRateSet(
    [Label("en", "Tax category"), Label("et", "Maksukategooria")] string Category,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate %"), Label("et", "Määr %")] decimal Percent) : Event;

/// <summary>The state of a tax category.</summary>
/// <param name="Code">The category code.</param>
/// <param name="Name">The name.</param>
/// <param name="Treatment">The treatment.</param>
/// <param name="Rates">The rate table, ordered by <see cref="TaxRate.ValidFrom"/>.</param>
/// <param name="TaxPoint">The tax point rule.</param>
/// <param name="PayableAccount">The payable account, or null.</param>
/// <param name="DeductibleAccount">The deductible account, or null.</param>
/// <param name="ReverseChargePayableAccount">The reverse-charge payable account, or null.</param>
/// <param name="ReportCode">The report code, or null.</param>
/// <param name="InvoiceNote">The invoice note, or null.</param>
/// <param name="Version">The version: 1 after creation, plus one per change (settings or rate).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxCategoryState(
    string Code,
    string Name,
    TaxTreatment Treatment,
    IReadOnlyList<TaxRate> Rates,
    TaxPointRule TaxPoint,
    string? PayableAccount,
    string? DeductibleAccount,
    string? ReverseChargePayableAccount,
    string? ReportCode,
    string? InvoiceNote,
    long Version)
{
    /// <summary>The rate valid on <paramref name="taxDate"/>: the row with the latest date not after it; null when none.</summary>
    /// <param name="taxDate">The tax date.</param>
    public TaxRate? RateOn(DateOnly taxDate) => Rates.LastOrDefault(r => r.ValidFrom <= taxDate);
}
