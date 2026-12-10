using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Localization.EU;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian demo company of local development: created, its fiscal year opened and the Estonian
/// pack applied, in one plan. Run in the context of the demo company itself, so the year's periods
/// open in the same plan. The ids are derived from the company and the year, so seeding again in the
/// same year is recognised as a duplicate, and in a later year it is refused with
/// <see cref="FinanceErrors.CompanyExists"/>; the years since are then opened with <see cref="OpenYearPlan(TenantId, Guid, int)"/>.
/// </summary>
public static class EstonianDemoCompany
{
    /// <summary>The demo company's name.</summary>
    public const string Name = "Demo OÜ";

    // --- #254: the plans with tenant-scoped ids (spec docs/specs/kernel-ids-audit.md K7, K8, K11) -------------------
    // Each plan id and command id is DerivedIds.For(tenant, ...), a reserved UUID version 8. Each plan's LegacyId is
    // the PlanId of the same plan from the tenant-less builder below, so a dev database seeded before #254 sees a
    // duplicate. The tenant-less builders stay: they compute those legacy ids.

    /// <summary>The plan that sets up the demo company in <paramref name="tenant"/>; see <see cref="Plan(Guid, int)"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    /// <param name="fiscalYear">The calendar year of the first fiscal year.</param>
    public static CommandPlan Plan(TenantId tenant, Guid companyId, int fiscalYear) =>
        WithTenant(tenant, Plan(companyId, fiscalYear), "demo-company", Text(companyId), Text(fiscalYear));

    /// <summary>The plan that opens a later fiscal year in <paramref name="tenant"/>; see <see cref="OpenYearPlan(Guid, int)"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    /// <param name="fiscalYear">The calendar year to open.</param>
    public static CommandPlan OpenYearPlan(TenantId tenant, Guid companyId, int fiscalYear) =>
        WithTenant(tenant, OpenYearPlan(companyId, fiscalYear), "demo-company-year", Text(companyId), Text(fiscalYear));

    /// <summary>The demo data plan in <paramref name="tenant"/>; see <see cref="DemoDataPlan(Guid)"/>. Record ids are unchanged.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan DemoDataPlan(TenantId tenant, Guid companyId) =>
        WithTenant(tenant, DemoDataPlan(companyId), "demo-data", Text(companyId));

    /// <summary>The EU pack plan in <paramref name="tenant"/>; see <see cref="EuPackPlan(Guid)"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan EuPackPlan(TenantId tenant, Guid companyId) =>
        WithTenant(tenant, EuPackPlan(companyId), "demo-eu-pack", Text(companyId));

    /// <summary>The demo vendors plan in <paramref name="tenant"/>; see <see cref="DemoVendorsPlan(Guid)"/>. Record ids are unchanged.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan DemoVendorsPlan(TenantId tenant, Guid companyId) =>
        WithTenant(tenant, DemoVendorsPlan(companyId), "demo-vendors", Text(companyId));

    /// <summary>The demo treatments catch-up plans in <paramref name="tenant"/>, one per party; see <see cref="DemoTreatmentsPlans(Guid)"/>. Record ids are unchanged.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static IReadOnlyList<CommandPlan> DemoTreatmentsPlans(TenantId tenant, Guid companyId) =>
        [.. DemoTreatmentsPlans(companyId).Select((plan, i) => WithTenant(tenant, plan, "demo-treatments", Text(companyId), Text(i + 1)))];

    /// <summary>
    /// True when a demo plan was refused only because its ids were used by an earlier version of the same plan (its ids
    /// are derived from the tenant and the company only, so a changed payload reuses them): the data was seeded before,
    /// e.g. without the VAT treatments that <see cref="DemoTreatmentsPlans(TenantId, Guid)"/> adds since. Changes to the
    /// plan since that version are not applied by it.
    /// </summary>
    /// <param name="result">The result of the plan.</param>
    public static bool SeededByAnEarlierVersion(ExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return !result.Succeeded && result.Errors.Count > 0 && result.Errors.All(e => e.Code == KernelErrorCodes.CommandIdReused);
    }

    /// <summary>
    /// The demo projects plan in <paramref name="tenant"/> (spec services J68): calendar STANDARD (Monday–Friday, 8 h,
    /// the Estonian public holidays), the resources Mari Maasikas and Jaan Tamm, the WIP accounts 1250 and 3050 with the
    /// project posting setup, and a time-and-materials project for the first demo customer. Ids derived from the tenant
    /// and the company, so running it again is a duplicate; run it after <see cref="DemoDataPlan(TenantId, Guid)"/>, in
    /// the demo company's context.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan DemoProjectsPlan(TenantId tenant, Guid companyId)
    {
        Guid Id(string step) => DerivedIds.For(tenant, "demo-projects", Text(companyId), step);
        var mari = DataId(companyId, "resource/1");
        var jaan = DataId(companyId, "resource/2");
        DayOfWeek[] week = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
        return new CommandPlan(
            Id("plan"),
            [
                new CreateCalendar(Id("calendar.create"), "STANDARD", "Tavaline töönädal", week, 8m, EstonianHolidays.SetCode),
                new CreateResource(Id("resource.create/1"), mari, "Mari Maasikas", 30.00m, 80.00m, "STANDARD"),
                new CreateResource(Id("resource.create/2"), jaan, "Jaan Tamm", 25.50m, 65.00m, "STANDARD"),
                new CreateAccount(Id("account.create/1250"), "1250", "Viitlaekumised projektidelt", AccountCategory.Asset),
                new CreateAccount(Id("account.create/3050"), "3050", "Projektide arveldamata tulu muutus", AccountCategory.Income),
                new SetProjectPostingSetup(Id("project.set-posting-setup"), "1250", "3050"),
                new CreateProject(
                    Id("project.create"),
                    "WEB-1",
                    "Veebipood",
                    Customers(companyId)[0].Id,
                    BillingMethod.TimeAndMaterials,
                    EstonianPostingGroups.Services,
                    EstonianTaxCategories.Standard,
                    [new ProjectTask("ANALYSIS", "Analüüs"), new ProjectTask("DEV", "Arendus"), new ProjectTask("PM", "Projektijuhtimine", Billable: false)],
                    [new ProjectBudgetLine("ANALYSIS", mari, "Analüüs", 20m, 30.00m, 80.00m), new ProjectBudgetLine("DEV", jaan, "Arendus", 80m, 25.50m, 65.00m)]),
            ]);
    }

    /// <summary>The pack upgrade plan in <paramref name="tenant"/>; see <see cref="CurrentPackPlan(Guid)"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan CurrentPackPlan(TenantId tenant, Guid companyId) =>
        WithTenant(tenant, CurrentPackPlan(companyId), "demo-company-pack", Text(companyId), Text(EstonianSetup.Version));

    /// <summary>
    /// The plan that sets e-invoicing up for the demo company (spec e-invoicing, open question 15): the Estonian operator
    /// and e-arve 1.2, sending automatically and receiving. Its ids are derived from the tenant and the company, so a
    /// restart is a duplicate; a later change a person made is kept (setting up the same values again saves nothing).
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan EInvoicingPlan(TenantId tenant, Guid companyId)
    {
        Guid Id(string step) => DerivedIds.For(tenant, "demo-e-invoicing", Text(companyId), step);
        return new CommandPlan(Id("plan"), [new SetUpEInvoicing(Id("e-invoice.set-up"), EstonianOperator.ChannelCode, EArveFormat.FormatCode)]);
    }

    /// <summary>
    /// The tenant form of a tenant-less demo plan: the same commands, the plan id and every command id re-derived with
    /// <see cref="DerivedIds.For"/> from the tenant, <paramref name="kind"/>, <paramref name="parts"/> and the step's
    /// contract-independent position ("plan", then "step/0", "step/1", ...), and the tenant-less plan id as
    /// <see cref="CommandPlan.LegacyId"/>. Record ids inside the commands do not change (open question 3).
    /// </summary>
    private static CommandPlan WithTenant(TenantId tenant, CommandPlan legacy, string kind, params string[] parts)
    {
        Guid Id(string step) => DerivedIds.For(tenant, kind, [.. parts, step]);
        var commands = legacy.Commands
            .Select((c, i) => c with { CommandId = Id(string.Create(CultureInfo.InvariantCulture, $"step/{i}")) })
            .ToArray();
        return new CommandPlan(Id("plan"), commands) { LegacyId = legacy.PlanId };
    }

    private static string Text(Guid id) => id.ToString("D", CultureInfo.InvariantCulture);

    private static string Text(int value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>The plan that sets up the demo company.</summary>
    /// <param name="companyId">The demo company's id (the identity seed assigns the dev accountant to it).</param>
    /// <param name="fiscalYear">The calendar year of the first fiscal year, normally the current year.</param>
    public static CommandPlan Plan(Guid companyId, int fiscalYear)
    {
        Guid Id(string step) => Derive(string.Create(CultureInfo.InvariantCulture, $"demo-company\n{companyId:D}\n{fiscalYear}\n{step}"));
        return new CommandPlan(
            Id("plan"),
            [
                new CreateCompany(Id("company.create"), companyId, Name, "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(fiscalYear, 1, 1)),
                new ApplyCountryPack(Id("countrypack.apply"), EstonianLocalizationModule.PackCode),
            ]);
    }

    /// <summary>
    /// The plan that opens one more fiscal year of the demo company (calendar years), for a dev
    /// database that outlives the year it was seeded in. Its id is derived from company and year.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    /// <param name="fiscalYear">The calendar year to open.</param>
    public static CommandPlan OpenYearPlan(Guid companyId, int fiscalYear) =>
        CommandPlan.Of(new OpenFiscalYear(
            Derive(string.Create(CultureInfo.InvariantCulture, $"demo-company\n{companyId:D}\n{fiscalYear}\nopen-fiscal-year")),
            new DateOnly(fiscalYear, 1, 1)));

    /// <summary>The currency the demo data adds besides the base currency.</summary>
    public const string DemoCurrency = "USD";

    /// <summary>The demo exchange rate: EUR per one USD (spec V7).</summary>
    public const decimal DemoUsdRate = 0.92m;

    /// <summary>The date the demo exchange rate is valid from.</summary>
    public static DateOnly DemoRateValidFrom { get; } = new(2026, 1, 1);

    /// <summary>
    /// The demo customers (R1): three Estonian companies with registration and VAT numbers, addresses,
    /// payment terms, the domestic posting group and the domestic VAT treatment (spec vat-from-item T43). Their ids are
    /// fixed, derived from the company.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static IReadOnlyList<DemoCustomer> Customers(Guid companyId) =>
    [
        new(DataId(companyId, "customer/1"), "Põhja Puit OÜ", "10293847", "EE100293847", "Tööstuse 12, 10416 Tallinn", 14, EstonianPostingGroups.Domestic, PartyVatTreatment.Domestic),
        new(DataId(companyId, "customer/2"), "Aknad ja Uksed AS", "11223344", "EE101122334", "Riia 45, 50410 Tartu", 21, EstonianPostingGroups.Domestic, PartyVatTreatment.Domestic),
        new(DataId(companyId, "customer/3"), "Saare Kala OÜ", "12764531", "EE102764531", "Sadama 3, 93813 Kuressaare", 7, EstonianPostingGroups.Domestic, PartyVatTreatment.Domestic),
    ];

    /// <summary>
    /// The plan that adds the demo data to the demo company: the <see cref="Customers"/> and the USD
    /// currency with its rate (<see cref="DemoUsdRate"/> from <see cref="DemoRateValidFrom"/>). Its ids are
    /// derived from the company only, so running it again is a duplicate (idempotent across restarts);
    /// run it after <see cref="Plan(TenantId, Guid, int)"/>, in the demo company's context.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan DemoDataPlan(Guid companyId)
    {
        Command[] commands =
        [
            .. Customers(companyId).Select((c, i) => (Command)new CreateCustomer(
                DataId(companyId, string.Create(CultureInfo.InvariantCulture, $"customer.create/{i + 1}")),
                c.Id,
                c.Name,
                c.PostingGroup,
                c.PaymentTermsDays,
                c.RegistrationNumber,
                c.VatNumber,
                c.Address,
                c.VatTreatment)),
            new CreateCurrency(DataId(companyId, "currency.create/" + DemoCurrency), DemoCurrency, "USA dollar", 2),
            new SetExchangeRate(DataId(companyId, "currency.set-exchange-rate/" + DemoCurrency), DemoCurrency, DemoRateValidFrom, DemoUsdRate),
        ];
        return new CommandPlan(DataId(companyId, "plan"), commands);
    }

    /// <summary>
    /// The plan that applies the regional EU pack to the demo company (spec currencies X66): one <c>countrypack.apply</c>
    /// <c>EU</c>, which gives the company the daily <c>ecb-rates</c> schedule. Its id is fixed per company and separate
    /// from <see cref="Plan(TenantId, Guid, int)"/> and <see cref="DemoDataPlan(TenantId, Guid)"/>, so existing dev databases get it once and a later start is a
    /// duplicate; a company that already has the EU pack refuses it with <c>countrypack.already-applied</c>.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan EuPackPlan(Guid companyId) =>
        new(EuPackId(companyId, "plan"), [new ApplyCountryPack(EuPackId(companyId, "countrypack.apply"), EuLocalizationModule.PackCode)]);

    /// <summary>An id of the EU pack plan: derived from the company and a step key only (a UUID version 8).</summary>
    private static Guid EuPackId(Guid companyId, string step) => Derive($"demo-eu-pack/{companyId:D}/{step}");

    /// <summary>
    /// The demo vendors (spec purchases P59): a domestic office supplier and an EU software vendor (EU posting
    /// group and the EU VAT treatment, so its services default to the reverse-charged purchase; spec vat-from-item
    /// T43), with VAT numbers, addresses and payment terms. Their ids are fixed, derived from the company.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static IReadOnlyList<DemoVendor> Vendors(Guid companyId) =>
    [
        new(DataId(companyId, "vendor/1"), "Kontoritarbed OÜ", "10000002", "EE100000002", "Pärnu mnt 10, 10148 Tallinn", 14, EstonianPostingGroups.Domestic, PartyVatTreatment.Domestic),
        new(DataId(companyId, "vendor/2"), "Cloudware Ltd", null, "IE6388047V", "1 Dock Road, Dublin 1, Ireland", 30, EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu),
    ];

    /// <summary>
    /// The plan that adds the <see cref="Vendors"/> to the demo company. Its ids are derived from the company only,
    /// so running it again is a duplicate (idempotent across restarts); run it after <see cref="Plan(TenantId, Guid, int)"/>, in the demo
    /// company's context.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan DemoVendorsPlan(Guid companyId) =>
        new(
            DataId(companyId, "vendors-plan"),
            [
                .. Vendors(companyId).Select((v, i) => (Command)new CreateVendor(
                    DataId(companyId, string.Create(CultureInfo.InvariantCulture, $"vendor.create/{i + 1}")),
                    v.Id,
                    v.Name,
                    v.PostingGroup,
                    v.PaymentTermsDays,
                    v.RegistrationNumber,
                    v.VatNumber,
                    v.Address,
                    VatTreatment: v.VatTreatment)),
            ]);

    /// <summary>
    /// The plans that give the demo customers and vendors their VAT treatment (spec vat-from-item open question 13): a
    /// dev database seeded before treatments existed has parties without one, whose lines without a tax category are
    /// refused (decision 11). One plan per demo party, so a party that refuses (e.g. one a person changed) does not hold
    /// back the others: a <c>customer.update</c> or <c>vendor.update</c> setting only the treatment; a party that
    /// already has it saves nothing, but the plan is recorded. Their ids are derived from the company only (the tenant
    /// form, <see cref="DemoTreatmentsPlans(TenantId, Guid)"/>, from the tenant too), so each runs once and a later
    /// start is a duplicate (a person's later change is kept). Run them after the demo data and demo vendors plans.
    /// Real companies' parties are never migrated: a person sets their treatment.
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static IReadOnlyList<CommandPlan> DemoTreatmentsPlans(Guid companyId) =>
    [
        .. Customers(companyId).Select((c, i) => Single(companyId, string.Create(CultureInfo.InvariantCulture, $"treatments/customer/{i + 1}"), id => new UpdateCustomer(id, c.Id, VatTreatment: c.VatTreatment))),
        .. Vendors(companyId).Select((v, i) => Single(companyId, string.Create(CultureInfo.InvariantCulture, $"treatments/vendor/{i + 1}"), id => new UpdateVendor(id, v.Id, VatTreatment: v.VatTreatment))),
    ];

    /// <summary>A demo plan of one command, its plan id <c>{step}/plan</c> and command id <c>{step}/command</c>.</summary>
    private static CommandPlan Single(Guid companyId, string step, Func<Guid, Command> command) =>
        new(DataId(companyId, step + "/plan"), [command(DataId(companyId, step + "/command"))]);

    /// <summary>
    /// The plan that brings an existing demo company up to the current Estonian pack (spec purchases P60): one
    /// <c>countrypack.apply</c>, so a dev database seeded with an older pack version gets only what is new (e.g. the
    /// vendor posting groups and the PI and PC series) on the next server start. Its id is derived from the company
    /// and the current pack version, so running it again is a duplicate, and the next pack version runs it again. A
    /// company already on the current version refuses it with <c>countrypack.already-applied</c>, which the seed
    /// takes as "up to date".
    /// </summary>
    /// <param name="companyId">The demo company's id.</param>
    public static CommandPlan CurrentPackPlan(Guid companyId)
    {
        Guid Id(string step) => Derive(string.Create(CultureInfo.InvariantCulture, $"demo-company\n{companyId:D}\npack-version\n{EstonianSetup.Version}\n{step}"));
        return new CommandPlan(Id("plan"), [new ApplyCountryPack(Id("countrypack.apply"), EstonianLocalizationModule.PackCode)]);
    }

    /// <summary>An id of the demo data: derived from the company and a step key only, never from the year.</summary>
    private static Guid DataId(Guid companyId, string step) => Derive($"demo-data/{companyId:D}/{step}");

    private static Guid Derive(string name)
    {
        Span<byte> bytes = stackalloc byte[16];
        SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16).CopyTo(bytes);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}

/// <summary>A demo customer.</summary>
/// <param name="Id">The customer id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The business register code (8 digits).</param>
/// <param name="VatNumber">The VAT number (EE and 9 digits).</param>
/// <param name="Address">The postal address.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="PostingGroup">The customer posting group.</param>
/// <param name="VatTreatment">The VAT treatment; the demo customers are all domestic (the default keeps the record's seven-field form).</param>
public sealed record DemoCustomer(Guid Id, string Name, string RegistrationNumber, string VatNumber, string Address, int PaymentTermsDays, string PostingGroup, PartyVatTreatment VatTreatment = PartyVatTreatment.Domestic);

/// <summary>A demo vendor.</summary>
/// <param name="Id">The vendor id.</param>
/// <param name="Name">The name.</param>
/// <param name="RegistrationNumber">The business register code, or null for a foreign vendor without one.</param>
/// <param name="VatNumber">The VAT number.</param>
/// <param name="Address">The postal address.</param>
/// <param name="PaymentTermsDays">Payment terms in days.</param>
/// <param name="PostingGroup">The vendor posting group.</param>
/// <param name="VatTreatment">The VAT treatment.</param>
public sealed record DemoVendor(Guid Id, string Name, string? RegistrationNumber, string VatNumber, string Address, int PaymentTermsDays, string PostingGroup, PartyVatTreatment VatTreatment);
