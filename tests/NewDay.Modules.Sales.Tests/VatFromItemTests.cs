using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c>, customers and sales invoices (T5, T6, T8–T18): a sales line left without a
/// tax category gets its product posting group's default, switched by the customer's VAT treatment through the
/// Estonian pack's mapping; a category named on the line is final; the posted line records where its category came
/// from; credit memos copy it; explain shows it.
/// </summary>
public sealed class VatFromItemTests
{
    /// <summary>Customer N "Nordic Design AB": an EU business with a VAT number.</summary>
    public static readonly Guid CustomerN = new("00000000-0000-4000-8000-00000000c0e1");

    /// <summary>Customer X "Example Inc": a business outside the EU with a registration number and no VAT number.</summary>
    public static readonly Guid CustomerX = new("00000000-0000-4000-8000-00000000c0f1");

    private static readonly DateOnly Nov20 = new(2026, 11, 20);

    public static CreateCustomer NewCustomerN(PartyVatTreatment? treatment = PartyVatTreatment.Eu, string? vatNumber = "SE556677889901") =>
        new(Id(), CustomerN, "Nordic Design AB", EstonianPostingGroups.EuropeanUnion, 14, null, vatNumber, "Strandvägen 1, Stockholm", treatment);

    public static CreateCustomer NewCustomerX() =>
        new(Id(), CustomerX, "Example Inc", EstonianPostingGroups.Foreign, 30, "C-4471901", null, "1 Main St, New York", PartyVatTreatment.NonEu);

    /// <summary>A line without a tax category, so it is defaulted from <paramref name="productGroup"/>.</summary>
    public static SalesLine Defaulted(decimal quantity, decimal unitPrice, string productGroup = EstonianPostingGroups.Services, string description = "Consulting") =>
        new(description, quantity, unitPrice, productGroup, TaxCategory: null);

    private static PostSalesInvoice InvoiceTo(Guid customer, params SalesLine[] lines) => new(Id(), customer, Nov5, lines);

    private static UpdateProductPostingGroup SetDefault(string group, string? category) =>
        new(Id(), group, DefaultTaxCategory: category is null ? Optional.Clear<string?>() : Optional.Of(category));

    private static T Posted<T>(ExecutionResult result)
        where T : Event =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<T>());

    /// <summary>A treatment boxed, so "no treatment" can be asserted whether or not the member is nullable yet.</summary>
    public static object? Boxed(PartyVatTreatment? treatment) => treatment;

    private static TaxCategoryDefault ServicesDefault(PartyVatTreatment treatment, string category = EstonianTaxCategories.Standard) =>
        new(EstonianPostingGroups.Services, category, treatment);

    // --- T5 / T6: the customer's VAT treatment ------------------------------------------------------------------

    [Fact]
    public void T5_an_eu_customer_without_a_vat_number_is_refused_with_a_suggestion()
    {
        // [SCENARIO] T5, decision 5: an EU treatment zero-rates or reverse-charges, which needs the buyer's VAT number.
        var result = WithPack().When(NewCustomerN(vatNumber: null)).ThenRefused(SalesErrors.CustomerVatNumberRequired, "vatNumber");

        Assert.NotNull(Error(result, SalesErrors.CustomerVatNumberRequired).Suggestion);
        Assert.Null(result.Kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerN)));
    }

    [Fact]
    public void T6_a_customer_update_sets_keeps_or_refuses_the_treatment()
    {
        // [SCENARIO] T6 (amended 30 Nov): C may become eu together with a foreign VAT number (its own EE number would
        // be refused, T37); a treatment left out is kept; clearing N's VAT number while it is eu is refused.
        var kernel = NewKernel(null, NewCustomer(), NewCustomerN());

        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerC, VatNumber: Optional.Of("SE556677889901"), VatTreatment: PartyVatTreatment.Eu));
        var c = kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerC))!;
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, c.VatTreatment);
        Assert.Equal(2L, c.Version);

        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerN, "Nordic Design Group AB"));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerN))!.VatTreatment);

        var cleared = kernel.Execute(TestContexts.Default, CommandPlan.Of(new UpdateCustomer(Id(), CustomerN, VatNumber: Optional.Clear<string?>())));
        Assert.False(cleared.Committed);
        Assert.Contains(cleared.Errors, e => e.Code == SalesErrors.CustomerVatNumberRequired && e.Field == "vatNumber");
    }

    [Fact]
    public void T6_a_customer_state_stored_before_treatments_existed_reads_without_a_treatment()
    {
        // [SCENARIO] T6/T17/T35 (amended 30 Nov, #194 item 59.1): the state row has no vatTreatment member; it must
        // still read, with no treatment: never a silent 'domestic'.
        const string old = """{"customerId":"00000000-0000-4000-8000-00000000c0c1","name":"Acme OÜ","postingGroup":"DOMESTIC","paymentTermsDays":14,"registrationNumber":"10000001","vatNumber":"EE100000001","address":"Tartu mnt 1, Tallinn","version":1}""";

        var state = JsonSerializer.Deserialize<CustomerState>(old, KernelJson.Options)!;

        Assert.Null(Boxed(state.VatTreatment));
        Assert.Equal(1, state.Version);
    }

    // --- T8 / T9: domestic --------------------------------------------------------------------------------------

    [Fact]
    public void T8_V1_with_the_categories_left_out_posts_exactly_V1_and_records_the_default()
    {
        // [SCENARIO] T8: SERVICES defaults to STANDARD in the Estonian pack; customer C is domestic, so nothing maps.
        var expectedLines = SalesInvoiceTests.V1Posted().Lines.Select(l => l with { TaxDefault = ServicesDefault(PartyVatTreatment.Domestic) }).ToArray();
        var expected = SalesInvoiceTests.V1Posted() with { Lines = expectedLines };
        var invoice = new PostSalesInvoice(Id(), CustomerC, Nov5, [Defaulted(3m, 100.00m, description: "Consulting"), Defaulted(1m, 50.00m, description: "Travel")]);

        var result = WithCustomer()
            .When(invoice)
            .ThenEvents(expected)
            .ThenLines((EstonianAccounts.Receivables, 434.00m), (EstonianAccounts.Revenue, -350.00m), (EstonianAccounts.VatPayable, -84.00m))
            .ThenLedgerBalances();

        // Simulate shows the defaulted category (design rule 3) ...
        Assert.Equal(Json(expected), Json(Posted<SalesInvoicePosted>(result.Simulated)));

        // ... and no defaulter rewrote the command: the audit keeps what the caller gave (decision 7).
        var decided = Assert.IsType<PostSalesInvoice>(Assert.Single(result.Executed.Steps).Command);
        Assert.All(decided.Lines, l => Assert.Null(l.TaxCategory));
    }

    [Fact]
    public void T9_a_category_named_on_a_domestic_line_is_used_and_recorded_as_set_on_the_line()
    {
        var result = WithCustomer().When(Invoice(Line(3m, 100.00m, taxCategory: EstonianTaxCategories.Reduced9)));

        var line = Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Reduced9, 9m, 27.00m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Null(line.TaxDefault);
    }

    // --- T10 / T11: EU customer ---------------------------------------------------------------------------------

    [Fact]
    public void T10_an_eu_customers_services_and_goods_map_to_eu_services_and_eu_goods_without_vat()
    {
        // [SCENARIO] T10: STANDARD × SERVICES → EU-SERVICES (buyer reverse-charges), STANDARD × GOODS → EU-GOODS (0%).
        var result = WithPack()
            .GivenExecuted(NewCustomerN())
            .When(InvoiceTo(CustomerN, Defaulted(3m, 100.00m), Defaulted(2m, 500.00m, EstonianPostingGroups.Goods, "Chairs")))
            .ThenLines((EstonianAccounts.Receivables, 1300.00m), (EstonianAccounts.Revenue, -1300.00m))
            .ThenLedgerBalances();

        var invoice = Posted<SalesInvoicePosted>(result.Executed);
        Assert.Equal((1300.00m, 0.00m, 1300.00m), (invoice.Net, invoice.Tax, invoice.Total));
        Assert.Equal(
            new[]
            {
                (EstonianTaxCategories.EuServices, 0m, 0m, (TaxCategoryDefault?)ServicesDefault(PartyVatTreatment.Eu)),
                (EstonianTaxCategories.EuGoods, 0m, 0m, (TaxCategoryDefault?)new TaxCategoryDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard, PartyVatTreatment.Eu)),
            },
            invoice.Lines.Select(l => (l.TaxCategory, l.TaxRate, l.TaxAmount, l.TaxDefault)).ToArray());
    }

    [Fact]
    public void T11_a_category_named_on_an_eu_customers_line_is_never_mapped()
    {
        // [SCENARIO] T11, decision 3: e.g. a service tied to Estonian property is taxed in Estonia whoever buys it.
        var result = WithPack().GivenExecuted(NewCustomerN()).When(InvoiceTo(CustomerN, Line(3m, 100.00m, taxCategory: EstonianTaxCategories.Standard)));

        var line = Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Standard, 24m, 72.00m, (TaxCategoryDefault?)null), (line.TaxCategory, line.TaxRate, line.TaxAmount, line.TaxDefault));
    }

    // --- T12: non-EU customer -----------------------------------------------------------------------------------

    [Fact]
    public void T12_goods_to_a_non_eu_customer_are_an_export_at_zero()
    {
        var result = WithPack()
            .GivenExecuted(NewCustomerX())
            .When(InvoiceTo(CustomerX, Defaulted(1m, 1000.00m, EstonianPostingGroups.Goods, "Machine")))
            .ThenLines((EstonianAccounts.Receivables, 1000.00m), (EstonianAccounts.Revenue, -1000.00m));

        var line = Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Export, 0m), (line.TaxCategory, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard, PartyVatTreatment.NonEu), line.TaxDefault);
    }

    [Fact]
    public void T12_services_to_a_non_eu_customer_are_outside_the_scope_of_estonian_vat()
    {
        // [SCENARIO] T12, open question 1 (c): the place of supply is abroad; OUTSIDE-SCOPE, 0%, no VAT line. Not
        // ZERO or EXPORT, which are Estonian supplies at 0%.
        var result = WithPack()
            .GivenExecuted(NewCustomerX())
            .When(InvoiceTo(CustomerX, Defaulted(3m, 100.00m)))
            .ThenLines((EstonianAccounts.Receivables, 300.00m), (EstonianAccounts.Revenue, -300.00m))
            .ThenLedgerBalances();

        var invoice = Posted<SalesInvoicePosted>(result.Executed);
        Assert.Equal((300.00m, 0.00m, 300.00m), (invoice.Net, invoice.Tax, invoice.Total));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((EstonianTaxCategories.OutsideScope, 0m, 0m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Equal(ServicesDefault(PartyVatTreatment.NonEu), line.TaxDefault);
        Assert.Equal(Json(invoice), Json(Posted<SalesInvoicePosted>(result.Simulated)));
    }

    [Fact]
    public void T12_a_non_eu_customers_line_of_a_group_the_pack_does_not_map_is_refused_and_may_name_its_category()
    {
        // [SCENARIO] T12, decision 6: the pack's rows name SERVICES and GOODS; a company's own group CONSULTING
        // (default STANDARD) has no row, so a defaulted line is refused rather than charged a guessed VAT; the error
        // names the setup command that would map it. Naming the category on the line posts.
        var consulting = new Command[]
        {
            new CreateProductPostingGroup(Id(), "CONSULTING", "Konsultatsioon", EstonianTaxCategories.Standard),
            new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Foreign, "CONSULTING", EstonianAccounts.Revenue, EstonianAccounts.Purchases),
        };

        var refused = WithPack()
            .GivenExecuted(consulting)
            .GivenExecuted(NewCustomerX())
            .When(InvoiceTo(CustomerX, Defaulted(3m, 100.00m, "CONSULTING")))
            .ThenRefused(FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory");
        Assert.Equal("tax.set-treatment-mapping", Error(refused, FinanceErrors.TaxNoTreatmentMapping).Suggestion?.Command);
        Assert.Empty(refused.Kernel.Journal);

        var named = WithPack().GivenExecuted(consulting).GivenExecuted(NewCustomerX())
            .When(InvoiceTo(CustomerX, Line(3m, 100.00m, productGroup: "CONSULTING", taxCategory: EstonianTaxCategories.Zero)));
        var line = Assert.Single(Posted<SalesInvoicePosted>(named.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Zero, (TaxCategoryDefault?)null), (line.TaxCategory, line.TaxDefault));
    }

    // --- T32 / T33: reduced rates with EU and non-EU customers (open question 3) ----------------------------------

    [Theory]
    [InlineData(EstonianPostingGroups.Services, EstonianTaxCategories.Press, "eu", EstonianTaxCategories.EuServices)]
    [InlineData(EstonianPostingGroups.Services, EstonianTaxCategories.Reduced9, "eu", EstonianTaxCategories.EuServices)]
    [InlineData(EstonianPostingGroups.Goods, EstonianTaxCategories.Reduced9, "eu", EstonianTaxCategories.EuGoods)]
    [InlineData(EstonianPostingGroups.Goods, EstonianTaxCategories.Press, "eu", EstonianTaxCategories.EuGoods)]
    [InlineData(EstonianPostingGroups.Goods, EstonianTaxCategories.Reduced9, "non-eu", EstonianTaxCategories.Export)]
    [InlineData(EstonianPostingGroups.Services, EstonianTaxCategories.Press, "non-eu", EstonianTaxCategories.OutsideScope)]
    public void T32_a_reduced_rate_default_maps_like_STANDARD_for_eu_and_non_eu_customers(string group, string groupDefault, string customer, string expected)
    {
        // [SCENARIO] T32: e-publications (PRESS, REDUCED-9) to an EU business are reverse-charged by the buyer, books
        // (REDUCED-9) to an EU business are an intra-EU supply at 0%, to a non-EU buyer an export; no Estonian VAT in
        // any case. A wrong implementation keeps the 9% (no row) or refuses the line.
        var (customerId, treatment, create) = customer == "eu"
            ? (CustomerN, PartyVatTreatment.Eu, (Command)NewCustomerN())
            : (CustomerX, PartyVatTreatment.NonEu, (Command)NewCustomerX());

        var result = WithPack()
            .GivenExecuted(create, SetDefault(group, groupDefault))
            .When(InvoiceTo(customerId, Defaulted(2m, 500.00m, group, "Raamatud")))
            .ThenLines((EstonianAccounts.Receivables, 1000.00m), (EstonianAccounts.Revenue, -1000.00m))
            .ThenLedgerBalances();

        var invoice = Posted<SalesInvoicePosted>(result.Executed);
        Assert.Equal((1000.00m, 0.00m, 1000.00m), (invoice.Net, invoice.Tax, invoice.Total));
        var line = Assert.Single(invoice.Lines);
        Assert.Equal((expected, 0m, 0m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Equal(new TaxCategoryDefault(group, groupDefault, treatment), line.TaxDefault);
    }

    [Fact]
    public void T33_accommodation_to_an_eu_business_is_not_mapped_because_it_is_taxed_where_the_property_is()
    {
        // [SCENARIO] T33: a hotel night in Estonia carries Estonian VAT 13% whoever the guest is; mapping it to
        // EU-SERVICES would zero it silently, so the pack has no ACCOMMODATION row and the line names its category.
        var refused = WithPack()
            .GivenExecuted(NewCustomerN(), SetDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Accommodation))
            .When(InvoiceTo(CustomerN, Defaulted(1m, 100.00m, description: "Majutus")))
            .ThenRefused(FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory");
        Assert.Empty(refused.Kernel.Journal);

        var named = WithPack()
            .GivenExecuted(NewCustomerN(), SetDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Accommodation))
            .When(InvoiceTo(CustomerN, Line(1m, 100.00m, "Majutus", taxCategory: EstonianTaxCategories.Accommodation)));
        var line = Assert.Single(Posted<SalesInvoicePosted>(named.Executed).Lines);
        Assert.Equal((EstonianTaxCategories.Accommodation, 13m, 13.00m, (TaxCategoryDefault?)null), (line.TaxCategory, line.TaxRate, line.TaxAmount, line.TaxDefault));
    }

    // --- T13: missing setup -------------------------------------------------------------------------------------

    [Fact]
    public void T13_a_group_without_a_default_and_a_group_without_a_record_are_refused_on_their_fields()
    {
        var consulting = new Command[]
        {
            new CreateProductPostingGroup(Id(), "CONSULTING", "Konsultatsioon"),
            new SetGeneralPostingSetup(Id(), EstonianPostingGroups.Domestic, "CONSULTING", EstonianAccounts.Revenue, EstonianAccounts.Purchases),
        };

        var noDefault = WithCustomer().GivenExecuted(consulting)
            .When(Invoice(Defaulted(1m, 100.00m, "CONSULTING")))
            .ThenRefused(FinanceErrors.TaxNoDefaultCategory, "lines[0].taxCategory");
        Assert.Equal("posting.update-product-group", Error(noDefault, FinanceErrors.TaxNoDefaultCategory).Suggestion?.Command);

        WithCustomer().When(Invoice(Defaulted(1m, 100.00m, "NOPE"))).ThenRefused(FinanceErrors.PostingGroupNotFound, "lines[0].productGroup");

        var named = WithCustomer().GivenExecuted(consulting).When(Invoice(Line(1m, 100.00m, productGroup: "CONSULTING")));
        Assert.Equal(24.00m, Posted<SalesInvoicePosted>(named.Executed).Tax);
    }

    // --- T14 / T15: changes of the default ----------------------------------------------------------------------

    [Fact]
    public void T14_a_changed_default_leaves_posted_invoices_alone_and_applies_to_the_next()
    {
        var kernel = NewKernel(null, NewCustomer());
        Run(kernel, TestContexts.Default, Invoice(Defaulted(3m, 100.00m)));
        var si1 = SalesStreams.Invoice(Company, "SI-1");
        var before = Json(kernel.State<SalesInvoiceState>(si1));
        var logged = kernel.Log.Count(e => e.Stream == si1);

        Run(kernel, TestContexts.Default, SetDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Reduced9));
        var si2 = Run(kernel, TestContexts.Default, Invoice(Defaulted(3m, 100.00m)));

        Assert.Equal(before, Json(kernel.State<SalesInvoiceState>(si1)));
        Assert.Equal(logged, kernel.Log.Count(e => e.Stream == si1));
        var line = Assert.Single(Posted<SalesInvoicePosted>(si2).Lines);
        Assert.Equal((EstonianTaxCategories.Reduced9, 9m, 27.00m), (line.TaxCategory, line.TaxRate, line.TaxAmount));
        Assert.Equal(ServicesDefault(PartyVatTreatment.Domestic, EstonianTaxCategories.Reduced9), line.TaxDefault);
    }

    [Fact]
    public void T15_a_default_changed_earlier_in_the_same_plan_is_used_by_the_invoice()
    {
        var result = WithCustomer().When(SetDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Reduced9), Invoice(Defaulted(3m, 100.00m)));

        Assert.Equal(EstonianTaxCategories.Reduced9, Assert.Single(Posted<SalesInvoicePosted>(result.Executed).Lines).TaxCategory);
        Assert.Equal(27.00m, Posted<SalesInvoicePosted>(result.Simulated).Tax);
    }

    // --- T16: credit memos --------------------------------------------------------------------------------------

    [Fact]
    public void T16_a_credit_memo_copies_the_invoices_categories_and_sources_whatever_changed_since()
    {
        var kernel = NewKernel(null, NewCustomerN());
        var si1 = Run(kernel, TestContexts.Default, InvoiceTo(CustomerN, Defaulted(3m, 100.00m)));
        var invoice = Posted<SalesInvoicePosted>(si1);
        Assert.Equal(EstonianTaxCategories.EuServices, Assert.Single(invoice.Lines).TaxCategory);

        Run(kernel, TestContexts.Default, new UpdateCustomer(Id(), CustomerN, VatTreatment: PartyVatTreatment.Domestic));
        Run(kernel, TestContexts.Default, SetDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Reduced9));
        var sc1 = Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov20));

        var memo = Posted<SalesCreditMemoPosted>(sc1);
        Assert.Equal(Json(invoice.Lines), Json(memo.Lines));
        Assert.Equal(ServicesDefault(PartyVatTreatment.Eu), Assert.Single(memo.Lines).TaxDefault);
        Assert.Equal(
            AccountsAndAmounts(Entry(kernel, "SI-1").Entry).Select(l => (l.Account, -l.Amount)).ToArray(),
            AccountsAndAmounts(Entry(kernel, "SC-1").Entry));
    }

    // --- T17: events stored before this change ------------------------------------------------------------------

    /// <summary>One line of an invoice as the event store holds invoices posted before this change. Never edit.</summary>
    private const string StoredOldInvoiceJson = """
        {"no":"SI-1","customerId":"00000000-0000-4000-8000-00000000c0c1","customerName":"Acme OÜ","reference":null,"postingDate":"2026-11-05","documentDate":"2026-11-05","vatDate":"2026-11-05","dueDate":"2026-11-19","currency":"EUR","exchangeRate":1,"net":300.00,"tax":72.00,"total":372.00,"totalAccounting":372.00,"receivablesAccount":"1200","lines":[{"lineNo":1,"description":"Consulting","quantity":3,"unitPrice":100.00,"amount":300.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":72.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0}}],"taxLines":[{"entryLine":2,"category":"STANDARD","treatment":"normal","rate":24,"rateValidFrom":"2025-07-01","taxDate":"2026-11-05","base":300.00,"amount":72.00,"baseAccounting":300.00,"amountAccounting":72.00,"account":"2410"}]}
        """;

    [Fact]
    public void T17_an_invoice_stored_before_this_change_reads_with_its_category_as_set_on_the_line()
    {
        var type = ModuleCatalog.Build(AllModules()).EventType("sales.invoice-posted");

        var read = Assert.IsType<SalesInvoicePosted>(JsonSerializer.Deserialize(StoredOldInvoiceJson, type!, KernelJson.Options));

        var line = Assert.Single(read.Lines);
        Assert.Equal(EstonianTaxCategories.Standard, line.TaxCategory);
        Assert.Null(line.TaxDefault);
    }

    // --- T18: explain -------------------------------------------------------------------------------------------

    private static ExplainFact? Fact(ExplainedLine line, string code) => line.Facts.SingleOrDefault(f => f.Code == code);

    private static async Task<ExplainedLine> VatLineOf(InMemoryKernel kernel, string documentNo)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(documentNo)), Ct);
        Assert.NotNull(explanation);
        return Assert.Single(Assert.Single(explanation.Entries, e => e.DocumentNo == documentNo).Lines, l => l.Line.Account == EstonianAccounts.VatPayable);
    }

    [Fact]
    public async Task T18_explain_of_a_vat_line_says_where_its_category_came_from()
    {
        var kernel = NewKernel(null, NewCustomer());
        Run(kernel, TestContexts.Default, Invoice(Defaulted(3m, 100.00m), Defaulted(1m, 50.00m)));
        Run(kernel, TestContexts.Default, Invoice(Line(3m, 100.00m), Line(1m, 50.00m)));
        Run(kernel, TestContexts.Default, Invoice(Defaulted(3m, 100.00m), Line(1m, 50.00m)));

        var si1 = await VatLineOf(kernel, "SI-1");
        Assert.Equal("product-group", Fact(si1, TaxLineFacts.CategorySource)?.Value);
        Assert.Equal(EstonianPostingGroups.Services, Fact(si1, TaxLineFacts.ProductGroup)?.Value);
        Assert.Equal(FinanceStreams.ProductPostingGroup(Company, EstonianPostingGroups.Services), Fact(si1, TaxLineFacts.ProductGroup)?.Source);
        Assert.Equal(EstonianTaxCategories.Standard, Fact(si1, TaxLineFacts.DefaultCategory)?.Value);
        Assert.Equal("domestic", Fact(si1, TaxLineFacts.PartyTreatment)?.Value);
        Assert.Equal(SalesStreams.Customer(Company, CustomerC), Fact(si1, TaxLineFacts.PartyTreatment)?.Source);
        Assert.All(si1.Facts, f => Assert.False(string.IsNullOrWhiteSpace(f.Label), $"Fact {f.Code} needs a label."));

        var si2 = await VatLineOf(kernel, "SI-2");
        Assert.Equal("line", Fact(si2, TaxLineFacts.CategorySource)?.Value);
        Assert.Null(Fact(si2, TaxLineFacts.ProductGroup));
        Assert.Null(Fact(si2, TaxLineFacts.DefaultCategory));

        var si3 = await VatLineOf(kernel, "SI-3");
        Assert.Equal("mixed", Fact(si3, TaxLineFacts.CategorySource)?.Value);
        Assert.Null(Fact(si3, TaxLineFacts.ProductGroup));
    }
}
