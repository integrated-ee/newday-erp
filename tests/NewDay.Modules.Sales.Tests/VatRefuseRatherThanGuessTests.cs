using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;
using static NewDay.Modules.Sales.Tests.VatFromItemTests;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> as amended on 30 Nov 2026 (#194 item 59, "refuse rather than guess"),
/// customers and sales invoices: a customer is created with a stated VAT treatment (T34); an EU customer has a foreign
/// VAT number (T37, the Estonian pack's validator); the outside-the-scope mapping applies only to a business, so a
/// private person's defaulted services line is refused instead of silently left without Estonian VAT (T38). Parties
/// without a treatment (stored before the change) are in <see cref="VatNoTreatmentPostgresTests"/>.
/// </summary>
public sealed class VatRefuseRatherThanGuessTests
{
    /// <summary>Customer P "Jane Doe": a private person outside the EU, no registration or VAT number.</summary>
    public static readonly Guid CustomerP = new("00000000-0000-4000-8000-00000000c0a1");

    /// <summary>Customer X2: a business outside the EU known only by its VAT number.</summary>
    public static readonly Guid CustomerX2 = new("00000000-0000-4000-8000-00000000c0a2");

    // Codes and rules the amended spec names (decisions 5, 11, 12 and 15); no constants exist for them yet.
    public const string CustomerTreatmentRequired = "customer.vat-treatment-required";
    public const string TreatmentRequiredRule = "vat-treatment-required";
    public const string BusinessPartyRequired = "tax.business-party-required";
    public const string BusinessPartyRule = "outside-scope-needs-business";
    public const string EuPartyEstonianVatNumber = "localization.ee.eu-party-estonian-vat-number";
    public const string EuPartyEstonianVatNumberRule = "eu-needs-foreign-vat-number";

    public static CreateCustomer NewCustomerP() =>
        new(Id(), CustomerP, "Jane Doe", EstonianPostingGroups.Foreign, 14, null, null, "5 Elm Street, Toronto", VatTreatment: PartyVatTreatment.NonEu);

    public static CreateCustomer NewCustomerX2() =>
        new(Id(), CustomerX2, "Example AG", EstonianPostingGroups.Foreign, 30, null, "CHE-123.456.789 MWST", "Bahnhofstrasse 1, Zürich", VatTreatment: PartyVatTreatment.NonEu);

    private static PostSalesInvoice InvoiceTo(Guid customer, params SalesLine[] lines) => new(Id(), customer, Nov5, lines);

    private static T Posted<T>(ExecutionResult result)
        where T : Event =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<T>());

    /// <summary>The customer's treatment, nullable whatever the state member's type (spec decision 5: it may be none).</summary>
    private static PartyVatTreatment? TreatmentOf(CustomerState state) => state.VatTreatment;

    private static CustomerState? StateOf(InMemoryKernel kernel, Guid customer) => kernel.State<CustomerState>(SalesStreams.Customer(Company, customer));

    // --- T34: the treatment must be stated on create ------------------------------------------------------------

    [Fact]
    public void T34_a_customer_created_with_a_null_treatment_is_refused_on_the_field_with_a_suggestion_and_nothing_is_saved()
    {
        // [SCENARIO] T34, decision 5 (#194 item 59.1): no silent 'domestic'. A domestic default would charge
        // Estonian VAT to a foreign party nobody looked at.
        var create = NewCustomer() with { VatTreatment = null };

        var result = WithPack().When(create).ThenRefused(CustomerTreatmentRequired, "vatTreatment");

        var error = Error(result, CustomerTreatmentRequired);
        Assert.Equal(TreatmentRequiredRule, error.Rule);
        Assert.Equal("customer.create", error.Suggestion?.Command);
        Assert.Null(StateOf(result.Kernel, CustomerC));
        Assert.DoesNotContain(result.Kernel.RecordVersions, v => v.Record == SalesStreams.Customer(Company, CustomerC));
    }

    [Fact]
    public void T34_a_customer_create_payload_that_leaves_the_treatment_out_is_refused_the_same_way()
    {
        // [SCENARIO] T34: an API caller sends JSON; a member left out is read as not stated, never as domestic.
        const string payload = """{"commandId":"7d0c6f1e-3d0a-4f39-9a1e-1d1b7a0c0a01","customerId":"00000000-0000-4000-8000-00000000c0c1","name":"Acme OÜ","postingGroup":"DOMESTIC","paymentTermsDays":14}""";
        var create = JsonSerializer.Deserialize<CreateCustomer>(payload, KernelJson.Options)!;

        WithPack().When(create).ThenRefused(CustomerTreatmentRequired, "vatTreatment");
    }

    [Fact]
    public void T5_a_customer_created_with_each_treatment_keeps_it()
    {
        // [SCENARIO] T5 (amended): the stated treatment is stored as given, including domestic.
        var kernel = NewKernel(null, NewCustomer(), NewCustomerN(), NewCustomerX(), NewCustomerP());

        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Domestic, TreatmentOf(StateOf(kernel, CustomerC)!));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, TreatmentOf(StateOf(kernel, CustomerN)!));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.NonEu, TreatmentOf(StateOf(kernel, CustomerX)!));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.NonEu, TreatmentOf(StateOf(kernel, CustomerP)!));
    }

    // --- T37: an EU customer has a foreign VAT number (Estonian pack) -------------------------------------------

    [Theory]
    [InlineData("EE100000009")]
    [InlineData("  ee100000009")]
    public void T37_an_eu_customer_with_an_estonian_vat_number_is_refused_on_the_treatment(string vatNumber)
    {
        // [SCENARIO] T37, decision 15 (#194 item 59.5): an Estonian VAT number makes the buyer domestic for Estonian
        // VAT; 'eu' would zero-rate or reverse-charge a supply that carries Estonian VAT.
        var result = WithPack()
            .When(NewCustomerN(vatNumber: vatNumber))
            .ThenRefused(EuPartyEstonianVatNumber, "vatTreatment");

        var error = Error(result, EuPartyEstonianVatNumber);
        Assert.Equal(EuPartyEstonianVatNumberRule, error.Rule);
        Assert.NotNull(error.Suggestion);
        Assert.Null(StateOf(result.Kernel, CustomerN));
    }

    [Fact]
    public void T37_a_domestic_customer_with_an_estonian_vat_number_may_not_become_eu_and_stays_as_it_was()
    {
        // [SCENARIO] T37: C has EE100000001.
        var result = WithCustomer()
            .When(new UpdateCustomer(Id(), CustomerC, VatTreatment: PartyVatTreatment.Eu))
            .ThenRefused(EuPartyEstonianVatNumber, "vatTreatment");

        var c = StateOf(result.Kernel, CustomerC)!;
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Domestic, TreatmentOf(c));
        Assert.Equal(1, c.Version);
    }

    [Fact]
    public void T37_an_eu_customer_may_not_be_given_an_estonian_vat_number()
    {
        // [SCENARIO] T37: the refusal is on the field the command changed.
        var result = WithPack()
            .GivenExecuted(NewCustomerN())
            .When(new UpdateCustomer(Id(), CustomerN, VatNumber: Optional.Of("EE100000009")))
            .ThenRefused(EuPartyEstonianVatNumber, "vatNumber");

        Assert.Equal("SE556677889901", StateOf(result.Kernel, CustomerN)!.VatNumber);
    }

    [Fact]
    public void T37_T6_a_customer_may_become_eu_together_with_a_foreign_vat_number_and_an_estonian_number_is_fine_for_domestic()
    {
        // [SCENARIO] T6 (amended) and T37: the rule looks at the resulting party, not at each member alone; a
        // domestic party keeps its EE number; an eu party moving home may take an EE number with 'domestic'.
        var kernel = NewKernel(null, NewCustomer(), NewCustomerN());

        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("SE556677889901"), VatTreatment: PartyVatTreatment.Eu));
        var c = StateOf(kernel, CustomerC)!;
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, TreatmentOf(c));
        Assert.Equal(("SE556677889901", 2L), (c.VatNumber, c.Version));

        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerN, VatNumber: Optional.Of("EE100000009"), VatTreatment: PartyVatTreatment.Domestic));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Domestic, TreatmentOf(StateOf(kernel, CustomerN)!));
    }

    // --- T38: outside the scope only for a business --------------------------------------------------------------

    [Fact]
    public void T38_a_private_person_outside_the_eu_gets_no_outside_scope_services_line_by_default()
    {
        // [SCENARIO] T38, decision 12 (#194 item 59.3): B2C services are generally taxed where the supplier is, so
        // Estonian VAT may apply; a person picks the category. Nothing posts and no number is drawn.
        var result = WithPack()
            .GivenExecuted(NewCustomerP())
            .When(InvoiceTo(CustomerP, Defaulted(3m, 100.00m)))
            .ThenRefused(BusinessPartyRequired, "lines[0].taxCategory");

        var error = Error(result, BusinessPartyRequired);
        Assert.Equal(BusinessPartyRule, error.Rule);
        Assert.Equal("customer.update", error.Suggestion?.Command);
        Assert.Empty(result.Kernel.Journal);
        Assert.Null(result.Kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, "SI-1")));
    }

    [Fact]
    public void T38_the_refusal_names_the_services_line_and_not_the_goods_line_beside_it()
    {
        // [SCENARIO] T38: only the outside-the-scope line is refused; the export line beside it resolves.
        var result = WithPack()
            .GivenExecuted(NewCustomerP())
            .When(InvoiceTo(CustomerP, Defaulted(1m, 1000.00m, EstonianPostingGroups.Goods, "Machine"), Defaulted(3m, 100.00m)))
            .ThenRefused(BusinessPartyRequired, "lines[1].taxCategory");

        Assert.DoesNotContain(result.Executed.Errors, e => e.Field == "lines[0].taxCategory");
    }

    [Fact]
    public void T38_goods_to_a_private_person_outside_the_eu_are_still_an_export()
    {
        // [SCENARIO] T38: zero-rated export needs no registration or VAT number, only outside the scope does.
        var result = WithPack()
            .GivenExecuted(NewCustomerP())
            .When(InvoiceTo(CustomerP, Defaulted(1m, 1000.00m, EstonianPostingGroups.Goods, "Machine")))
            .ThenLines((EstonianAccounts.Receivables, 1000.00m), (EstonianAccounts.Revenue, -1000.00m))
            .ThenLedgerBalances();

        var line = Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Export, 0m), (line.TaxCategory, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard, PartyVatTreatment.NonEu), line.TaxDefault);
    }

    [Fact]
    public void T38_a_private_persons_services_line_naming_standard_posts_estonian_vat()
    {
        var result = WithPack()
            .GivenExecuted(NewCustomerP())
            .When(InvoiceTo(CustomerP, Line(3m, 100.00m, taxCategory: EstonianTaxCategories.Standard)))
            .ThenLines((EstonianAccounts.Receivables, 372.00m), (EstonianAccounts.Revenue, -300.00m), (EstonianAccounts.VatPayable, -72.00m));

        var line = Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Standard, 24m, 72.00m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Null(line.TaxDefault);
    }

    [Fact]
    public void T38_a_business_outside_the_eu_known_by_its_vat_number_alone_gets_outside_scope()
    {
        // [SCENARIO] T38: a registration number or a VAT number is enough.
        var result = WithPack()
            .GivenExecuted(NewCustomerX2())
            .When(InvoiceTo(CustomerX2, Defaulted(3m, 100.00m)))
            .ThenLines((EstonianAccounts.Receivables, 300.00m), (EstonianAccounts.Revenue, -300.00m));

        var line = Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.OutsideScope, 0m), (line.TaxCategory, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.NonEu), line.TaxDefault);
    }

    [Fact]
    public void T38_the_rule_reads_the_party_at_posting_so_adding_a_registration_number_lets_the_line_resolve()
    {
        // [SCENARIO] T38: the suggested customer.update is the way out for a business; the next posting uses it.
        var kernel = NewKernel(null, NewCustomerP());
        var refused = kernel.Execute(TestContexts.Default, CommandPlan.Of(InvoiceTo(CustomerP, Defaulted(3m, 100.00m))));
        Assert.Contains(refused.Errors, e => e.Code == BusinessPartyRequired && e.Field == "lines[0].taxCategory");

        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerP, Name: "Jane Doe Consulting Ltd", RegistrationNumber: Optional.Of("BC1234567")));
        var posted = Run(kernel, TestContexts.Default, InvoiceTo(CustomerP, Defaulted(3m, 100.00m)));

        var line = Assert.Single(Posted<SalesInvoicePosted>(posted).Lines);
        Assert.Equal(EstonianTaxCategories.OutsideScope, line.TaxCategory);
        Assert.Equal("SI-1", Posted<SalesInvoicePosted>(posted).No);
    }

    [Fact]
    public void T38_a_simulated_invoice_to_a_private_person_gives_the_same_refusal_and_writes_nothing()
    {
        // [INVARIANT] Simulate equals commit for the new refusal (design rule 3).
        var kernel = NewKernel(null, NewCustomerP());
        var plan = CommandPlan.Of(InvoiceTo(CustomerP, Defaulted(3m, 100.00m), Defaulted(1m, 50.00m)));
        var logged = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, plan);
        var executed = kernel.Execute(TestContexts.Default, plan);

        Assert.False(simulated.Succeeded);
        Assert.Equal(
            new[] { ("lines[0].taxCategory", BusinessPartyRequired), ("lines[1].taxCategory", BusinessPartyRequired) },
            executed.Errors.Where(e => e.Field?.EndsWith(".taxCategory", StringComparison.Ordinal) == true).Select(e => (e.Field!, e.Code)).Order().ToArray());
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Equal(logged, kernel.Log.Count);
    }
}
