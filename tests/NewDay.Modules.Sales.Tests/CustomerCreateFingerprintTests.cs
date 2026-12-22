using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.PartyKit;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> BA5a (#503): a command's fingerprint is its canonical JSON, nulls
/// included, so a <c>customer.create</c> without the new address fields is written as the version before them wrote it.
/// Otherwise a retry sent across the upgrade would be refused <c>kernel.command-id-reused</c>.
/// </summary>
public sealed class CustomerCreateFingerprintTests
{
    /// <summary>
    /// The canonical JSON of a <c>customer.create</c> as the version before #503 wrote it: every optional member as null,
    /// neither new field. Never edit: it is the old contract.
    /// </summary>
    private const string CanonicalBefore =
        """{"customerId":"00000000-0000-4000-8000-00000000c0c1","name":"Acme O\u00DC","postingGroup":"DOMESTIC","paymentTermsDays":14,"registrationNumber":"10000001","vatNumber":"EE100000001","address":"Tartu mnt 1","vatTreatment":"domestic","email":null,"phone":null,"contactName":null,"postalCode":"10115","city":"Tallinn","countryCode":"EE","languageCode":null,"custom":null,"naturalPerson":null,"commandId":"00000000-0000-4000-8000-00000050305a"}""";

    private static readonly CreateCustomer Before = new(
        new Guid("00000000-0000-4000-8000-00000050305a"), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1",
        PartyVatTreatment.Domestic, PostalCode: "10115", City: "Tallinn", CountryCode: "EE");

    [Fact]
    public void BA5a_a_customer_created_without_the_new_fields_keeps_the_canonical_json_it_had_before()
    {
        // [SCENARIO] BA5a.
        var read = JsonSerializer.Deserialize<CreateCustomer>(CanonicalBefore, KernelJson.Options)!;

        Assert.Equal(CanonicalBefore, KernelJson.Canonical(read));
        Assert.Equal(CanonicalBefore, KernelJson.Canonical(Before));

        // A change writes only the members it was given, so it never had the problem.
        var update = KernelJson.Canonical(new UpdateCustomer(Id(), CustomerC, Phone: Optional.Of("5123 4567")));
        Assert.DoesNotContain("street2", update, StringComparison.Ordinal);
        Assert.DoesNotContain("region", update, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Korpus B", null)]
    [InlineData(null, "Harju maakond")]
    public void BA5a_a_new_field_that_is_given_is_part_of_what_the_caller_asked_for(string? street2, string? region)
    {
        // The other side of BA5a: one command id may not first create the customer without the field and then with it.
        var kernel = Books(Before);

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(Before));
        var other = kernel.Execute(TestContexts.Default, CommandPlan.Of(Before with { Street2 = street2, Region = region }));

        Assert.True(retry.Committed && retry.Duplicate);
        Assert.False(other.Committed);
        Assert.Equal("kernel.command-id-reused", Assert.Single(other.Errors).Code);
    }
}
