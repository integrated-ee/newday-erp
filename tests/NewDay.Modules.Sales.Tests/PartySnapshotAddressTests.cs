using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P43–P45 (decision 6): the party snapshot of a posted sales invoice or credit
/// memo gains the customer's postal code, city and country, from the same recorded read as its other fields. Documents
/// posted before keep their snapshot (the new members read as null) and a credit memo still copies its invoice's.
/// </summary>
public sealed class PartySnapshotAddressTests
{
    private static readonly StreamId Si1 = SalesStreams.Invoice(Company, "SI-1");

    private static CreateCustomer CWithAddress() =>
        Customer(CustomerC, CustomerName, "10000001", "EE100000001", "Tartu mnt 1", postalCode: "10115", city: "Tallinn", countryCode: "EE", email: "arved@acme.ee", languageCode: "et");

    private static TEvent Posted<TEvent>(ExecutionResult result)
        where TEvent : Event =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<TEvent>());

    [Fact]
    public async Task P43_the_invoice_names_the_customers_postal_code_city_and_country_and_the_record_shows_them()
    {
        var kernel = Books(CWithAddress());

        var result = Ok(kernel, V1Invoice());

        // Amended by docs/specs/invoice-logo-and-address.md (#503): the snapshot also holds the composed line the document prints.
        var expected = new PartySnapshot(CustomerName, "10000001", "EE100000001", "Tartu mnt 1", 1, "10115", "Tallinn", "EE", PrintedAddress: "Tartu mnt 1, 10115 Tallinn");
        Assert.Equal(expected, Posted<SalesInvoicePosted>(result).Customer);
        Assert.Equal(expected, kernel.State<SalesInvoiceState>(Si1)!.Invoice.Customer);
        var view = await PartySnapshotTests.View<SalesInvoiceView>(kernel, SalesReadNames.Invoice, "SI-1");
        Assert.Equal(("10115", "Tallinn", "EE", "Tartu mnt 1"), (view.CustomerPostalCode, view.CustomerCity, view.CustomerCountryCode, view.CustomerAddress));
    }

    [Fact]
    public void P43_the_snapshot_holds_the_address_only_not_the_e_mail_language_or_number()
    {
        // Open question 5: the snapshot is what the document says about the party; a later change of the e-mail does
        // not make an old invoice different, so the event carries no e-mail, language or customer number.
        var kernel = Books(CWithAddress());

        var result = Ok(kernel, V1Invoice());

        var json = JsonSerializer.Serialize(Posted<SalesInvoicePosted>(result).Customer, KernelJson.Options);
        Assert.DoesNotContain("arved@acme.ee", json, StringComparison.Ordinal);
        Assert.DoesNotContain("C-0001", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task P44_a_credit_memo_copies_the_invoices_snapshot_and_a_new_invoice_takes_the_new_address()
    {
        var kernel = Books(NewCustomer(), V1Invoice());
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, PostalCode: Optional.Of("50090"), City: Optional.Of("Tartu"), CountryCode: Optional.Of("EE")));

        var credited = Ok(kernel, CreditMemo("SI-1", Nov5));
        var si2 = Ok(kernel, V1Invoice());

        var invoiceSnapshot = kernel.State<SalesInvoiceState>(Si1)!.Invoice.Customer;
        Assert.Equal(new PartySnapshot(CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1), invoiceSnapshot);
        Assert.Equal(invoiceSnapshot, Posted<SalesCreditMemoPosted>(credited).Customer);
        Assert.Equal(("50090", "Tartu", "EE", 2L), (Posted<SalesInvoicePosted>(si2).Customer!.PostalCode, Posted<SalesInvoicePosted>(si2).Customer!.City, Posted<SalesInvoicePosted>(si2).Customer!.CountryCode, Posted<SalesInvoicePosted>(si2).Customer!.Version));
        var memo = await PartySnapshotTests.View<SalesCreditMemoView>(kernel, SalesReadNames.CreditMemo, "SC-1");
        Assert.Equal(((string?)null, (string?)null, (string?)null), (memo.CustomerPostalCode, memo.CustomerCity, memo.CustomerCountryCode));
    }

    [Fact]
    public void P45_an_event_stored_with_the_old_snapshot_reads_with_the_new_members_null()
    {
        // [SCENARIO] P45: nothing is migrated; the stored JSON has the five members of party-snapshot.md only.
        var stored = JsonSerializer.Serialize(SalesInvoiceTests.V1Posted() with { Customer = new PartySnapshot(CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1) }, KernelJson.Options);
        var old = JsonSerializer.Deserialize<JsonElement>(stored);
        var customer = old.GetProperty("customer");
        Assert.Equal(5, customer.EnumerateObject().Count(p => p.Value.ValueKind != JsonValueKind.Null)); // guards the setup
        var trimmed = "{" + string.Join(",", old.EnumerateObject().Select(p => p.Name == "customer"
            ? "\"customer\":{" + string.Join(",", customer.EnumerateObject().Where(c => c.Name is "name" or "registrationNumber" or "vatNumber" or "address" or "version").Select(c => JsonSerializer.Serialize(c.Name) + ":" + c.Value.GetRawText())) + "}"
            : JsonSerializer.Serialize(p.Name) + ":" + p.Value.GetRawText())) + "}";

        var read = JsonSerializer.Deserialize<SalesInvoicePosted>(trimmed, KernelJson.Options)!;

        Assert.Equal(new PartySnapshot(CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1, null, null, null), read.Customer);
        Assert.Equal(Json(SalesInvoiceTests.V1Posted() with { Customer = read.Customer }), Json(read));
    }

    [Fact]
    public void P45_the_credit_memo_of_an_invoice_posted_with_the_old_snapshot_copies_it_even_when_the_customer_now_has_a_city()
    {
        var kernel = Books(CWithAddress());
        kernel.Seed(Si1, SalesInvoiceTests.V1Posted() with { Customer = new PartySnapshot(CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1) });

        var credited = Ok(kernel, CreditMemo("SI-1", Nov5));

        Assert.Equal(new PartySnapshot(CustomerName, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1), Posted<SalesCreditMemoPosted>(credited).Customer);
    }

    [Fact]
    public void A_customer_without_address_fields_gives_nulls_not_empty_texts()
    {
        var kernel = Books(Customer(CustomerD, "Beta AS"));

        var result = Ok(kernel, V1Invoice() with { CustomerId = CustomerD });

        Assert.Equal(new PartySnapshot("Beta AS", null, null, null, 1, null, null, null), Posted<SalesInvoicePosted>(result).Customer);
    }
}
