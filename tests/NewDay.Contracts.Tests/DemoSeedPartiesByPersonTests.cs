using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Server;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-treatment-person-only.md</c> T73 (decision 11), written by the implementer: the server's demo
/// seed runs the demo parties' plans as a person, so the demo customers and Kontoritarbed OÜ are domestic and Cloudware
/// Ltd is eu <em>in effect</em>, with nothing pending (as the system they would be proposals only). Runs the seed's plans
/// with the contexts <see cref="DemoCompanySeed"/> builds, in its order, on the in-memory kernel.
/// </summary>
public sealed class DemoSeedPartiesByPersonTests
{
    private static readonly CommandContext Seed = DemoCompanySeed.SeedContext();

    private static readonly Guid Company = Seed.Company.Value;

    private static void Ok(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
    {
        var result = kernel.Execute(context, plan);
        Assert.True(result.Committed && result.Succeeded, KernelJson.Canonical(result.Errors));
    }

    [Fact]
    public void The_seed_runs_the_party_plans_as_a_person_and_the_company_plans_as_the_system()
    {
        Assert.Equal(ActorKind.System, Seed.Actor.Kind);
        var admin = DemoCompanySeed.Admin(Seed);
        Assert.Equal((ActorKind.Person, Seed.Tenant, Seed.Company), (admin.Actor.Kind, admin.Tenant, admin.Company));
        Assert.Null(admin.OnBehalfOf);
    }

    [Fact]
    public void T73_the_demo_parties_have_their_treatments_in_effect_and_nothing_pending()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        var admin = DemoCompanySeed.Admin(Seed);

        // The seed's order: the company (system), then demo data, demo vendors and the treatment catch-up (admin@dev).
        Ok(kernel, Seed, EstonianDemoCompany.Plan(Seed.Tenant, Company, 2026));
        Ok(kernel, admin, EstonianDemoCompany.DemoDataPlan(Seed.Tenant, Company));
        Ok(kernel, admin, EstonianDemoCompany.DemoVendorsPlan(Seed.Tenant, Company));
        foreach (var plan in EstonianDemoCompany.DemoTreatmentsPlans(Seed.Tenant, Company))
        {
            Ok(kernel, admin, plan);
        }

        var customers = EstonianDemoCompany.Customers(Company);
        Assert.NotEmpty(customers);
        Assert.All(customers, c => Assert.Equal(
            ((PartyVatTreatment?)PartyVatTreatment.Domestic, (PartyVatTreatment?)null),
            Treatment(kernel.State<CustomerState>(SalesStreams.Customer(Seed.Company, c.Id)))));

        var vendors = EstonianDemoCompany.Vendors(Company);
        Assert.Contains(vendors, v => v.Name == "Kontoritarbed OÜ");
        Assert.Contains(vendors, v => v.Name == "Cloudware Ltd");
        Assert.All(vendors, v => Assert.Equal(
            ((PartyVatTreatment?)(v.Name == "Cloudware Ltd" ? PartyVatTreatment.Eu : PartyVatTreatment.Domestic), (PartyVatTreatment?)null),
            Treatment(kernel.State<VendorState>(PurchaseStreams.Vendor(Seed.Company, v.Id)))));
    }

    private static (PartyVatTreatment? InEffect, PartyVatTreatment? Pending) Treatment(CustomerState? state) =>
        (Assert.IsType<CustomerState>(state).VatTreatment, state!.PendingVatTreatment);

    private static (PartyVatTreatment? InEffect, PartyVatTreatment? Pending) Treatment(VendorState? state) =>
        (Assert.IsType<VendorState>(state).VatTreatment, state!.PendingVatTreatment);
}
