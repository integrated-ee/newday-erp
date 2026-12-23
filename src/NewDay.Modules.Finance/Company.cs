using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Creates a company of the tenant: its name, base (accounting) currency and country. The company
/// is the subject of the command, so its id is in the payload; this is a tenant-level command
/// (identity runs it with an empty company in the context). The context's company must be empty or
/// the new company itself.
/// <para>
/// When the context's company is the new company, the first fiscal year opens in the same plan: a
/// <see cref="FiscalYearOpened"/> event, then one kernel <c>period.open</c> step per month. When the
/// context's company is empty, open the fiscal year afterwards with <see cref="OpenFiscalYear"/> in
/// the new company. Handlers have no clock, so the caller passes the first day of the first fiscal
/// year (the UI and agents default it to 1 January of the current year).
/// </para>
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CompanyId">The new company's id, chosen by the caller; not empty.</param>
/// <param name="Name">The legal name; required.</param>
/// <param name="RegistrationNo">The business register code; optional.</param>
/// <param name="BaseCurrency">ISO 4217 code of the accounting currency, e.g. <c>EUR</c>.</param>
/// <param name="Country">ISO 3166-1 alpha-2 code of the country the company is registered in; picks the setup pack and the tax rules that fit.</param>
/// <param name="FiscalYearStart">First day of the first fiscal year; must be the first day of a month.</param>
/// <param name="BaseCurrencyDecimals">Decimals of amounts in the base currency, 0–4.</param>
/// <param name="TimeZone">
/// The company's IANA time zone, e.g. <c>Europe/Berlin</c>: "today" for the company is the date there. Optional: when
/// omitted or blank, the country's localization pack proposes it (slot <see cref="CompanyTimeZones.CountryDefault"/>);
/// with no proposal the company has none and "today" is the UTC date (spec company-time-zone Z1–Z5).
/// </param>
[ContractName("company.create")]
[Keywords("en", "new company")]
[Keywords("et", "uus ettevõte")]
[Label("en", "Create company")]
[Label("et", "Loo ettevõte")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateCompany(
    Guid CommandId,
    [Label("en", "Company"), Label("et", "Ettevõte"), NewId] Guid CompanyId,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNo,
    [Label("en", "Base currency"), Label("et", "Põhivaluuta")] string BaseCurrency,
    [Label("en", "Country"), Label("et", "Riik"), Hint("en", "Two-letter ISO 3166 country code."), Hint("et", "Kahetäheline ISO 3166 riigikood."), Reference(FinanceReadNames.Country)] string Country,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly FiscalYearStart,
    [Label("en", "Base currency decimals"), Label("et", "Põhivaluuta komakohad")] int BaseCurrencyDecimals = 2,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string? TimeZone = null) : Command(CommandId), ICreatesCompany;

/// <summary>
/// Sets the time zone of the context's company (spec company-time-zone Z7–Z14): "today" for the company — date
/// shortcuts, "as of today" reads, the zone of new schedules — is the date in this zone from then on. Stored dates do
/// not change. A new version of the company, shown in its History; setting the zone it already has saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="TimeZone">An IANA time zone id, e.g. <c>Europe/Berlin</c> or <c>UTC</c>; required.</param>
/// <param name="ExpectedVersion">The company version the change was made against, or null to skip the check.</param>
[ContractName("company.set-time-zone")]
[RequiresReason]
[Keywords("en", "today", "timezone")]
[Keywords("et", "täna", "ajatsoon")]
[Label("en", "Set company time zone")]
[Label("et", "Määra ettevõtte ajavöönd")]
public sealed record SetCompanyTimeZone(
    Guid CommandId,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string TimeZone,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Corrects the country of the context's company (spec parties section 9, #1017): a new version of the company, shown in its
/// History. Refused once something was made for the country: a country pack applied, a tax return or an annual report filed.
/// The country it already has saves nothing; the time zone and posted documents stay as they are. Only a person corrects it,
/// as with <c>company.set-details</c>: it is part of the seller's address on e-invoices.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Country">ISO 3166-1 alpha-2 country code; required.</param>
/// <param name="ExpectedVersion">The company version the change was made against, or null to skip the check.</param>
[ContractName("company.set-country")]
[ConsequenceClass(ConsequenceClass.Address)]
[RequiresReason]
[Keywords("en", "wrong country")]
[Keywords("et", "vale riik")]
[Label("en", "Correct company country")]
[Label("et", "Paranda ettevõtte riik")]
public sealed record SetCompanyCountry(
    Guid CommandId,
    [Label("en", "Country"), Label("et", "Riik"), Hint("en", "Two-letter ISO 3166 country code."), Hint("et", "Kahetäheline ISO 3166 riigikood."), Reference(FinanceReadNames.Country)] string Country,
    [Label("en", "Expected version"), Label("et", "Oodatav versioon")] long? ExpectedVersion = null) : Command(CommandId);

/// <summary>
/// Opens a fiscal year of the context's company: twelve monthly accounting periods from
/// <paramref name="Start"/>, opened as kernel <c>period.open</c> steps of the same plan. The year starts
/// in the month of the company's <see cref="CompanyState.FiscalYearStart"/>. Refused when any day of
/// the year is already in a period, or when the company has periods and the year does not directly
/// follow or precede them (no gaps between years).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Start">First day of the fiscal year; must be the first day of a month.</param>
[ContractName("company.open-fiscal-year")]
[Keywords("en", "period", "accounting year")]
[Keywords("et", "periood", "aasta avamine")]
[Label("en", "Open fiscal year")]
[Label("et", "Ava majandusaasta")]
public sealed record OpenFiscalYear(
    Guid CommandId,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly Start) : Command(CommandId);

/// <summary>A company was created.</summary>
/// <param name="CompanyId">The company's id.</param>
/// <param name="Name">The legal name.</param>
/// <param name="RegistrationNo">The business register code, or null.</param>
/// <param name="BaseCurrency">ISO 4217 code of the accounting currency.</param>
/// <param name="BaseCurrencyDecimals">Decimals of amounts in the base currency.</param>
/// <param name="Country">ISO 3166-1 alpha-2 country code.</param>
/// <param name="FiscalYearStart">First day of the first fiscal year.</param>
/// <param name="TimeZone">The company's IANA time zone, or null (events stored before #225 have none).</param>
[ContractName("company.created")]
[Label("et", "Ettevõte loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CompanyCreated(
    [Label("en", "Company"), Label("et", "Ettevõte")] Guid CompanyId,
    [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Registration number"), Label("et", "Registrikood")] string? RegistrationNo,
    [Label("en", "Base currency"), Label("et", "Põhivaluuta")] string BaseCurrency,
    [Label("en", "Base currency decimals"), Label("et", "Põhivaluuta komakohad")] int BaseCurrencyDecimals,
    [Label("en", "Country"), Label("et", "Riik")] string Country,
    [Label("en", "Fiscal year start"), Label("et", "Majandusaasta algus")] DateOnly FiscalYearStart,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string? TimeZone = null) : Event;

/// <summary>The company's time zone was set (spec company-time-zone Z7).</summary>
/// <param name="CompanyId">The company.</param>
/// <param name="TimeZone">The new IANA time zone.</param>
/// <param name="PreviousTimeZone">The zone before, or null when the company had none.</param>
[ContractName("company.time-zone-changed")]
[Label("et", "Ettevõtte ajavöönd muudetud")]
public sealed record CompanyTimeZoneChanged(
    [Label("en", "Company"), Label("et", "Ettevõte")] Guid CompanyId,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string TimeZone,
    [Label("en", "Previous time zone"), Label("et", "Eelmine ajavöönd")] string? PreviousTimeZone) : Event;

/// <summary>The company's country was corrected (spec parties P70).</summary>
/// <param name="CompanyId">The company.</param>
/// <param name="Country">The new ISO 3166-1 alpha-2 country code.</param>
/// <param name="PreviousCountry">The country before.</param>
[ContractName("company.country-changed")]
[Label("et", "Ettevõtte riik muudetud")]
public sealed record CompanyCountryChanged(
    [Label("en", "Company"), Label("et", "Ettevõte")] Guid CompanyId,
    [Label("en", "Country"), Label("et", "Riik")] string Country,
    [Label("en", "Previous country"), Label("et", "Eelmine riik")] string PreviousCountry) : Event;

/// <summary>
/// A fiscal year was opened. A same-transaction reactor follows it with one kernel
/// <c>period.open</c> per month, whose command ids come from <see cref="FiscalYears.OpenPeriodCommandId(TenantId, CompanyId, DateOnly)"/>.
/// </summary>
/// <param name="CompanyId">The company.</param>
/// <param name="Start">First day of the fiscal year.</param>
/// <param name="End">Last day of the fiscal year.</param>
[ContractName("company.fiscal-year-opened")]
[Label("et", "Majandusaasta avatud")]
public sealed record FiscalYearOpened(
    [Label("en", "Company"), Label("et", "Ettevõte")] Guid CompanyId,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly Start,
    [Label("en", "End date"), Label("et", "Lõppkuupäev")] DateOnly End) : Event;

/// <summary>The state of a company.</summary>
/// <param name="CompanyId">The company's id.</param>
/// <param name="Name">The legal name.</param>
/// <param name="RegistrationNo">The business register code, or null.</param>
/// <param name="BaseCurrency">ISO 4217 code of the accounting currency.</param>
/// <param name="BaseCurrencyDecimals">Decimals of amounts in the base currency.</param>
/// <param name="Country">ISO 3166-1 alpha-2 country code.</param>
/// <param name="FiscalYearStart">First day of the first fiscal year; later fiscal years start on the same day and month.</param>
/// <param name="Version">1 after creation; increases with every change.</param>
/// <param name="TimeZone">The company's IANA time zone, or null ("today" is then the UTC date on the server).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CompanyState(
    Guid CompanyId,
    string Name,
    string? RegistrationNo,
    string BaseCurrency,
    int BaseCurrencyDecimals,
    string Country,
    DateOnly FiscalYearStart,
    long Version,
    string? TimeZone = null)
{
    /// <summary>The accounting currency with its precision, for journal entries.</summary>
    public Currency AccountingCurrency() => new(BaseCurrency, BaseCurrencyDecimals);
}

/// <summary>The state of a fiscal year. Its periods, and their open or closed state, are the kernel's (<see cref="Periods.Calendar"/>).</summary>
/// <param name="Start">First day.</param>
/// <param name="End">Last day.</param>
public sealed record FiscalYearState(DateOnly Start, DateOnly End);

/// <summary>Fiscal year helpers.</summary>
public static class FiscalYears
{
    /// <summary>
    /// The command id of the <c>period.open</c> step for the month starting on <paramref name="start"/> in
    /// <paramref name="tenant"/>: <c>DerivedIds.For(tenant, "fiscal-year-period", company, start yyyy-MM-dd)</c>, a
    /// reserved UUID version 8 (spec kernel-ids-audit K4).
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="start">First day of the period.</param>
    public static Guid OpenPeriodCommandId(TenantId tenant, CompanyId company, DateOnly start) =>
        DerivedIds.For(tenant, "fiscal-year-period", company.Value.ToString("D", CultureInfo.InvariantCulture), start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

    /// <summary>
    /// The fiscal year of <paramref name="company"/> that contains <paramref name="date"/>, or null when no opened fiscal
    /// year does (spec year-end-close decision 12, review M6). A pure helper that reads through the read context; the
    /// ledger finds the previous and next year with <c>start − 1</c> and <c>end + 1</c>, and checks that a date is a
    /// year's first day by comparing it with the result's <see cref="FiscalYearState.Start"/>, so years of other lengths
    /// (#541) only change this lookup.
    /// </summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    /// <param name="date">Any date.</param>
    public static FiscalYearState? Containing(IReadContext reads, CompanyId company, DateOnly date)
    {
        ArgumentNullException.ThrowIfNull(reads);

        // Every fiscal year starts on day 1 of the company's first year's month and lasts twelve months (#541 changes
        // that, and only here): the year containing the date starts in the date's year or the one before. A value read
        // of the company's start month, then the year's own stream (a read of a missing stream conflicts with its opening).
        if (reads.Use<CompanyState, int?>(FinanceStreams.Company(company), s => s?.FiscalYearStart.Month) is not { } month)
        {
            return null;
        }

        var start = new DateOnly(date.Year, month, 1);
        if (start > date)
        {
            start = start.AddYears(-1);
        }

        return reads.Get<FiscalYearState>(FinanceStreams.FiscalYear(company, start.Year)) is { } year && year.Start <= date && date <= year.End
            ? year
            : null;
    }

    /// <summary>The last day of the fiscal year that starts on <paramref name="start"/>: twelve months later, minus a day.</summary>
    /// <param name="start">The year's first day.</param>
    public static DateOnly End(DateOnly start) => start.AddYears(1).AddDays(-1);
}

/// <summary>Asks a localization pack for the time zone it proposes for a new company of <paramref name="Country"/>.</summary>
/// <param name="Country">ISO 3166-1 alpha-2 code of the company's country.</param>
public sealed record CompanyTimeZoneDefaultRequest(string Country);

/// <summary>The company's time zone in finance (spec company-time-zone).</summary>
public static class CompanyTimeZones
{
    /// <summary>
    /// The time zone a pack proposes for a new company of a country: chained, starting from null (no proposal). A
    /// finance defaulter fills an omitted or blank <see cref="CreateCompany.TimeZone"/> from it. The core knows no zone
    /// of any country; each localization answers for its own.
    /// </summary>
    public static readonly ProviderSlot<CompanyTimeZoneDefaultRequest, string?> CountryDefault =
        ProviderSlot.Chained<CompanyTimeZoneDefaultRequest, string?>("company.default-time-zone", _ => null);
}
