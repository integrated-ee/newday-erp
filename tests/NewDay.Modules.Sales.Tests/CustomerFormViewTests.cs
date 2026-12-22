using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> BA29 (#503), the views as the server ships them: <i>New customer</i>
/// and <i>Change customer</i> end with an address section, and every other field keeps its place before it. A form view with
/// sections hides an optional field that it does not place, so a field left out here is lost to the person who fills in the
/// form. What the web app shows of it, custom fields included, is in <c>web/src/views/customerAddress.realContracts.test.tsx</c>.
/// </summary>
public sealed class CustomerFormViewTests
{
    private static readonly string[] AddressFields = ["address", "street2", "postalCode", "city", "region", "countryCode"];

    /// <summary>The fields of each form without the address ones, in the order the form showed them before this change.</summary>
    private static string[] FieldsBefore(string view) => view == "customer.create"
        ? ["name", "postingGroup", "paymentTermsDays", "registrationNumber", "vatNumber", "vatTreatment", "email", "phone", "contactName", "languageCode", "naturalPerson"]
        : ["customerId", "name", "postingGroup", "paymentTermsDays", "registrationNumber", "vatNumber", "expectedVersion", "vatTreatment", "email", "phone", "contactName", "languageCode", "blocked", "naturalPerson"];

    private static JsonElement[] Sections(string view)
    {
        var form = NewKernel(null).Catalog.Views.Select(v => JsonElement.Parse(v)).Single(v => v.GetProperty("id").GetString() == view);
        Assert.True(form.TryGetProperty("sections", out var sections), $"The {view} view has no sections, so its form has no address section.");
        return [.. sections.EnumerateArray()];
    }

    private static string[] Fields(JsonElement section) => [.. section.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()!)];

    [Theory]
    [InlineData("customer.create")]
    [InlineData("customer.update")]
    public void BA29_the_form_has_an_address_section_after_every_other_field_in_todays_order(string view)
    {
        // [SCENARIO] BA29.
        var sections = Sections(view);

        var address = Assert.Single(sections, s => s.TryGetProperty("title", out var title) && title.GetProperty("en").GetString() == "Address");
        Assert.Equal("Aadress", address.GetProperty("title").GetProperty("et").GetString());
        Assert.Equal(AddressFields, Fields(address));
        Assert.Equal(FieldsBefore(view), sections.TakeWhile(s => !JsonElement.DeepEquals(s, address)).SelectMany(Fields));
        Assert.Equal(AddressFields.Length + FieldsBefore(view).Length, sections.Sum(s => Fields(s).Length)); // nothing after it, nothing twice
    }

    [Theory]
    [InlineData("customer.create", typeof(CreateCustomer), "customerId")] // the new customer's id: the app makes it, the form never showed it
    [InlineData("customer.update", typeof(UpdateCustomer), null)]
    public void BA29_the_form_places_every_field_its_command_has(string view, Type command, string? notShown)
    {
        // [SCENARIO] BA29, "a designed view hides an optional field it does not place": read from the command itself, so that
        // the next field added to it cannot stay hidden either. Custom fields are placed by the app.
        var fields = command.GetProperties().Select(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name)).Except(["commandId", "custom", notShown]);

        Assert.Equal(fields.Order(StringComparer.Ordinal), Sections(view).SelectMany(Fields).Order(StringComparer.Ordinal));
    }
}
