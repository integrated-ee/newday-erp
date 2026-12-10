using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Crm.Tests.CrmTestData;

namespace NewDay.Modules.Crm.Tests;

/// <summary>
/// Spec <c>docs/specs/vat-from-item.md</c> T24–T25: quote lines default their tax category like invoice lines (the
/// product group's default, switched by the customer's VAT treatment), and an invoice from a quote re-defaults the lines
/// the quote defaulted while keeping the categories the quote was given.
/// </summary>
public sealed class QuoteVatFromItemTests
{
    private static readonly Guid CustomerN = new("00000000-0000-4000-8000-00000000c0e1");

    private static CreateCustomer NewCustomerN() =>
        new(Id(), CustomerN, "Nordic Design AB", EstonianPostingGroups.EuropeanUnion, 14, null, "SE556677889901", "Strandvägen 1, Stockholm", PartyVatTreatment.Eu);

    private static SalesLine Defaulted(decimal quantity, decimal unitPrice, string description) =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, TaxCategory: null);

    private static SalesLine[] R27Defaulted() => [Defaulted(3m, 100.00m, "Consulting"), Defaulted(1m, 50.00m, "Travel")];

    private static SalesQuoteCreated Created(ScenarioResult result) => Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<SalesQuoteCreated>());

    [Fact]
    public void T24_a_quote_to_a_domestic_customer_defaults_its_lines_to_standard_and_totals_434()
    {
        var result = WithCustomer().When(NewQuote(lines: R27Defaulted()));

        var quote = Created(result);
        Assert.Equal((350.00m, 84.00m, 434.00m), (quote.Net, quote.Tax, quote.Total));
        var expected = new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic);
        Assert.All(quote.Lines, l => Assert.Equal((EstonianTaxCategories.Standard, 24m, (TaxCategoryDefault?)expected), (l.TaxCategory, l.TaxRate, l.TaxDefault)));
        Assert.Equal(KernelJson.Canonical(quote), KernelJson.Canonical(Assert.Single(result.Simulated.Events.Select(e => e.Event).OfType<SalesQuoteCreated>())));
    }

    [Fact]
    public void T24_a_quote_to_an_eu_customer_maps_services_to_eu_services_without_vat()
    {
        var quote = Created(WithCustomer().GivenExecuted(NewCustomerN()).When(NewQuote(lines: R27Defaulted(), customerId: CustomerN)));

        Assert.Equal((350.00m, 0.00m, 350.00m), (quote.Net, quote.Tax, quote.Total));
        Assert.All(quote.Lines, l => Assert.Equal(EstonianTaxCategories.EuServices, l.TaxCategory));
    }

    [Fact]
    public void T25_an_invoice_from_a_quote_re_defaults_the_quotes_defaulted_lines_and_keeps_its_named_ones()
    {
        // [SCENARIO] T25: the defaulter copies the quote's lines as they were given; the invoice resolves the defaulted
        // one itself, so its source is recorded (and the audit shows no category the caller did not give).
        SalesLine[] lines = [Defaulted(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Books", EstonianTaxCategories.Reduced9)];
        var result = WithCustomer()
            .GivenExecuted(NewQuote(lines: lines), Issue(), Accept(Day("2026-11-05")))
            .When(InvoiceFromQuote())
            .ThenLedgerBalances();

        var decided = Assert.IsType<PostSalesInvoice>(Assert.Single(result.Executed.Steps).Command);
        Assert.Equal(new string?[] { null, EstonianTaxCategories.Reduced9 }, decided.Lines.Select(l => l.TaxCategory).ToArray());

        var invoice = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
        Assert.Equal(
            new[]
            {
                (EstonianTaxCategories.Standard, (TaxCategoryDefault?)new TaxCategoryDefault(EstonianPostingGroups.Services, EstonianTaxCategories.Standard, PartyVatTreatment.Domestic)),
                (EstonianTaxCategories.Reduced9, (TaxCategoryDefault?)null),
            },
            invoice.Lines.Select(l => (l.TaxCategory, l.TaxDefault)).ToArray());
        Assert.Equal((72.00m + 4.50m), invoice.Tax);
    }
}
