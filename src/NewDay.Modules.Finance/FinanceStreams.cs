using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The event streams of finance setup data. Every key starts with the company id, because books,
/// accounts, tax setup and numbering are per company and the kernel's streams are per tenant.
/// Other modules read finance data through these ids (for example a customer's posting group).
/// </summary>
public static class FinanceStreams
{
    /// <summary>Category of the company stream.</summary>
    public const string CompanyCategory = "finance.company";

    /// <summary>Category of fiscal year streams.</summary>
    public const string FiscalYearCategory = "finance.fiscal-year";

    /// <summary>Category of G/L account streams.</summary>
    public const string AccountCategory = "finance.account";

    /// <summary>Category of dimension streams.</summary>
    public const string DimensionCategory = "finance.dimension";

    /// <summary>Category of dimension value streams.</summary>
    public const string DimensionValueCategory = "finance.dimension-value";

    /// <summary>Category of the global dimension setup stream.</summary>
    public const string GlobalDimensionsCategory = "finance.global-dimensions";

    /// <summary>Category of dimension set streams.</summary>
    public const string DimensionSetCategory = "finance.dimension-set";

    /// <summary>Category of customer posting group streams.</summary>
    public const string CustomerPostingGroupCategory = "finance.customer-posting-group";

    /// <summary>Category of vendor posting group streams.</summary>
    public const string VendorPostingGroupCategory = "finance.vendor-posting-group";

    /// <summary>Category of product posting group streams.</summary>
    public const string ProductPostingGroupCategory = "finance.product-posting-group";

    /// <summary>Category of resource posting group streams.</summary>
    public const string ResourcePostingGroupCategory = "finance.resource-posting-group";

    /// <summary>Category of general posting setup streams.</summary>
    public const string GeneralPostingSetupCategory = "finance.general-posting-setup";

    /// <summary>Category of tax category streams.</summary>
    public const string TaxCategoryCategory = "finance.tax-category";

    /// <summary>Category of currency streams (a currency and its exchange rates).</summary>
    public const string CurrencyCategory = "finance.currency";

    /// <summary>Category of applied setup pack streams.</summary>
    public const string SetupPackCategory = "finance.setup-pack";

    /// <summary>Category of party VAT treatment mapping streams (spec vat-from-item T3).</summary>
    public const string TaxTreatmentMappingCategory = "finance.tax-treatment-mapping";

    /// <summary>Record category of company calendars (versioned master data, spec services J1).</summary>
    public const string CalendarCategory = "finance.calendar";

    /// <summary>Record category of the company's details as a seller (versioned master data, spec seller-master-data).</summary>
    public const string CompanyDetailsCategory = "finance.company-details";

    /// <summary>The company's own stream.</summary>
    /// <param name="company">The company.</param>
    public static StreamId Company(CompanyId company) => StreamId.For(CompanyCategory, company.Value);

    /// <summary>The stream of the fiscal year that starts in <paramref name="startYear"/>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="startYear">The calendar year the fiscal year starts in.</param>
    public static StreamId FiscalYear(CompanyId company, int startYear) =>
        StreamId.For(FiscalYearCategory, Key(company, startYear.ToString("D4", System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The stream of a G/L account.</summary>
    /// <param name="company">The company.</param>
    /// <param name="accountNo">The account number.</param>
    public static StreamId Account(CompanyId company, string accountNo) => StreamId.For(AccountCategory, Key(company, accountNo));

    /// <summary>The stream of a dimension.</summary>
    /// <param name="company">The company.</param>
    /// <param name="dimensionCode">The dimension code.</param>
    public static StreamId Dimension(CompanyId company, string dimensionCode) => StreamId.For(DimensionCategory, Key(company, dimensionCode));

    /// <summary>The stream of one value of a dimension.</summary>
    /// <param name="company">The company.</param>
    /// <param name="dimensionCode">The dimension code.</param>
    /// <param name="valueCode">The value code.</param>
    public static StreamId DimensionValue(CompanyId company, string dimensionCode, string valueCode) =>
        StreamId.For(DimensionValueCategory, Key(company, dimensionCode, valueCode));

    /// <summary>The stream holding which dimensions fill the four global dimension slots.</summary>
    /// <param name="company">The company.</param>
    public static StreamId GlobalDimensions(CompanyId company) => StreamId.For(GlobalDimensionsCategory, company.Value);

    /// <summary>The stream of a registered dimension set.</summary>
    /// <param name="company">The company.</param>
    /// <param name="dimensionSetId">The set id (see <see cref="DimensionSets.IdOf"/>).</param>
    public static StreamId DimensionSet(CompanyId company, long dimensionSetId) =>
        StreamId.For(DimensionSetCategory, Key(company, dimensionSetId.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    /// <summary>The stream of a customer posting group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The group code.</param>
    public static StreamId CustomerPostingGroup(CompanyId company, string code) => StreamId.For(CustomerPostingGroupCategory, Key(company, code));

    /// <summary>The stream of a vendor posting group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The group code.</param>
    public static StreamId VendorPostingGroup(CompanyId company, string code) => StreamId.For(VendorPostingGroupCategory, Key(company, code));

    /// <summary>The stream of a product posting group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The group code.</param>
    public static StreamId ProductPostingGroup(CompanyId company, string code) => StreamId.For(ProductPostingGroupCategory, Key(company, code));

    /// <summary>The stream of a resource posting group.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The group code.</param>
    public static StreamId ResourcePostingGroup(CompanyId company, string code) => StreamId.For(ResourcePostingGroupCategory, Key(company, code));

    /// <summary>The stream of one general posting setup row (business group × product group).</summary>
    /// <param name="company">The company.</param>
    /// <param name="businessGroup">The business posting group code.</param>
    /// <param name="productGroup">The product posting group code.</param>
    public static StreamId GeneralPostingSetup(CompanyId company, string businessGroup, string productGroup) =>
        StreamId.For(GeneralPostingSetupCategory, Key(company, businessGroup, productGroup));

    /// <summary>The stream of a tax category.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The tax category code.</param>
    public static StreamId TaxCategory(CompanyId company, string code) => StreamId.For(TaxCategoryCategory, Key(company, code));

    /// <summary>The stream recording which version of a setup pack a company applied.</summary>
    /// <param name="company">The company.</param>
    /// <param name="packCode">The pack code.</param>
    public static StreamId SetupPack(CompanyId company, string packCode) => StreamId.For(SetupPackCategory, Key(company, packCode));

    /// <summary>The stream of a currency and its exchange rates.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The currency code (three uppercase letters).</param>
    public static StreamId Currency(CompanyId company, string code) => StreamId.For(CurrencyCategory, Key(company, code));

    /// <summary>The stream of a company's mapping for a party VAT treatment (spec vat-from-item T3).</summary>
    /// <param name="company">The company.</param>
    /// <param name="treatment">The treatment.</param>
    public static StreamId TaxTreatmentMapping(CompanyId company, PartyVatTreatment treatment) =>
        StreamId.For(TaxTreatmentMappingCategory, Key(company, TaxCategoryDefaults.Code(treatment)));

    /// <summary>The record of a company calendar.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The calendar code.</param>
    public static StreamId Calendar(CompanyId company, string code) => StreamId.For(CalendarCategory, Key(company, code));

    /// <summary>The record of the company's details as a seller: <c>finance.company-details/{company}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId CompanyDetails(CompanyId company) => StreamId.For(CompanyDetailsCategory, company.Value);

    private static string Key(CompanyId company, params string[] parts) => company.Value.ToString("D") + ":" + string.Join(':', parts);
}
