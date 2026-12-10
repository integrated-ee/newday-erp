using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c>, vendors and purchase invoices (T7, T17, T19–T23): a purchase line names its
/// expense account and may name a product posting group; without a tax category it gets the group's default, switched
/// by the vendor's VAT treatment through the Estonian pack's mapping (EU services → reverse charge, EU goods →
/// intra-EU acquisition). A line with neither is refused, so today's lines (category given) post as before.
/// </summary>
public sealed class PurchaseVatFromItemTests
{
    /// <summary>Vendor Z "Globex LLC": outside the EU.</summary>
    private static readonly Guid VendorZ = new("00000000-0000-4000-8000-00000000f0f3");

    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static CreateVendor NewVendorWEu(string? vatNumber = "IE6388047V") =>
        new(Id(), VendorW, VendorWName, EstonianPostingGroups.EuropeanUnion, 30, null, vatNumber, "1 Dock Road, Dublin", null, PartyVatTreatment.Eu);

    private static CreateVendor NewVendorZ() =>
        new(Id(), VendorZ, "Globex LLC", EstonianPostingGroups.Foreign, 30, null, null, "1 Main St, Boston", null, PartyVatTreatment.NonEu);

    /// <summary>A line to <paramref name="account"/> of <paramref name="productGroup"/> without a tax category.</summary>
    private static PurchaseLine Defaulted(decimal quantity, decimal unitPrice, string account, string productGroup, string description = "Item") =>
        new(description, quantity, unitPrice, account, TaxCategory: null, ProductGroup: productGroup);

    private static PostPurchaseInvoice InvoiceOf(Guid vendor, string vendorInvoiceNo, DateOnly documentDate, DateOnly postingDate, params PurchaseLine[] lines) =>
        new(Id(), vendor, vendorInvoiceNo, documentDate, postingDate, lines);

    /// <summary>A treatment boxed, so "no treatment" can be asserted whether or not the member is nullable yet.</summary>
    internal static object? Boxed(PartyVatTreatment? treatment) => treatment;

    private static PurchaseInvoicePosted Posted(ExecutionResult result) => Assert.Single(result.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>());

    // --- T7 vendors ---------------------------------------------------------------------------------------------

    [Fact]
    public void T7_vendors_keep_the_treatment_they_were_created_with_and_eu_needs_a_vat_number()
    {
        // [SCENARIO] T7 (amended 30 Nov): V is created domestic (stated, decision 5), W eu, Z non-eu.
        var kernel = NewKernel(null, NewVendor(), NewVendorWEu(), NewVendorZ());
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Domestic, kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorV))!.VatTreatment);
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorW))!.VatTreatment);
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.NonEu, kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorZ))!.VatTreatment);

        var refused = WithPack().When(NewVendorWEu(vatNumber: null)).ThenRefused(PurchaseErrors.VendorVatNumberRequired, "vatNumber");
        Assert.NotNull(Error(refused, PurchaseErrors.VendorVatNumberRequired).Suggestion);
    }

    [Fact]
    public void T7_vendor_update_keeps_a_treatment_left_out_and_refuses_clearing_an_eu_vendors_vat_number()
    {
        var kernel = NewKernel(null, NewVendorWEu());

        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorW, "Cloudware Limited"));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.Eu, kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorW))!.VatTreatment);

        var cleared = kernel.Execute(TestContexts.Default, CommandPlan.Of(new UpdateVendor(Id(), VendorW, VatNumber: Optional.Clear<string?>())));
        Assert.False(cleared.Committed);
        Assert.Contains(cleared.Errors, e => e.Code == PurchaseErrors.VendorVatNumberRequired && e.Field == "vatNumber");

        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorW, VatTreatment: PartyVatTreatment.NonEu));
        Assert.Equal<PartyVatTreatment?>(PartyVatTreatment.NonEu, kernel.State<VendorState>(PurchaseStreams.Vendor(Company, VendorW))!.VatTreatment);
    }

    // --- T19 / T20 domestic -------------------------------------------------------------------------------------

    [Fact]
    public void T19_P21_with_product_group_goods_and_no_categories_posts_exactly_P21()
    {
        // [SCENARIO] T19: GOODS defaults to STANDARD; V is domestic. The expense accounts stay those named on the lines.
        var invoice = InvoiceOf(VendorV, "A-1001", Nov3, Nov5,
            Defaulted(2m, 150.00m, EstonianAccounts.Purchases, EstonianPostingGroups.Goods, "Paper"),
            Defaulted(1m, 40.00m, OtherExpenses, EstonianPostingGroups.Goods, "Courier"));

        var result = WithVendor()
            .When(invoice)
            .ThenLines((EstonianAccounts.Payables, -421.60m), (EstonianAccounts.Purchases, 300.00m), (OtherExpenses, 40.00m), (EstonianAccounts.VatDeductible, 81.60m))
            .ThenLedgerBalances();

        var expectedDefault = new TaxCategoryDefault(EstonianPostingGroups.Goods, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic);
        Assert.Equal(
            new[]
            {
                (EstonianAccounts.Purchases, EstonianTaxCategories.Standard, (string?)EstonianPostingGroups.Goods, (TaxCategoryDefault?)expectedDefault),
                (OtherExpenses, EstonianTaxCategories.Standard, (string?)EstonianPostingGroups.Goods, (TaxCategoryDefault?)expectedDefault),
            },
            Posted(result.Executed).Lines.Select(l => (l.Account, l.TaxCategory, l.ProductGroup, l.TaxDefault)).ToArray());
        Assert.Equal(Json(Posted(result.Executed)), Json(Posted(result.Simulated)));
        Assert.All(Assert.IsType<PostPurchaseInvoice>(Assert.Single(result.Executed.Steps).Command).Lines, l => Assert.Null(l.TaxCategory));
    }

    [Fact]
    public void T19_a_named_category_with_a_product_group_is_set_on_the_line_and_keeps_the_group()
    {
        var line = new PurchaseLine("Paper", 1m, 100.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Reduced9, ProductGroup: EstonianPostingGroups.Goods);

        var posted = Assert.Single(Posted(WithVendor().When(Invoice(line)).Executed).Lines);

        Assert.Equal((EstonianTaxCategories.Reduced9, (string?)EstonianPostingGroups.Goods, (TaxCategoryDefault?)null), (posted.TaxCategory, posted.ProductGroup, posted.TaxDefault));
    }

    [Fact]
    public void T20_a_line_with_neither_category_nor_group_and_a_line_with_an_unknown_group_are_refused()
    {
        WithVendor()
            .When(Invoice(new PurchaseLine("Paper", 1m, 100.00m, EstonianAccounts.Purchases)))
            .ThenRefused(FinanceErrors.TaxCategoryRequired, "lines[0].taxCategory");
        WithVendor()
            .When(Invoice(new PurchaseLine("Paper", 1m, 100.00m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard, ProductGroup: "NOPE")))
            .ThenRefused(FinanceErrors.PostingGroupNotFound, "lines[0].productGroup");
    }

    // --- T21 EU vendor ------------------------------------------------------------------------------------------

    [Fact]
    public void T21_services_from_an_eu_vendor_default_to_reverse_charge_as_in_P27()
    {
        var result = WithPack()
            .GivenExecuted(NewVendorWEu())
            .When(InvoiceOf(VendorW, "IE-77", Nov2, Nov5, Defaulted(1m, 200.00m, OtherExpenses, EstonianPostingGroups.Services, "Hosting")))
            .ThenLines((EstonianAccounts.Payables, -200.00m), (OtherExpenses, 200.00m), (EstonianAccounts.VatDeductible, 48.00m), (EstonianAccounts.ReverseChargeVatPayable, -48.00m))
            .ThenLedgerBalances();

        var line = Assert.Single(Posted(result.Executed).Lines);
        Assert.Equal(EstonianTaxCategories.ReverseChargePurchase, line.TaxCategory);
        Assert.Equal(new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.Eu), line.TaxDefault);
    }

    [Fact]
    public void T21_goods_from_an_eu_vendor_default_to_the_intra_eu_acquisition_with_its_tax_point_as_in_P28()
    {
        var invoice = new PostPurchaseInvoice(Id(), VendorW, "IE-78", new DateOnly(2026, 11, 20), new DateOnly(2026, 11, 21),
            [Defaulted(1m, 1000.00m, EstonianAccounts.Purchases, EstonianPostingGroups.Goods, "Servers")], SupplyDate: new DateOnly(2026, 10, 20));

        var result = WithPack()
            .GivenExecuted(NewVendorWEu())
            .When(invoice)
            .ThenLines((EstonianAccounts.Payables, -1000.00m), (EstonianAccounts.Purchases, 1000.00m), (EstonianAccounts.VatDeductible, 240.00m), (EstonianAccounts.ReverseChargeVatPayable, -240.00m));

        var posted = Posted(result.Executed);
        Assert.Equal(EstonianTaxCategories.ReverseChargeEuGoods, Assert.Single(posted.Lines).TaxCategory);
        Assert.Equal(new DateOnly(2026, 11, 15), posted.VatDate);
    }

    // --- T22 non-EU vendor --------------------------------------------------------------------------------------

    [Fact]
    public void T22_services_from_outside_the_eu_are_reverse_charged_and_goods_must_name_their_category()
    {
        var services = WithPack()
            .GivenExecuted(NewVendorZ())
            .When(InvoiceOf(VendorZ, "G-1", Nov2, Nov5, Defaulted(1m, 200.00m, OtherExpenses, EstonianPostingGroups.Services)))
            .ThenLines((EstonianAccounts.Payables, -200.00m), (OtherExpenses, 200.00m), (EstonianAccounts.VatDeductible, 48.00m), (EstonianAccounts.ReverseChargeVatPayable, -48.00m));
        Assert.Equal(EstonianTaxCategories.ReverseChargePurchase, Assert.Single(Posted(services.Executed).Lines).TaxCategory);

        // Open question 2: import VAT is on the customs declaration; no default is guessed.
        WithPack()
            .GivenExecuted(NewVendorZ())
            .When(InvoiceOf(VendorZ, "G-2", Nov2, Nov5, Defaulted(1m, 200.00m, EstonianAccounts.Purchases, EstonianPostingGroups.Goods)))
            .ThenRefused(FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory");
    }

    // --- T44 exempt services bought abroad (decision 13 as amended 1 Dec, #194 item 84) -----------------------------

    /// <summary>The company's own product group for exempt financial services (KMS §16), defaulting to EXEMPT.</summary>
    private const string Finance = "FINANCE";

    /// <summary>The pack's "Finantskulud" (financial expenses).</summary>
    private const string FinancialExpenses = "4500";

    private static Command[] ExemptSetup()
    {
        // The pack's own mappings, each with the purchase row EXEMPT -> EXEMPT added (open question 15: the pack does not
        // ship it; a company that buys exempt services abroad sets it).
        var pack = NewKernel(null);
        Command WithExemptRow(PartyVatTreatment treatment) => new SetTaxTreatmentMapping(Id(), treatment,
        [
            .. pack.State<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(Company, treatment))!.Rows,
            new TaxTreatmentMappingRow(TaxDirection.Purchase, EstonianTaxCategories.Exempt, EstonianTaxCategories.Exempt),
        ]);

        return
        [
            new CreateProductPostingGroup(Id(), Finance, "Finantsteenused", EstonianTaxCategories.Exempt),
            WithExemptRow(PartyVatTreatment.Eu),
            WithExemptRow(PartyVatTreatment.NonEu),
        ];
    }

    private static void AssertExemptAndUntaxed(PostedPurchaseLine line, PartyVatTreatment treatment)
    {
        Assert.Equal(
            (EstonianTaxCategories.Exempt, 0m, 0m, 0m, (string?)Finance, (TaxCategoryDefault?)new TaxCategoryDefault(Finance, EstonianTaxCategories.Exempt, treatment)),
            (line.TaxCategory, line.TaxRate, line.ChargedTax, line.SelfAssessedTax, line.ProductGroup, line.TaxDefault));
    }

    [Fact]
    public void T44_an_exempt_fee_from_an_eu_vendor_defaults_to_exempt_and_only_the_hosting_beside_it_is_reverse_charged()
    {
        // [SCENARIO] T44 (#194 item 84): card processing fees (exempt financial services) from an EU vendor stay exempt,
        // nothing is self-assessed on them; the SERVICES line on the same invoice still maps to RC-PURCHASE.
        var result = WithPack()
            .GivenExecuted(NewVendorWEu())
            .GivenExecuted(ExemptSetup())
            .When(InvoiceOf(VendorW, "IE-90", Nov2, Nov5,
                Defaulted(1m, 25.00m, FinancialExpenses, Finance, "Card processing fees"),
                Defaulted(1m, 200.00m, OtherExpenses, EstonianPostingGroups.Services, "Hosting")))
            .ThenLines(
                (EstonianAccounts.Payables, -225.00m),
                (FinancialExpenses, 25.00m),
                (OtherExpenses, 200.00m),
                (EstonianAccounts.VatDeductible, 48.00m),
                (EstonianAccounts.ReverseChargeVatPayable, -48.00m))
            .ThenLedgerBalances();

        var posted = Posted(result.Executed);
        AssertExemptAndUntaxed(posted.Lines[0], PartyVatTreatment.Eu);
        Assert.Equal(EstonianTaxCategories.ReverseChargePurchase, posted.Lines[1].TaxCategory);
        Assert.Equal((0m, 225.00m), (posted.Tax, posted.Total));
        Assert.All(posted.TaxLines.Where(t => t.Category == EstonianTaxCategories.Exempt), t =>
            Assert.Equal((0m, (string?)null, (string?)null), (t.Amount, t.DeductibleAccount, t.ReverseChargeAccount)));
        Assert.Equal(Json(posted), Json(Posted(result.Simulated)));
        Assert.All(Assert.IsType<PostPurchaseInvoice>(Assert.Single(result.Executed.Steps).Command).Lines, l => Assert.Null(l.TaxCategory));
    }

    [Fact]
    public void T44_an_exempt_insurance_premium_from_a_non_eu_vendor_defaults_to_exempt_and_books_as_a_domestic_exempt_purchase()
    {
        // [SCENARIO] T44 (#194 item 84): insurance from outside the EU stays exempt: the expense and the payable only, no
        // deductible and no reverse-charge line, exactly the lines a domestic vendor's EXEMPT invoice books.
        var result = WithPack()
            .GivenExecuted(NewVendorZ())
            .GivenExecuted(ExemptSetup())
            .When(InvoiceOf(VendorZ, "G-90", Nov2, Nov5, Defaulted(1m, 120.00m, FinancialExpenses, Finance, "Insurance premium")))
            .ThenLines((EstonianAccounts.Payables, -120.00m), (FinancialExpenses, 120.00m))
            .ThenLedgerBalances();

        var posted = Posted(result.Executed);
        AssertExemptAndUntaxed(Assert.Single(posted.Lines), PartyVatTreatment.NonEu);
        Assert.Equal((0m, 120.00m, 120.00m), (posted.Tax, posted.Total, posted.TotalAccounting));
        Assert.DoesNotContain(posted.TaxLines, t => t.Amount != 0m || t.DeductibleAccount is not null || t.ReverseChargeAccount is not null);
        Assert.Equal(Json(posted), Json(Posted(result.Simulated)));

        var domestic = WithVendor()
            .When(Invoice(new PurchaseLine("Insurance premium", 1m, 120.00m, FinancialExpenses, EstonianTaxCategories.Exempt)))
            .ThenLedgerBalances();
        Assert.Equal(
            AccountsAndAmounts(Assert.Single(domestic.Executed.JournalEntries)),
            AccountsAndAmounts(Assert.Single(result.Executed.JournalEntries)));
    }

    [Fact]
    public void T44_without_the_exempt_row_a_defaulted_exempt_line_from_abroad_is_still_refused()
    {
        // [SCENARIO] T44/decision 6: allowing the row does not make one up; the pack's mappings have none (open question 15).
        WithPack()
            .GivenExecuted(NewVendorZ(), new CreateProductPostingGroup(Id(), Finance, "Finantsteenused", EstonianTaxCategories.Exempt))
            .When(InvoiceOf(VendorZ, "G-91", Nov2, Nov5, Defaulted(1m, 120.00m, FinancialExpenses, Finance)))
            .ThenRefused(FinanceErrors.TaxNoTreatmentMapping, "lines[0].taxCategory");
    }

    // --- T23 credit memos ---------------------------------------------------------------------------------------

    [Fact]
    public void T23_a_credit_memo_copies_the_invoices_lines_after_the_vendor_became_domestic()
    {
        var kernel = NewKernel(null, NewVendorWEu());
        var pi1 = Posted(Run(kernel, TestContexts.Default, InvoiceOf(VendorW, "IE-77", Nov2, Nov5, Defaulted(1m, 200.00m, OtherExpenses, EstonianPostingGroups.Services))));
        Run(kernel, TestContexts.Default, new UpdateVendor(Id(), VendorW, VatTreatment: PartyVatTreatment.Domestic));

        var memo = Assert.Single(Run(kernel, TestContexts.Default, CreditMemo("PI-1", new DateOnly(2026, 11, 20))).Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>());

        Assert.Equal(Json(pi1.Lines), Json(memo.Lines));
        Assert.Equal(
            AccountsAndAmounts(Entry(kernel, "PI-1").Entry).Select(l => (l.Account, -l.Amount)).ToArray(),
            AccountsAndAmounts(Entry(kernel, "PC-1").Entry));
    }

    // --- T17 old events -----------------------------------------------------------------------------------------

    [Fact]
    public void T17_a_vendor_state_stored_before_treatments_existed_reads_without_a_treatment()
    {
        // [SCENARIO] T17/T35 (amended 30 Nov, #194 item 59.1): no silent 'domestic'.
        const string old = """{"vendorId":"00000000-0000-4000-8000-00000000f0f1","name":"Kontoritarbed OÜ","postingGroup":"DOMESTIC","paymentTermsDays":14,"registrationNumber":"10000002","vatNumber":"EE100000002","address":"Pärnu mnt 10, Tallinn","bankAccounts":[],"pendingBankAccounts":null,"version":1}""";

        Assert.Null(Boxed(JsonSerializer.Deserialize<VendorState>(old, KernelJson.Options)!.VatTreatment));
    }

    // --- Invariant ----------------------------------------------------------------------------------------------

    [Fact]
    public void Invariant_purchase_lines_get_their_own_or_the_mapped_default_and_simulate_equals_commit()
    {
        // [INVARIANT] Random treatment changes of W and invoices with lines of either group, with or without a category;
        // KernelProperties checks simulate = execute, balance and replay; the invariant checks every defaulted line
        // against the pack's purchase mapping.
        static string? Map(PartyVatTreatment t, string category, string group) => (t, category, group) switch
        {
            (PartyVatTreatment.Domestic, _, _) => category,
            (PartyVatTreatment.Eu, EstonianTaxCategories.Standard, EstonianPostingGroups.Services) => EstonianTaxCategories.ReverseChargePurchase,
            (PartyVatTreatment.Eu, EstonianTaxCategories.Standard, EstonianPostingGroups.Goods) => EstonianTaxCategories.ReverseChargeEuGoods,
            (PartyVatTreatment.NonEu, EstonianTaxCategories.Standard, EstonianPostingGroups.Services) => EstonianTaxCategories.ReverseChargePurchase,
            _ => null,
        };

        var treatment = Gen.Select(Gen.Guid, Gen.OneOf(PartyVatTreatment.Domestic, PartyVatTreatment.Eu, PartyVatTreatment.NonEu), (id, t) =>
            (Command)new UpdateVendor(id, VendorW, VatTreatment: t));
        var line = Gen.Select(Gen.OneOf(EstonianPostingGroups.Services, EstonianPostingGroups.Goods), Gen.OneOf<string?>(null, null, EstonianTaxCategories.Standard), Gen.Int[1, 3],
            (group, category, qty) => new PurchaseLine("Item", qty, 100.00m, OtherExpenses, category, ProductGroup: group));
        var invoice = Gen.Select(Gen.Guid, Gen.Int[1, 9999], line.Array[1, 3], (id, no, lines) =>
            (Command)new PostPurchaseInvoice(id, VendorW, FormattableString.Invariant($"W-{no}"), Nov3, Nov5, lines));

        KernelProperties.Check(
            () => NewKernel(null, NewVendorWEu()),
            Gen.OneOf(treatment, invoice, invoice),
            kernel =>
            {
                foreach (var posted in kernel.Log.Select(e => e.Event).OfType<PurchaseInvoicePosted>().SelectMany(i => i.Lines))
                {
                    if (posted.TaxDefault is { } d)
                    {
                        Assert.Equal(posted.ProductGroup, d.ProductGroup);
                        Assert.Equal(Map(d.Treatment, d.DefaultCategory, d.ProductGroup), posted.TaxCategory);
                    }
                }
            },
            iterations: 30,
            maxLength: 8);
    }
}
