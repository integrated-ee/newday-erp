using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P47 (decision 8), customers: the record shows the number and every new field,
/// the list rows carry the number and the blocked flag, the list view leads with the number, and the customer picker shows
/// the number on the option's second line and finds a customer by it.
/// </summary>
public sealed class CustomerReadSurfaceTests
{
    private static InMemoryKernel TwoCustomers() => Books(
        Customer(CustomerC, CustomerName, "10000001", "EE100000001", "Tartu mnt 1", "arved@acme.ee", "+372 5123 4567", "Mari Maasikas", "10115", "Tallinn", "EE", "et"),
        Customer(CustomerD, "Beta AS"),
        new UpdateCustomer(Id(), CustomerD, Blocked: true));

    [Fact]
    public async Task P47_the_customer_record_shows_the_number_contact_details_address_language_and_blocked()
    {
        var kernel = TwoCustomers();

        var c = await PartySnapshotTests.View<CustomerView>(kernel, SalesReadNames.Customer, CustomerC.ToString("D"));
        var d = await PartySnapshotTests.View<CustomerView>(kernel, SalesReadNames.Customer, CustomerD.ToString("D"));

        Assert.Equal(
            ("C-0001", "arved@acme.ee", "+372 5123 4567", "Mari Maasikas", "10115", "Tallinn", "EE", "et", false),
            (c.Number, c.Email, c.Phone, c.ContactName, c.PostalCode, c.City, c.CountryCode, c.LanguageCode, c.Blocked));
        Assert.Equal("Tartu mnt 1", c.Address);
        Assert.Equal(("C-0002", true, (string?)null), (d.Number, d.Blocked, d.Email));
    }

    [Fact]
    public async Task P47_the_list_rows_carry_the_number_and_the_blocked_flag()
    {
        var kernel = TwoCustomers();

        var rows = await PagedReads.AllAsync<CustomerListRow>(kernel, SalesReadNames.CustomerList, null, 10);

        Assert.Equal(
            new[] { (CustomerName, "C-0001", false), ("Beta AS", "C-0002", true) }.OrderBy(r => r.Item1, StringComparer.Ordinal),
            rows.Select(r => (r.Name, r.Number!, r.Blocked)).OrderBy(r => r.Name, StringComparer.Ordinal));
    }

    [Fact]
    public void P47_the_customer_list_view_shows_the_number_first_and_only_fields_of_its_rows()
    {
        var kernel = Books();
        var view = kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).Single(v => v.GetProperty("id").GetString() == "customer.list");

        var columns = view.GetProperty("columns").EnumerateArray().Select(c => c.GetProperty("field").GetString()!).ToArray();

        Assert.Equal("number", columns[0]);
        var rowFields = typeof(CustomerListRow).GetConstructors().Single().GetParameters().Select(p => char.ToLowerInvariant(p.Name![0]) + p.Name[1..]).ToHashSet(StringComparer.Ordinal);
        Assert.All(columns, c => Assert.Contains(c, rowFields));
    }

    [Theory]
    [InlineData("C-0001", "C-0001")]
    [InlineData("c-0002", "C-0002")]
    [InlineData("0001", "C-0001")]
    public async Task P47_the_picker_finds_a_customer_by_its_number(string text, string number)
    {
        var kernel = TwoCustomers();

        var (options, _) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, text, LookupDefinition.DefaultLimit);

        var option = Assert.Single(options);
        Assert.StartsWith(number, option.Detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task P47_the_picker_shows_the_number_and_the_registration_number_on_the_second_line()
    {
        var kernel = TwoCustomers();
        Ok(kernel, new StripCustomerNumber(Id(), CustomerC));                                  // C as stored before numbers
        Ok(kernel, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"));                 // re-listed by a real save

        var (options, _) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "", LookupDefinition.DefaultLimit);

        var byId = options.ToDictionary(o => o.Id, StringComparer.Ordinal);
        Assert.Equal(("Beta AS", "C-0002"), (byId[CustomerD.ToString("D")].Label, byId[CustomerD.ToString("D")].Detail));
        Assert.Equal(("Acme Group OÜ", "10000001"), (byId[CustomerC.ToString("D")].Label, byId[CustomerC.ToString("D")].Detail));

        var e = Ok(kernel, Customer(CustomerE, "Gamma AS", "10000005"));
        var (gamma, _) = await PagedReads.LookupAsync(kernel, SalesReadNames.Customer, "gamma", LookupDefinition.DefaultLimit);
        Assert.Equal("C-0003 · 10000005", Assert.Single(gamma).Detail);
        Assert.True(e.Committed);
    }
}
