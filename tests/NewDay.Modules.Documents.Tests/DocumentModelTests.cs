using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// Spec D10–D13c: the document model is built from the posted event (with its party snapshot), the company, its
/// profile, the payment reference of the document's open item and the tax categories — never from the customer's
/// current record.
/// </summary>
public sealed class DocumentModelTests
{
    /// <summary>The state the builder takes, read from a kernel the way the worker reads it.</summary>
    private static (CompanyState Company, CompanyDocumentProfile? Profile, Dictionary<string, TaxCategoryState> Taxes) StateOf(InMemoryKernel kernel, params string[] categories)
    {
        var company = kernel.State<CompanyState>(FinanceStreams.Company(Company))!;
        var profile = (CompanyDocumentProfile?)LegacyProfile(); // #282: the snapshot-less overload prints a legacy profile
        var taxes = categories.ToDictionary(c => c, c => kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, c))!, StringComparer.Ordinal);
        return (company, profile, taxes);
    }

    private static SalesInvoicePosted Posted(InMemoryKernel kernel, string number) =>
        kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, number))!.Invoice;

    private static SalesCreditMemoPosted PostedMemo(InMemoryKernel kernel, string number) =>
        kernel.State<SalesCreditMemoState>(SalesStreams.CreditMemo(Company, number))!.CreditMemo;

    private static SalesInvoiceDocument InvoiceModel(InMemoryKernel kernel, string number, params string[] categories)
    {
        var (company, profile, taxes) = StateOf(kernel, categories.Length == 0 ? [EstonianTaxCategories.Standard] : categories);
        return SalesDocumentModels.Invoice(Posted(kernel, number), company, profile, PaymentReferenceOf(kernel, number), taxes);
    }

    // --- D10 --------------------------------------------------------------------------------------

    [Fact]
    public void D10_the_V1_invoice_model_has_every_value_from_the_posting_its_snapshot_the_company_the_profile_and_the_reference()
    {
        var kernel = NewKernel(null, V1Invoice());

        var model = InvoiceModel(kernel, "SI-1");

        Assert.Equal(Json(V1Model()), Json(model));
        Assert.Equal(DocumentTypes.SalesInvoice, model.Type);
    }

    [Fact]
    public void D10_without_a_profile_the_seller_has_name_and_registry_code_only()
    {
        var kernel = NewKernel(null, V1Invoice());
        var (company, _, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);

        var model = SalesDocumentModels.Invoice(Posted(kernel, "SI-1"), company, null, null, taxes);

        Assert.Equal(new DocumentCompany(CompanyName, CompanyRegNo, null, null, null, null, null, []), model.Company with { BankAccounts = [] });
        Assert.Empty(model.Company.BankAccounts);
        Assert.Null(model.PaymentReference);
    }

    [Fact]
    public void D10a_the_buyer_is_the_posted_snapshot_even_after_the_customer_moved()
    {
        // The worker may run after C moved (party-snapshot spec S3): the model must still print version 1.
        var kernel = NewKernel(null, V1Invoice(), CustomerMoves());
        Assert.Equal("Acme Group OÜ", kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerC))!.Name);

        var model = InvoiceModel(kernel, "SI-1");

        Assert.Equal(new DocumentParty(CustomerC, CustomerName, CustomerRegNo, CustomerVatNo, CustomerAddress, 1), model.Customer);
    }

    [Fact]
    public void D10a_an_invoice_after_the_move_carries_the_new_version()
    {
        var kernel = NewKernel(null, V1Invoice(), CustomerMoves(), V1Invoice());

        var model = InvoiceModel(kernel, "SI-2");

        Assert.Equal(new DocumentParty(CustomerC, "Acme Group OÜ", CustomerRegNo, "EE199999999", "Narva mnt 5, Tartu", 2), model.Customer);
    }

    [Fact]
    public void D10b_an_invoice_posted_before_snapshots_has_the_posted_name_and_nothing_else_never_the_current_record()
    {
        var kernel = NewKernel(null, V1Invoice(), CustomerMoves());
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);
        var old = Posted(kernel, "SI-1") with { Customer = null };

        var model = SalesDocumentModels.Invoice(old, company, profile, Si1PaymentReference, taxes);

        Assert.Equal(new DocumentParty(CustomerC, CustomerName, null, null, null, null), model.Customer);
    }

    [Fact]
    public void D10c_a_customer_without_optional_data_has_nulls_never_empty_text()
    {
        var kernel = NewKernel(null, new CreateCustomer(Id(), CustomerD, "Beta AS", EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic), new PostSalesInvoice(Id(), CustomerD, Nov5, [Line(1m, 10m)]));

        var model = InvoiceModel(kernel, "SI-1");

        Assert.Equal(new DocumentParty(CustomerD, "Beta AS", null, null, null, 1), model.Customer);
    }

    // --- D11 --------------------------------------------------------------------------------------

    [Fact]
    public void D11_a_foreign_currency_invoice_keeps_document_amounts_and_carries_vat_and_total_in_the_base_currency()
    {
        var kernel = NewKernel(
            null,
            new CreateCurrency(Id(), "USD", "US dollar", 2),
            new SetExchangeRate(Id(), "USD", new DateOnly(2026, 1, 1), 0.92m),
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 100.00m)], Currency: "USD"));

        var model = InvoiceModel(kernel, "SI-1");

        Assert.Equal(("USD", "EUR", 0.92m), (model.Currency, model.BaseCurrency, model.ExchangeRate));
        Assert.Equal(new DocumentTotals(100.00m, 24.00m, 124.00m, 22.08m, 114.08m), model.Totals);
        var tax = Assert.Single(model.TaxLines);
        Assert.Equal((100.00m, 24.00m, 22.08m), (tax.Base, tax.Amount, tax.AmountBaseCurrency));
    }

    // --- D12 --------------------------------------------------------------------------------------

    [Fact]
    public void D12_the_credit_memo_model_names_the_credited_invoice_with_negative_amounts_and_the_invoices_snapshot()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);

        var model = SalesDocumentModels.CreditMemo(PostedMemo(kernel, "SC-1"), Posted(kernel, "SI-1"), company, profile, taxes);

        Assert.Equal(Json(V1CreditMemoModel()), Json(model));
        Assert.Equal(DocumentTypes.SalesCreditMemo, model.Type);
    }

    [Fact]
    public void D12_a_credit_memo_after_the_customer_moved_still_prints_the_invoices_snapshot()
    {
        var kernel = NewKernel(null, V1Invoice(), CustomerMoves(), CreditMemo("SI-1", Nov6));
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);

        var model = SalesDocumentModels.CreditMemo(PostedMemo(kernel, "SC-1"), Posted(kernel, "SI-1"), company, profile, taxes);

        Assert.Equal(new DocumentParty(CustomerC, CustomerName, CustomerRegNo, CustomerVatNo, CustomerAddress, 1), model.Customer);
    }

    [Fact]
    public void D12_a_credit_memo_of_an_old_invoice_has_no_snapshot_either()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);
        var memo = PostedMemo(kernel, "SC-1") with { Customer = null };

        var model = SalesDocumentModels.CreditMemo(memo, Posted(kernel, "SI-1") with { Customer = null }, company, profile, taxes);

        Assert.Equal(new DocumentParty(CustomerC, CustomerName, null, null, null, null), model.Customer);
    }

    [Fact]
    public void D12_without_the_credited_invoice_its_date_is_null()
    {
        var kernel = NewKernel(null, V1Invoice(), CreditMemo("SI-1", Nov6));
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);

        var model = SalesDocumentModels.CreditMemo(PostedMemo(kernel, "SC-1"), null, company, profile, taxes);

        Assert.Equal("SI-1", model.CreditedInvoiceNumber);
        Assert.Null(model.CreditedInvoiceDate);
    }

    [Fact]
    public void D12_every_amount_of_a_credit_memo_is_the_negated_posted_amount_and_unit_prices_stay_positive()
    {
        var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(2.5m, 19.99m, "A"), Line(1m, 0.01m, "B")]), CreditMemo("SI-1", Nov6));
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);
        var posted = PostedMemo(kernel, "SC-1");

        var model = SalesDocumentModels.CreditMemo(posted, Posted(kernel, "SI-1"), company, profile, taxes);

        Assert.Equal((-posted.Net, -posted.Tax, -posted.Total, -posted.TotalAccounting), (model.Totals.Net, model.Totals.Tax, model.Totals.Total, model.Totals.TotalBaseCurrency));
        Assert.Equal(posted.Lines.Select(l => -l.Amount), model.Lines.Select(l => l.Amount));
        Assert.Equal(posted.Lines.Select(l => -l.Quantity), model.Lines.Select(l => l.Quantity));
        Assert.Equal(posted.Lines.Select(l => l.UnitPrice), model.Lines.Select(l => l.UnitPrice));
        Assert.All(model.Lines, l => Assert.True(l.UnitPrice > 0 && l.TaxRate > 0));
        Assert.Equal(model.Totals.Tax, model.TaxLines.Sum(t => t.Amount));
    }

    // --- D13 --------------------------------------------------------------------------------------

    [Fact]
    public void D13_tax_category_notes_are_carried_on_their_tax_line_and_listed_once_in_line_order()
    {
        // EU-SERVICES is reverse charged with the note "pöördmaksustamine" (Estonian pack data, not core text).
        var kernel = NewKernel(
            null,
            new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 10m, "A", EstonianTaxCategories.EuServices), Line(1m, 20m, "B"), Line(1m, 30m, "C", EstonianTaxCategories.EuServices)]));

        var model = InvoiceModel(kernel, "SI-1", EstonianTaxCategories.Standard, EstonianTaxCategories.EuServices);

        Assert.Equal(["pöördmaksustamine"], model.Notes);
        var reverse = Assert.Single(model.TaxLines, t => t.Category == EstonianTaxCategories.EuServices);
        Assert.Equal(("pöördmaksustamine", TaxTreatment.ReverseCharge, 40.00m, 0m), (reverse.Note, reverse.Treatment, reverse.Base, reverse.Amount));
        Assert.Null(Assert.Single(model.TaxLines, t => t.Category == EstonianTaxCategories.Standard).Note);
    }

    [Fact]
    public void D13_a_category_missing_from_the_lookup_shows_its_code_as_its_name_and_no_note()
    {
        var kernel = NewKernel(null, V1Invoice());
        var (company, profile, _) = StateOf(kernel);

        var model = SalesDocumentModels.Invoice(Posted(kernel, "SI-1"), company, profile, null, new Dictionary<string, TaxCategoryState>());

        var tax = Assert.Single(model.TaxLines);
        Assert.Equal((EstonianTaxCategories.Standard, (string?)null), (tax.CategoryName, tax.Note));
    }

    [Fact]
    public void D13a_a_vat_date_other_than_the_document_date_is_the_supply_date()
    {
        var kernel = NewKernel(null, new PostSalesInvoice(Id(), CustomerC, Nov5, [Line(1m, 10m)], DocumentDate: Nov5, SupplyDate: new DateOnly(2026, 11, 2)));
        var posted = Posted(kernel, "SI-1");

        var model = InvoiceModel(kernel, "SI-1");

        Assert.NotEqual(posted.DocumentDate, posted.VatDate);
        Assert.Equal(posted.VatDate, model.SupplyDate);
        Assert.Equal(new DateOnly(2026, 11, 2), model.SupplyDate);
    }

    // --- D13b payment reference -------------------------------------------------------------------

    [Fact]
    public void D13b_the_payment_reference_is_the_one_issued_on_the_open_item()
    {
        // Estonian pack: EE-731 (payments Y61): SI-1 → 13, SI-2 → 26.
        var kernel = NewKernel(null, V1Invoice(), V1Invoice());

        Assert.Equal(Si1PaymentReference, InvoiceModel(kernel, "SI-1").PaymentReference);
        Assert.Equal("26", InvoiceModel(kernel, "SI-2").PaymentReference);
    }

    [Fact]
    public void D13b_the_builder_takes_the_reference_it_is_given_and_never_makes_one_up()
    {
        var kernel = NewKernel(null, V1Invoice());
        var (company, profile, taxes) = StateOf(kernel, EstonianTaxCategories.Standard);

        Assert.Null(SalesDocumentModels.Invoice(Posted(kernel, "SI-1"), company, profile, null, taxes).PaymentReference);
        Assert.Equal("RF82SI1", SalesDocumentModels.Invoice(Posted(kernel, "SI-1"), company, profile, "RF82SI1", taxes).PaymentReference);
    }
}
