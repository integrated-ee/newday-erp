using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Names of the finance module's read surface.</summary>
public static class FinanceReadNames
{
    /// <summary>The companies of the tenant (tenant-wide; served by <c>GET /companies</c>, not by <c>/queries</c>); rows <see cref="CompanyRow"/>.</summary>
    public const string CompanyList = "company.list";

    /// <summary>Lookup of customer posting groups: id = code, label = code, detail = description.</summary>
    public const string CustomerPostingGroup = "customer-posting-group";

    /// <summary>Lookup of tax categories: id = code, label = code, detail = name.</summary>
    public const string TaxCategory = "tax-category";

    /// <summary>Lookup of product posting groups (with a record, or used in the general posting setup): id = label = code, detail = description.</summary>
    public const string ProductGroup = "product-posting-group";

    /// <summary>
    /// Lookup of currencies: the base currency first, then the created currencies by code; id = label = code, detail = name.
    /// Also the currency record (<c>/records/currency/{code}</c>, <see cref="CurrencyView"/>).
    /// </summary>
    public const string Currency = "currency";

    /// <summary>The countries a party or company may have, by code (lookup only; <see cref="CountryCodes"/>, #1014).</summary>
    public const string Country = "country";

    /// <summary>The account record (<c>/records/account/{no}</c>) and the lookup of every account: id = label = number, detail = name (spec A6, A17).</summary>
    public const string Account = "account";

    /// <summary>Lookup of the accounts a document line may post to (not blocked, direct posting allowed): id = label = number, detail = name (spec A18).</summary>
    public const string PostingAccount = "posting-account";

    /// <summary>The chart of accounts, by number, with each account's balance (spec A1–A5).</summary>
    public const string AccountList = "account.list";

    /// <summary>The journal lines of one account, newest posting first; filter <c>account</c> (spec A8).</summary>
    public const string AccountJournalLines = "account.journal-line-list";

    /// <summary>The created currencies of the company, by code, with their latest rate; rows <see cref="CurrencyListRow"/>.</summary>
    public const string CurrencyList = "currency.list";

    /// <summary>The calendar record and lookup (spec services J64).</summary>
    public const string Calendar = "calendar";

    /// <summary>The calendar list (spec services J64).</summary>
    public const string CalendarList = "calendar.list";
    /// <summary>The vendor posting group record (<c>/records/vendor-posting-group/{code}</c>, docs/specs/ui-polish.md U41).</summary>
    public const string VendorPostingGroup = "vendor-posting-group";

    /// <summary>The resource posting group record (<c>/records/resource-posting-group/{code}</c>) and lookup (spec posting-groups-setup PG9).</summary>
    public const string ResourcePostingGroup = "resource-posting-group";

    /// <summary>A party VAT treatment mapping record (<c>/records/tax-treatment-mapping/{eu|non-eu}</c>, spec posting-groups-setup PG21).</summary>
    public const string TaxTreatmentMapping = "tax-treatment-mapping";

    /// <summary>A general posting setup row's record (<c>/records/general-posting-setup/{business}:{product}</c>, U42).</summary>
    public const string GeneralPostingSetup = "general-posting-setup";

    /// <summary>An accounting period's record (<c>/records/accounting-period/{start, yyyy-MM-dd}</c>, U44).</summary>
    public const string AccountingPeriod = "accounting-period";

    /// <summary>A number series' record (<c>/records/number-series/{code}</c>, U46).</summary>
    public const string NumberSeries = "number-series";

    /// <summary>
    /// Lookup of business posting groups for the general posting setup: the customer and the vendor posting groups by code,
    /// each code once; id = label = code, detail = description (U47).
    /// </summary>
    public const string BusinessPostingGroup = "business-posting-group";

    /// <summary>Customer posting groups by code; rows <see cref="CustomerPostingGroupRow"/> (U40).</summary>
    public const string CustomerPostingGroupList = "customer-posting-group.list";

    /// <summary>Vendor posting groups by code; rows <see cref="VendorPostingGroupRow"/> (U41).</summary>
    public const string VendorPostingGroupList = "vendor-posting-group.list";

    /// <summary>Product posting groups by code; rows <see cref="ProductPostingGroupRow"/> (U41).</summary>
    public const string ProductPostingGroupList = "product-posting-group.list";

    /// <summary>Resource posting groups by code; rows <see cref="ResourcePostingGroupRow"/> (spec posting-groups-setup PG9).</summary>
    public const string ResourcePostingGroupList = "resource-posting-group.list";

    /// <summary>Party VAT treatment mappings by treatment; rows <see cref="TaxTreatmentMappingListRow"/> (spec posting-groups-setup PG20).</summary>
    public const string TaxTreatmentMappingList = "tax-treatment-mapping.list";

    /// <summary>The general posting setup by business group, then product group; rows <see cref="GeneralPostingSetupRow"/> (U42).</summary>
    public const string GeneralPostingSetupList = "general-posting-setup.list";

    /// <summary>Tax categories by code with the rate valid today; rows <see cref="TaxCategoryListRow"/> (U43).</summary>
    public const string TaxCategoryList = "tax-category.list";

    /// <summary>The company's accounting periods, latest first; rows <see cref="AccountingPeriodRow"/> (U44).</summary>
    public const string AccountingPeriodList = "accounting-period.list";

    /// <summary>The company's number series by code with the last and next number; rows <see cref="NumberSeriesRow"/> (U46).</summary>
    public const string NumberSeriesList = "number-series.list";
}

/// <summary>A row of <see cref="FinanceReadNames.CompanyList"/>.</summary>
/// <param name="Id">The company id ("D" format).</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="BaseCurrency">The base currency.</param>
/// <param name="Country">The country code.</param>
/// <param name="TimeZone">The company's IANA time zone, or null (spec company-time-zone Z15).</param>
[Label("en", "Companies")]
[Label("et", "Ettevõtted")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CompanyRow(
    [Hidden] string Id,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNumber,
    [Label("en", "Base currency"), Label("et", "Põhivaluuta")] string BaseCurrency,
    [Label("en", "Country"), Label("et", "Riik")] string Country,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string? TimeZone = null);
