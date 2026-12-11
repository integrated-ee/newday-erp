using NewDay.Kernel;

namespace NewDay.Modules.Finance;

// docs/specs/ui-polish.md U40-U48 (#249): the setup behind a posting can be looked at. Each type is both the row of its
// setup list and the values of its record, except tax categories, whose record also shows the dated rate table.

/// <summary>A customer posting group as its list and record show it.</summary>
/// <param name="Id">The code (the record id).</param>
/// <param name="Code">The group code, e.g. DOMESTIC.</param>
/// <param name="Description">The description.</param>
/// <param name="ReceivablesAccount">The receivables account number, or null when not set up.</param>
/// <param name="ReceivablesAccountName">The receivables account's name, or null.</param>
[Label("en", "Customer posting groups")]
[Label("et", "Kliendi konteerimisgrupid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CustomerPostingGroupRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Receivables account"), Label("et", "Nõuete konto")] string? ReceivablesAccount,
    [Label("en", "Receivables account name"), Label("et", "Nõuete konto nimi")] string? ReceivablesAccountName);

/// <summary>A vendor posting group as its list and record show it.</summary>
/// <param name="Id">The code (the record id).</param>
/// <param name="Code">The group code.</param>
/// <param name="Description">The description.</param>
/// <param name="PayablesAccount">The payables account number, or null when not set up.</param>
/// <param name="PayablesAccountName">The payables account's name, or null.</param>
[Label("en", "Vendor posting groups")]
[Label("et", "Hankija konteerimisgrupid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record VendorPostingGroupRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Payables account"), Label("et", "Võlgade konto")] string? PayablesAccount,
    [Label("en", "Payables account name"), Label("et", "Võlgade konto nimi")] string? PayablesAccountName);

/// <summary>A product posting group as its list and record show it.</summary>
/// <param name="Id">The code (the record id).</param>
/// <param name="Code">The group code, e.g. SERVICES.</param>
/// <param name="Description">The description (names revenue lines).</param>
[Label("en", "Product posting groups")]
[Label("et", "Toote konteerimisgrupid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProductPostingGroupRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description);

/// <summary>A row of the general posting setup (business group × product group → accounts) as its list and record show it.</summary>
/// <param name="Id"><c>{business}:{product}</c> (the record id).</param>
/// <param name="BusinessGroup">The business posting group code.</param>
/// <param name="ProductGroup">The product posting group code.</param>
/// <param name="SalesAccount">The sales (revenue) account, or null when not set up.</param>
/// <param name="SalesAccountName">The sales account's name, or null.</param>
/// <param name="PurchaseAccount">The purchase (expense) account, or null when not set up.</param>
/// <param name="PurchaseAccountName">The purchase account's name, or null.</param>
[Label("en", "General posting setup")]
[Label("et", "Üldine konteerimisseadistus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record GeneralPostingSetupRow(
    [Hidden] string Id,
    [Label("en", "Business posting group"), Label("et", "Äri konteerimisgrupp"), Searchable, Sortable(SortOrder.Ascending), Filter] string BusinessGroup,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Searchable, Sortable, Filter] string ProductGroup,
    [Label("en", "Sales account"), Label("et", "Müügikonto")] string? SalesAccount,
    [Label("en", "Sales account name"), Label("et", "Müügikonto nimi")] string? SalesAccountName,
    [Label("en", "Purchase account"), Label("et", "Ostukonto")] string? PurchaseAccount,
    [Label("en", "Purchase account name"), Label("et", "Ostukonto nimi")] string? PurchaseAccountName);

/// <summary>A row of the tax category list.</summary>
/// <param name="Id">The code (the record id).</param>
/// <param name="Code">The category code, e.g. STANDARD.</param>
/// <param name="Name">The name.</param>
/// <param name="Treatment">The tax treatment: <c>normal</c>, <c>reverse-charge</c>, <c>zero-rated</c>, <c>exempt</c> or <c>outside-scope</c>.</param>
/// <param name="CurrentRate">The rate in percent valid on the read's today, or null when no row is valid yet.</param>
/// <param name="CurrentRateValidFrom">The first day of that rate, or null.</param>
/// <param name="PayableAccount">The tax payable account, or null.</param>
/// <param name="DeductibleAccount">The tax deductible account, or null.</param>
[Label("en", "Tax categories")]
[Label("et", "Maksukategooriad")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxCategoryListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable] string Name,
    [Label("en", "Tax treatment"), Label("et", "Maksustamise viis"), Option("normal", "en", "Normal"), Option("normal", "et", "Tavaline"), Option("reverse-charge", "en", "Reverse charge"), Option("reverse-charge", "et", "Pöördmaksustamine"), Option("zero-rated", "en", "Zero-rated"), Option("zero-rated", "et", "Nullmääraga"), Option("exempt", "en", "Exempt"), Option("exempt", "et", "Maksuvaba"), Option("outside-scope", "en", "Outside scope"), Option("outside-scope", "et", "Maksustamisväline"), Filter] string Treatment,
    [Label("en", "Rate % today"), Label("et", "Määr % täna"), Scale(4)] decimal? CurrentRate,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly? CurrentRateValidFrom,
    [Label("en", "Tax payable account"), Label("et", "Tasumisele kuuluva maksu konto")] string? PayableAccount,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount);

/// <summary>One row of a tax category's dated rate table on its record.</summary>
/// <param name="ValidFrom">First day the rate applies.</param>
/// <param name="Percent">The rate in percent.</param>
[Label("en", "Rate")]
[Label("et", "Määr")]
public sealed record TaxRateRow(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Rate %"), Label("et", "Määr %"), Scale(4)] decimal Percent);

/// <summary>A tax category as its record shows it: the settings and the whole dated rate table.</summary>
/// <param name="Code">The category code.</param>
/// <param name="Name">The name.</param>
/// <param name="Treatment">The tax treatment (values as on <see cref="TaxCategoryListRow.Treatment"/>).</param>
/// <param name="CurrentRate">The rate valid on the read's today, or null.</param>
/// <param name="Rates">The rate table, oldest first.</param>
/// <param name="PayableAccount">The tax payable account, or null.</param>
/// <param name="DeductibleAccount">The tax deductible account, or null.</param>
/// <param name="ReverseChargePayableAccount">The reverse-charge payable account, or null.</param>
/// <param name="ReportCode">The report code, or null.</param>
/// <param name="InvoiceNote">The invoice note, or null.</param>
[Label("en", "Tax category")]
[Label("et", "Maksukategooria")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record TaxCategoryView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Tax treatment"), Label("et", "Maksustamise viis"), Option("normal", "en", "Normal"), Option("normal", "et", "Tavaline"), Option("reverse-charge", "en", "Reverse charge"), Option("reverse-charge", "et", "Pöördmaksustamine"), Option("zero-rated", "en", "Zero-rated"), Option("zero-rated", "et", "Nullmääraga"), Option("exempt", "en", "Exempt"), Option("exempt", "et", "Maksuvaba"), Option("outside-scope", "en", "Outside scope"), Option("outside-scope", "et", "Maksustamisväline")] string Treatment,
    [Label("en", "Rate % today"), Label("et", "Määr % täna"), Scale(4), Importance(FieldImportance.Primary)] decimal? CurrentRate,
    [Label("en", "Rates"), Label("et", "Määrad")] IReadOnlyList<TaxRateRow> Rates,
    [Label("en", "Tax payable account"), Label("et", "Tasumisele kuuluva maksu konto")] string? PayableAccount,
    [Label("en", "Tax deductible account"), Label("et", "Sisendmaksu konto")] string? DeductibleAccount,
    [Label("en", "Reverse charge payable account"), Label("et", "Pöördmaksustatud maksu konto")] string? ReverseChargePayableAccount,
    [Label("en", "Report code"), Label("et", "Aruande kood")] string? ReportCode,
    [Label("en", "Invoice note"), Label("et", "Märkus arvel")] string? InvoiceNote);

/// <summary>An accounting period as its list and record show it.</summary>
/// <param name="Id">The first day, <c>yyyy-MM-dd</c> (the record id).</param>
/// <param name="Start">First day, inclusive.</param>
/// <param name="End">Last day, inclusive.</param>
/// <param name="Status"><c>open</c>, <c>soft-closed</c> or <c>closed</c>.</param>
/// <param name="AllowedCommands">While soft-closed, the commands that may still post, comma-separated; null otherwise.</param>
[Label("en", "Accounting periods")]
[Label("et", "Aruandeperioodid")]
public sealed record AccountingPeriodRow(
    [Hidden] string Id,
    [Label("en", "Starting date"), Label("et", "Alguskuupäev"), Sortable(SortOrder.Descending), RangeFilter] DateOnly Start,
    [Label("en", "Ending date"), Label("et", "Lõppkuupäev")] DateOnly End,
    [Label("en", "Status"), Label("et", "Olek"), Option("open", "en", "Open"), Option("open", "et", "Avatud"), Option("soft-closed", "en", "Soft-closed"), Option("soft-closed", "et", "Osaliselt suletud"), Option("closed", "en", "Closed"), Option("closed", "et", "Suletud"), Filter] string Status,
    [Label("en", "Commands allowed"), Label("et", "Lubatud käsud")] string? AllowedCommands);

/// <summary>A number series as its list and record show it.</summary>
/// <param name="Id">The code (the record id).</param>
/// <param name="Code">The series code, e.g. SI.</param>
/// <param name="Prefix">The text before the sequence, e.g. <c>SI-</c>.</param>
/// <param name="Width">The zero-padding width; 0 for none.</param>
/// <param name="LastNumber">The last number drawn (committed), formatted, e.g. <c>SI-2</c>; null while the last sequence is 0.</param>
/// <param name="NextNumber">The number the next draw gets, formatted, e.g. <c>SI-3</c>.</param>
/// <param name="Family">The family's base (the code before its first ".", e.g. <c>SI</c> for <c>SI.2026</c>) of a series that
/// <c>number-series.prefixes/{company}</c> lists as a member; null for a base, a legacy code and while the company's record is
/// absent or not indexed (docs/specs/reservation-due-date-numbering-rules.md Model §4, #626).</param>
[Label("en", "Number series")]
[Label("et", "Numbriseeriad")]
public sealed record NumberSeriesRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Prefix"), Label("et", "Eesliide"), Searchable] string Prefix,
    [Label("en", "Width"), Label("et", "Pikkus")] int Width,
    [Label("en", "Last number used"), Label("et", "Viimati kasutatud number")] string? LastNumber,
    [Label("en", "Next number"), Label("et", "Järgmine number"), Importance(FieldImportance.Primary)] string NextNumber,
    [Label("en", "Family"), Label("et", "Pere")] string? Family = null);
