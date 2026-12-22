using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using static NewDay.Modules.Sales.Tests.BuyerAddressKit;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> increment A (#503), what a posting records of the buyer's address:
/// the parts, and the line the document prints, composed once and kept (decision 5), or no line when the address text
/// alone is printed (decision 6). The rendering of the same scenarios is in NewDay.Modules.Documents.Tests.
/// </summary>
public sealed class BuyerAddressSnapshotTests
{
    private static readonly StreamId Si1 = SalesStreams.Invoice(Company, "SI-1");

    private static PartySnapshot? SnapshotOf(InMemoryKernel kernel, string invoiceNo) =>
        kernel.State<SalesInvoiceState>(SalesStreams.Invoice(Company, invoiceNo))!.Invoice.Customer;

    [Theory]
    [InlineData("BA6", "Näite tee 1", null, "10111", "Näidise küla, Näidise vald", "Harju maakond", Home, CFullLine)]
    [InlineData("BA8", "Näite tee 1", "Korpus B", "10111", "Näidise küla, Näidise vald", "Harju maakond", Home, CFullStreet2Line)]
    [InlineData("BA9", "Tartu mnt 1", null, null, "Tallinn", null, null, "Tartu mnt 1, Tallinn")]
    [InlineData("BA10", null, null, "10111", "Tallinn", null, null, "10111 Tallinn")]
    [InlineData("BA11", "Mannerheimintie 1", null, "00100", "Helsinki", null, Abroad, "Mannerheimintie 1, 00100 Helsinki, FI")]
    [InlineData("BA12 without a country", "Harju maakond, 10111, Näidise küla, Näite tee 1", null, null, null, null, null, null)]
    [InlineData("BA12 with a country", "Harju maakond, 10111, Näidise küla, Näite tee 1", null, null, null, null, Abroad, null)]
    [InlineData("BA13", null, null, null, null, null, null, null)]
    [InlineData("BA14", "Tartu mnt 1, Tallinn", null, null, "tallinn", null, null, null)]
    [InlineData("BA14a", "Tartu mnt 1", null, null, "Tartu", null, null, "Tartu mnt 1, Tartu")]
    [InlineData("BA14b", "Näite tee 1, 10111 Näidise küla, Näidise vald, Harju maakond", null, "10111", "Näidise küla, Näidise vald", "Harju maakond", null, null)]
    [InlineData("BA14c", "Harju maakond, 10111, Näidise küla, Näidise vald, Näite tee 1", null, "10111", "Näidise küla, Näidise vald", "Harju maakond", null, null)]
    [InlineData("BA14d", "Näite tee 1, Näidise küla", null, "10111", "Näidise küla, Näidise vald", "Harju maakond", null, "Näite tee 1, Näidise küla, 10111 Näidise küla, Näidise vald, Harju maakond")]
    [InlineData("BA14e", "Tartu mnt 1, Tallinn", "Korpus B", null, "Tallinn", null, null, "Tartu mnt 1, Tallinn, Korpus B, Tallinn")]
    [InlineData("BA14f", "Tartu mnt 1 Tallinn", null, null, "Tallinn", null, null, "Tartu mnt 1 Tallinn, Tallinn")]
    [InlineData("BA14g", "Mannerheimintie 1, 00100 Helsinki, Finland", null, "00100", "Helsinki", null, Abroad, null)]
    public void The_invoice_records_the_buyers_parts_and_the_line_to_print_and_its_simulation_shows_the_same(string scenario, string? address, string? street2, string? postalCode, string? city, string? region, string? country, string? printed)
    {
        // [SCENARIO] BA6, BA8–BA14g: the whole snapshot, so no value is lost, moved to another member or made up.
        var buyer = new BuyerParts(address, street2, postalCode, city, region, country);
        var kernel = Books(Create(buyer));
        var expected = Json(Snapshot(buyer, 1, printed));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(V1Invoice()));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.True(expected == Json(Posted<SalesInvoicePosted>(simulated).Customer), $"{scenario}, simulated: expected {expected}, got {Json(Posted<SalesInvoicePosted>(simulated).Customer)}");
        Assert.Null(kernel.State<SalesInvoiceState>(Si1));

        var executed = Ok(kernel, V1Invoice());

        Assert.True(expected == Json(Posted<SalesInvoicePosted>(executed).Customer), $"{scenario}: expected {expected}, got {Json(Posted<SalesInvoicePosted>(executed).Customer)}");
        Assert.Equal(expected, Json(SnapshotOf(kernel, "SI-1")));
    }

    [Fact]
    public void BA15_a_later_address_changes_neither_the_invoice_nor_its_credit_memo_and_the_next_invoice_has_the_new_line()
    {
        // [SCENARIO] BA15
        var kernel = Books(Create(CFull), V1Invoice());
        var si1 = Json(kernel.State<SalesInvoiceState>(Si1)!.Invoice);

        Ok(kernel, Move(Moved));
        var sc1 = Ok(kernel, CreditMemo("SI-1", Nov5));
        var si2 = Ok(kernel, V1Invoice());

        Assert.Equal(si1, Json(kernel.State<SalesInvoiceState>(Si1)!.Invoice));
        Assert.Equal(Snapshot(CFull, 1, CFullLine), SnapshotOf(kernel, "SI-1"));
        Assert.Equal(Snapshot(CFull, 1, CFullLine), Posted<SalesCreditMemoPosted>(sc1).Customer);
        Assert.Equal(Snapshot(Moved, 2, MovedLine), Posted<SalesInvoicePosted>(si2).Customer);
    }

    // --- BA16: posted before this change ----------------------------------------------------------------------------------

    /// <summary>
    /// SI-1 exactly as the event store holds an invoice posted before this change to a customer with a street and a city:
    /// the snapshot has no <c>street2</c>, <c>region</c> or <c>printedAddress</c>. Never edit: it is the old contract.
    /// </summary>
    private const string StoredOldInvoiceJson = """
        {"no":"SI-1","customerId":"00000000-0000-4000-8000-00000000c0c1","customerName":"Acme OÜ","reference":null,"postingDate":"2026-11-05","documentDate":"2026-11-05","vatDate":"2026-11-05","dueDate":"2026-11-19","currency":"EUR","exchangeRate":1,"net":350.00,"tax":84.00,"total":434.00,"totalAccounting":434.00,"receivablesAccount":"1200","lines":[{"lineNo":1,"description":"Consulting","quantity":3,"unitPrice":100.00,"amount":300.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":72.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0},"taxDefault":null,"shipment":null,"personText":null},{"lineNo":2,"description":"Travel","quantity":1,"unitPrice":50.00,"amount":50.00,"productGroup":"SERVICES","taxCategory":"STANDARD","taxRate":24,"taxAmount":12.00,"taxDate":"2026-11-05","salesAccount":"3000","dimensions":{"global1":null,"global2":null,"global3":null,"global4":null,"dimensionSetId":0},"taxDefault":null,"shipment":null,"personText":null}],"taxLines":[{"entryLine":2,"category":"STANDARD","treatment":"normal","rate":24,"rateValidFrom":"2025-07-01","taxDate":"2026-11-05","base":350.00,"amount":84.00,"baseAccounting":350.00,"amountAccounting":84.00,"account":"2410"}],"customer":{"name":"Acme OÜ","registrationNumber":"10000001","vatNumber":"EE100000001","address":"Tartu mnt 1","version":1,"postalCode":null,"city":"Tallinn","countryCode":null,"naturalPerson":null},"quoteId":null,"postingGroup":"DOMESTIC","paymentTermsDays":14,"custom":null,"issuedNo":null,"dueDateRule":null}
        """;

    private static readonly BuyerParts OldBuyer = new("Tartu mnt 1", City: "Tallinn");

    private static SalesInvoicePosted OldSi1()
    {
        var type = ModuleCatalog.Build(AllModules()).EventType("sales.invoice-posted")!;
        return Assert.IsType<SalesInvoicePosted>(JsonSerializer.Deserialize(StoredOldInvoiceJson, type, KernelJson.Options));
    }

    [Fact]
    public async Task BA16_an_invoice_stored_before_this_change_reads_with_no_second_line_region_or_printed_line_although_it_has_a_city()
    {
        // [SCENARIO] BA16, the read: nothing is filled in afterwards, not from its own city and not from the customer, who
        // has every part today. The record shows what the invoice holds.
        var read = OldSi1();
        Assert.Equal(Snapshot(OldBuyer, 1, null), read.Customer);
        var kernel = Books(Create(CFullStreet2));
        kernel.Seed(Si1, read);

        var view = await PartySnapshotTests.View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");

        Assert.Equal(Snapshot(OldBuyer, 1, null), SnapshotOf(kernel, "SI-1"));
        Assert.Equal(
            ("Tartu mnt 1", (string?)null, (string?)null, "Tallinn", (string?)null, (string?)null),
            (view.CustomerAddress, view.CustomerStreet2, view.CustomerPostalCode, view.CustomerCity, view.CustomerRegion, view.CustomerCountryCode));
    }

    [Fact]
    public void BA16_a_credit_memo_of_that_invoice_copies_its_snapshot_and_composes_no_line()
    {
        // [SCENARIO] BA15 with BA16: a credit memo carries its invoice's snapshot, so it prints the address the invoice
        // printed. The customer has every part today; none of it reaches the credit memo.
        var kernel = Books(Create(CFullStreet2));
        kernel.Seed(Si1, OldSi1());

        var sc1 = Ok(kernel, CreditMemo("SI-1", Nov5));

        Assert.Equal(Snapshot(OldBuyer, 1, null), Posted<SalesCreditMemoPosted>(sc1).Customer);
    }

    // --- BA17, BA21 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public void BA17_an_address_changed_earlier_in_the_same_plan_is_the_one_the_invoice_prints()
    {
        // [SCENARIO] BA17: the line is composed from the customer as read inside the plan.
        var kernel = Books(Create(CFull));

        var result = Ok(kernel, Move(Moved), V1Invoice());

        Assert.Equal(Snapshot(Moved, 2, MovedLine), Posted<SalesInvoicePosted>(result).Customer);
    }

    [Theory]
    [InlineData("Näite tee 1", CFullLine)]
    [InlineData("Harju maakond, 10111, Näidise küla, Näidise vald, Näite tee 1", null)]
    public void BA21_a_standalone_credit_memo_records_the_same_line_as_an_invoice(string address, string? printed)
    {
        // [SCENARIO] BA21, and the same rule for an address that is already complete (BA14c).
        var buyer = CFull with { Address = address };
        var kernel = Books(Create(buyer));

        var memo = Ok(kernel, new PostStandaloneSalesCreditMemo(Id(), CustomerC, Nov5, "2025-0142", [Line(1m, 100.00m)]));
        var invoice = Ok(kernel, V1Invoice());

        Assert.Null(Posted<SalesCreditMemoPosted>(memo).InvoiceNo); // guards the setup: no invoice to copy from
        Assert.Equal(Snapshot(buyer, 1, printed), Posted<SalesCreditMemoPosted>(memo).Customer);
        Assert.Equal(Posted<SalesInvoicePosted>(invoice).Customer, Posted<SalesCreditMemoPosted>(memo).Customer);
    }

    // --- BA31: the records ----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task BA31_the_records_of_the_customer_the_invoice_and_the_credit_memo_show_the_second_line_and_the_region()
    {
        // [SCENARIO] BA31 (values; the labels are in NewDay.Contracts.Tests, the screens in web). The documents show their
        // own snapshot, the customer its values of today.
        var kernel = Books(Create(CFullStreet2), V1Invoice(), Move(Moved), CreditMemo("SI-1", Nov5));

        var invoice = await PartySnapshotTests.View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");
        var memo = await PartySnapshotTests.View<SalesCreditMemoView>(kernel, SalesReadNames.CreditMemo, "SC-1");
        var customer = await PartySnapshotTests.View<CustomerView>(kernel, SalesReadNames.Customer, CustomerC.ToString("D"));

        Assert.Equal(CFullStreet2, new BuyerParts(invoice.CustomerAddress, invoice.CustomerStreet2, invoice.CustomerPostalCode, invoice.CustomerCity, invoice.CustomerRegion, invoice.CustomerCountryCode));
        Assert.Equal(CFullStreet2, new BuyerParts(memo.CustomerAddress, memo.CustomerStreet2, memo.CustomerPostalCode, memo.CustomerCity, memo.CustomerRegion, memo.CustomerCountryCode));
        Assert.Equal(Moved, new BuyerParts(customer.Address, customer.Street2, customer.PostalCode, customer.City, customer.Region, customer.CountryCode));
    }

    // --- BA32: explain ----------------------------------------------------------------------------------------------------------

    private static async Task<string?> ExplainedAddressAsync(InMemoryKernel kernel, string documentNo)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new DocumentTarget(documentNo)), Ct);
        var receivable = Assert.Single(explanation!.Entries).Lines[0];
        Assert.Equal(EstonianAccounts.Receivables, receivable.Line.Account);
        return Assert.Single(receivable.Facts, f => f.Code == PartySnapshotFacts.Address).Value;
    }

    [Fact]
    public async Task BA32_explaining_the_receivables_line_cites_the_address_the_document_prints()
    {
        // [SCENARIO] BA32: SI-1 to C of BA8, SI-2 to a customer with its address in one text; C has moved since.
        const string oneText = "Harju maakond, 10111, Näidise küla, Näite tee 1";
        var kernel = Books(Create(CFullStreet2), Create(new BuyerParts(oneText), CustomerD), V1Invoice(), V1Invoice() with { CustomerId = CustomerD }, Move(Moved));

        Assert.Equal(CFullStreet2Line, await ExplainedAddressAsync(kernel, "SI-1"));
        Assert.Equal(oneText, await ExplainedAddressAsync(kernel, "SI-2"));
    }
}
