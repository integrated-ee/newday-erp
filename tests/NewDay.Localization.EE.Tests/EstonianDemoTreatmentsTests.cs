using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests;

/// <summary>Test setup only: saves a party's record as one stored before VAT treatments existed (or with any treatment and VAT number).</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Customer">The customer to rewrite, or null.</param>
/// <param name="Vendor">The vendor to rewrite, or null.</param>
/// <param name="Treatment">The treatment the saved version has (null: none, as before this change).</param>
/// <param name="VatNumber">The VAT number the saved version has; null keeps the party's.</param>
[ContractName("testlegacy.save-party")]
public sealed record SaveLegacyParty(Guid CommandId, Guid? Customer, Guid? Vendor, PartyVatTreatment? Treatment, string? VatNumber = null) : Command(CommandId);

/// <summary>
/// Stands in for a database written by an earlier version of the product: the only way to get a party version without
/// a treatment now that every create states one. Like the PostgreSQL tests' <c>UPDATE stream SET state = state - 'vatTreatment'</c>,
/// but as a new record version, so version history and restore see it too. Never shipped; nothing in the product writes
/// rows outside a command handler.
/// </summary>
public sealed class LegacyPartyModule : IModule
{
    public string Name => "testlegacy";

    public void Register(IModuleBuilder builder) => builder.Handle<SaveLegacyParty>((c, reads) =>
    {
        var company = reads.Context.Company;
        if (c.Customer is { } customer)
        {
            var stream = SalesStreams.Customer(company, customer);
            var state = reads.Get<CustomerState>(stream)!;
            return Decision.Save(stream, state with { VatTreatment = c.Treatment, VatNumber = c.VatNumber ?? state.VatNumber, Version = state.Version + 1 });
        }

        var vendorStream = PurchaseStreams.Vendor(company, c.Vendor!.Value);
        var vendor = reads.Get<VendorState>(vendorStream)!;
        return Decision.Save(vendorStream, vendor with { VatTreatment = c.Treatment, VatNumber = c.VatNumber ?? vendor.VatNumber, Version = vendor.Version + 1 });
    });
}

/// <summary>
/// Spec vat-from-item open question 13 (orchestrator, 30 Nov): the demo seed brings an existing demo company's parties
/// up to date through commands, one plan per party (<see cref="EstonianDemoCompany.DemoTreatmentsPlans(TenantId, Guid)"/>),
/// in the order the server's seed runs them (demo data, demo vendors, treatments); and restoring a version without a
/// treatment, or an EU version with an Estonian VAT number, is refused (#268 review, minor 8).
/// </summary>
public sealed class EstonianDemoTreatmentsTests
{
    private static readonly CommandContext Context = TestContexts.Default;
    private static readonly TenantId Tenant = Context.Tenant;
    private static readonly Guid Company = Context.Company.Value;
    private static readonly CompanyId CompanyId = Context.Company;

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel NewKernel()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new SalesModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), new LegacyPartyModule());
        Ok(kernel, EstonianDemoCompany.Plan(Tenant, Company, 2026));
        return kernel;
    }

    private static ExecutionResult Ok(InMemoryKernel kernel, CommandPlan plan)
    {
        var result = kernel.Execute(Context, plan);
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        return result;
    }

    private static ExecutionResult Ok(InMemoryKernel kernel, Command command) => Ok(kernel, CommandPlan.Of(command));

    private static PartyVatTreatment? CustomerTreatment(InMemoryKernel kernel, Guid id) => kernel.State<CustomerState>(SalesStreams.Customer(CompanyId, id))!.VatTreatment;

    private static PartyVatTreatment? VendorTreatment(InMemoryKernel kernel, Guid id) => kernel.State<VendorState>(PurchaseStreams.Vendor(CompanyId, id))!.VatTreatment;

    private static Guid Cloudware => EstonianDemoCompany.Vendors(Company).Single(v => v.Name == "Cloudware Ltd").Id;

    /// <summary>A plan with the ids of <paramref name="current"/> and an earlier payload: what an older seed committed.</summary>
    private static CommandPlan EarlierVersionOf(CommandPlan current) =>
        new(current.PlanId, [.. current.Commands.Select(c => c switch
        {
            CreateCustomer customer => customer with { Address = customer.Address + " (earlier seed)" },
            CreateVendor vendor => vendor with { Address = vendor.Address + " (earlier seed)" },
            _ => c,
        })]);

    /// <summary>The parties as a database seeded before treatments existed has them: no treatment.</summary>
    private static void StripTreatments(InMemoryKernel kernel)
    {
        foreach (var customer in EstonianDemoCompany.Customers(Company))
        {
            Ok(kernel, new SaveLegacyParty(Id(), customer.Id, null, null));
        }

        foreach (var vendor in EstonianDemoCompany.Vendors(Company))
        {
            Ok(kernel, new SaveLegacyParty(Id(), null, vendor.Id, null));
        }
    }

    /// <summary>What the server's seed runs after the company plans: demo data, demo vendors, then the treatment plans.</summary>
    private static (ExecutionResult Data, ExecutionResult Vendors, ExecutionResult[] Treatments) SeedStart(InMemoryKernel kernel) =>
        (kernel.Execute(Context, EstonianDemoCompany.DemoDataPlan(Tenant, Company)),
         kernel.Execute(Context, EstonianDemoCompany.DemoVendorsPlan(Tenant, Company)),
         [.. EstonianDemoCompany.DemoTreatmentsPlans(Tenant, Company).Select(p => kernel.Execute(Context, p))]);

    private static void AssertDemoTreatments(InMemoryKernel kernel)
    {
        Assert.All(EstonianDemoCompany.Customers(Company), c => Assert.Equal(PartyVatTreatment.Domestic, CustomerTreatment(kernel, c.Id)));
        foreach (var vendor in EstonianDemoCompany.Vendors(Company))
        {
            Assert.Equal(vendor.Name == "Cloudware Ltd" ? PartyVatTreatment.Eu : PartyVatTreatment.Domestic, VendorTreatment(kernel, vendor.Id));
        }
    }

    [Fact]
    public void An_existing_demo_company_seeded_by_an_earlier_version_gets_its_parties_treatments_through_commands()
    {
        // [SCENARIO] Open question 13: the demo data and vendors were committed by an earlier seed (same ids, another
        // payload, no treatments). The next start refuses those plans as reused ids, which the seed reads as "seeded by
        // an earlier version", and the treatment plans set C1-C3 and Kontoritarbed domestic, Cloudware eu.
        var kernel = NewKernel();
        Ok(kernel, EarlierVersionOf(EstonianDemoCompany.DemoDataPlan(Tenant, Company)));
        Ok(kernel, EarlierVersionOf(EstonianDemoCompany.DemoVendorsPlan(Tenant, Company)));
        StripTreatments(kernel);
        Assert.All(EstonianDemoCompany.Customers(Company), c => Assert.Null(CustomerTreatment(kernel, c.Id)));

        var (data, vendors, treatments) = SeedStart(kernel);

        Assert.True(EstonianDemoCompany.SeededByAnEarlierVersion(data), Json(data.Errors));
        Assert.True(EstonianDemoCompany.SeededByAnEarlierVersion(vendors), Json(vendors.Errors));
        Assert.Equal(5, treatments.Length);
        Assert.All(treatments, t => Assert.True(t.Committed && t.Succeeded && !t.Duplicate, Json(t.Errors)));
        AssertDemoTreatments(kernel);
    }

    [Fact]
    public void A_second_start_is_a_duplicate_and_keeps_a_persons_later_change()
    {
        // [SCENARIO] The treatment plans run once: a person who then changes Cloudware to non-eu keeps that change.
        var kernel = NewKernel();
        Ok(kernel, EstonianDemoCompany.DemoDataPlan(Tenant, Company));
        Ok(kernel, EstonianDemoCompany.DemoVendorsPlan(Tenant, Company));
        StripTreatments(kernel);
        SeedStart(kernel);
        Ok(kernel, new UpdateVendor(Id(), Cloudware, VatTreatment: PartyVatTreatment.NonEu));
        var logLength = kernel.Log.Count;

        var (data, vendors, treatments) = SeedStart(kernel);

        Assert.True(data.Duplicate && vendors.Duplicate);
        Assert.All(treatments, t => Assert.True(t.Duplicate, Json(t.Errors)));
        Assert.Equal(PartyVatTreatment.NonEu, VendorTreatment(kernel, Cloudware));
        Assert.Equal(logLength, kernel.Log.Count);
    }

    [Fact]
    public void On_a_fresh_database_the_treatment_steps_save_nothing_but_each_plan_is_recorded()
    {
        // [SCENARIO] A new demo company is seeded with its treatments (T43), so the catch-up changes nothing; each plan is
        // still recorded, so the next start is a duplicate.
        var kernel = NewKernel();

        var (data, vendors, treatments) = SeedStart(kernel);

        Assert.True(data.Committed && vendors.Committed, Json(data.Errors.Concat(vendors.Errors)));
        AssertDemoTreatments(kernel);
        Assert.All(EstonianDemoCompany.Customers(Company), c => Assert.Equal(1, kernel.State<CustomerState>(SalesStreams.Customer(CompanyId, c.Id))!.Version));
        Assert.All(treatments, t => Assert.True(t.Committed && t.Succeeded && !t.Duplicate, Json(t.Errors)));
        Assert.All(treatments, t => Assert.Empty(t.Events));
        Assert.All(EstonianDemoCompany.DemoTreatmentsPlans(Tenant, Company), p => Assert.True(kernel.Execute(Context, p).Duplicate));
    }

    [Fact]
    public void One_refused_party_does_not_hold_back_the_others()
    {
        // #268 review minor 2: one plan per party. Cloudware's VAT number was cleared, so it cannot become eu; the
        // other four still get their treatment.
        var kernel = NewKernel();
        Ok(kernel, EstonianDemoCompany.DemoDataPlan(Tenant, Company));
        Ok(kernel, EstonianDemoCompany.DemoVendorsPlan(Tenant, Company));
        StripTreatments(kernel);
        Ok(kernel, new UpdateVendor(Id(), Cloudware, VatNumber: Optional.Clear<string?>()));

        var (_, _, treatments) = SeedStart(kernel);

        Assert.Single(treatments, t => !t.Succeeded);
        Assert.Null(VendorTreatment(kernel, Cloudware));
        Assert.All(EstonianDemoCompany.Customers(Company), c => Assert.Equal(PartyVatTreatment.Domestic, CustomerTreatment(kernel, c.Id)));
    }

    [Fact]
    public void Seeded_by_an_earlier_version_means_refused_only_with_reused_ids()
    {
        var kernel = NewKernel();
        var plan = EstonianDemoCompany.DemoDataPlan(Tenant, Company);

        Assert.False(EstonianDemoCompany.SeededByAnEarlierVersion(Ok(kernel, plan)));
        Assert.False(EstonianDemoCompany.SeededByAnEarlierVersion(kernel.Execute(Context, plan)));
        var refused = kernel.Execute(Context, CommandPlan.Of(new UpdateVendor(Id(), Id(), "Nobody")));
        Assert.False(EstonianDemoCompany.SeededByAnEarlierVersion(refused));
        Assert.True(EstonianDemoCompany.SeededByAnEarlierVersion(kernel.Execute(Context, EarlierVersionOf(plan))));
    }

    // --- restore-version (#268 review minor 8) --------------------------------------------------------------------

    [Fact]
    public void Restoring_a_customer_version_without_a_treatment_is_refused_while_the_customer_has_one()
    {
        var kernel = NewKernel();
        Ok(kernel, EstonianDemoCompany.DemoDataPlan(Tenant, Company));
        var c1 = EstonianDemoCompany.Customers(Company)[0].Id;
        Ok(kernel, new SaveLegacyParty(Id(), c1, null, null));                                // version 2: no treatment
        Ok(kernel, new UpdateCustomer(Id(), c1, VatTreatment: PartyVatTreatment.Domestic));  // version 3

        var refused = kernel.Execute(Context, CommandPlan.Of(new RestoreCustomerVersion(Id(), c1, 2)));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((SalesErrors.CustomerVatTreatmentRequired, "version", "customer.update"), (error.Code, error.Field, error.Suggestion?.Command));
        Assert.Equal((PartyVatTreatment.Domestic, 3L), (CustomerTreatment(kernel, c1), kernel.State<CustomerState>(SalesStreams.Customer(CompanyId, c1))!.Version));
        Ok(kernel, new RestoreCustomerVersion(Id(), c1, 1));                                 // a version with a treatment restores
    }

    [Fact]
    public void Restoring_a_vendor_version_without_a_treatment_is_refused_while_the_vendor_has_one()
    {
        var kernel = NewKernel();
        Ok(kernel, EstonianDemoCompany.DemoVendorsPlan(Tenant, Company));
        Ok(kernel, new SaveLegacyParty(Id(), null, Cloudware, null));
        Ok(kernel, new UpdateVendor(Id(), Cloudware, VatTreatment: PartyVatTreatment.Eu));

        var refused = kernel.Execute(Context, CommandPlan.Of(new RestoreVendorVersion(Id(), Cloudware, 2)));

        var error = Assert.Single(refused.Errors);
        Assert.Equal((PurchaseErrors.VendorVatTreatmentRequired, "version", "vendor.update"), (error.Code, error.Field, error.Suggestion?.Command));
        Assert.Equal(PartyVatTreatment.Eu, VendorTreatment(kernel, Cloudware));
    }

    [Fact]
    public void Restoring_an_eu_version_with_an_estonian_vat_number_is_refused_by_the_estonian_pack()
    {
        // Decision 15 on restore: a version stored as eu with an EE number would bring the wrong treatment back.
        var kernel = NewKernel();
        Ok(kernel, EstonianDemoCompany.DemoDataPlan(Tenant, Company));
        Ok(kernel, EstonianDemoCompany.DemoVendorsPlan(Tenant, Company));
        var c1 = EstonianDemoCompany.Customers(Company)[0].Id;
        Ok(kernel, new SaveLegacyParty(Id(), c1, null, PartyVatTreatment.Eu));               // version 2: eu, EE number
        Ok(kernel, new UpdateCustomer(Id(), c1, VatTreatment: PartyVatTreatment.Domestic));
        Ok(kernel, new SaveLegacyParty(Id(), null, Cloudware, PartyVatTreatment.Eu, "EE100000009"));
        Ok(kernel, new UpdateVendor(Id(), Cloudware, VatNumber: Optional.Of("IE6388047V")));

        var customer = kernel.Execute(Context, CommandPlan.Of(new RestoreCustomerVersion(Id(), c1, 2)));
        var vendor = kernel.Execute(Context, CommandPlan.Of(new RestoreVendorVersion(Id(), Cloudware, 2)));

        foreach (var result in new[] { customer, vendor })
        {
            var error = Assert.Single(result.Errors);
            Assert.Equal((EstonianPartyVatNumbers.EuPartyEstonianVatNumber, "version", EstonianPartyVatNumbers.Rule), (error.Code, error.Field, error.Rule));
        }

        Assert.Equal(PartyVatTreatment.Domestic, CustomerTreatment(kernel, c1));
    }

    [Fact]
    public void An_unrelated_change_to_a_party_stored_as_eu_with_an_estonian_number_is_not_refused()
    {
        // #268 review nit: the Estonian pack refuses only a command that sets eu or gives an EE number (T37).
        var kernel = NewKernel();
        Ok(kernel, EstonianDemoCompany.DemoDataPlan(Tenant, Company));
        var c1 = EstonianDemoCompany.Customers(Company)[0].Id;
        Ok(kernel, new SaveLegacyParty(Id(), c1, null, PartyVatTreatment.Eu));

        Ok(kernel, new UpdateCustomer(Id(), c1, Name: "Põhja Puit Group OÜ"));

        var refused = kernel.Execute(Context, CommandPlan.Of(new UpdateCustomer(Id(), c1, VatNumber: Optional.Of("EE100293848"))));
        Assert.Equal("vatNumber", Assert.Single(refused.Errors).Field);
    }
}
