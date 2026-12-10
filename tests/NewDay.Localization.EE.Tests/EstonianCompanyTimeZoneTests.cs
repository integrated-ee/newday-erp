using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec company-time-zone Z2, Z3 and Z6 with the real packs: the Estonian pack proposes <c>Europe/Tallinn</c> for a new
/// Estonian company (the issue's "a new Estonian company gets Europe/Tallinn"); the core never names the zone.
/// </summary>
public sealed class EstonianCompanyTimeZoneTests
{
    private const string Tallinn = "Europe/Tallinn";

    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly CommandContext TenantLevel = TestContexts.Default with { Company = new CompanyId(Guid.Empty) };

    private static Scenario Packs() => Scenario.For(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());

    private static CreateCompany NewCompany(string country = EstonianLocalizationModule.PackCode, string? zone = null) =>
        new(Guid.NewGuid(), Company.Value, "Demo OÜ", "12345678", "EUR", country, new DateOnly(2026, 1, 1), TimeZone: zone);

    private static string? ZoneOf(ScenarioResult result) =>
        result.Kernel.State<CompanyState>(FinanceStreams.Company(Company))?.TimeZone;

    private static string? CreatedZone(ExecutionResult result) =>
        result.Events.Select(e => e.Event).OfType<CompanyCreated>().Single().TimeZone;

    [Fact]
    public void Z2_a_new_Estonian_company_gets_Europe_Tallinn()
    {
        // [SCENARIO] Z2 (the issue's done-when): no zone given -> the Estonian pack's proposal, in the event, the state
        // and the simulation alike.
        var result = Packs().When(NewCompany());

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(Tallinn, CreatedZone(result.Executed));
        Assert.Equal(Tallinn, CreatedZone(result.Simulated));
        Assert.Equal(Tallinn, ZoneOf(result));
    }

    [Fact]
    public void Z2_also_when_identity_creates_it_at_tenant_level()
    {
        var result = Packs().As(TenantLevel).When(NewCompany());

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(Tallinn, ZoneOf(result));
    }

    [Fact]
    public void Z3_a_zone_chosen_at_creation_is_kept()
    {
        // [SCENARIO] Z3: the pack only proposes.
        var result = Packs().When(NewCompany(zone: "Europe/Riga"));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal("Europe/Riga", ZoneOf(result));
    }

    [Fact]
    public void The_Estonian_pack_proposes_nothing_for_another_country()
    {
        // The proposal is keyed by the company's country: an LV company in the same install gets no zone from it.
        var result = Packs().When(NewCompany(country: "LV"));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        Assert.Null(ZoneOf(result));
    }

    [Fact]
    public void Z6_the_demo_company_is_in_Tallinn()
    {
        // [SCENARIO] Z6: the local-development demo company, seeded by its plan.
        var result = Packs().When(EstonianDemoCompany.Plan(Company.Value, 2026));

        Assert.True(result.Executed.Committed, KernelJson.Canonical(result.Executed.Errors));
        Assert.Equal(Tallinn, ZoneOf(result));
    }

    [Fact]
    public void Applying_the_pack_to_an_existing_company_without_a_zone_does_not_set_one()
    {
        // Open question 2: the proposal is a creation default, not pack content; re-applying the pack never changes an
        // existing company's zone (an administrator sets it with company.set-time-zone).
        var result = Packs()
            .Given(FinanceStreams.Company(Company), new CompanyCreated(Company.Value, "Demo OÜ", "12345678", "EUR", 2, EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)))
            .When(new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));

        Assert.True(result.Executed.Succeeded, KernelJson.Canonical(result.Executed.Errors));
        Assert.Null(ZoneOf(result));
        Assert.DoesNotContain(result.Executed.Events, e => e.Event is CompanyTimeZoneChanged);
    }
}
