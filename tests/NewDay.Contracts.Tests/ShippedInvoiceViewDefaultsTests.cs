using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>Spec form-usability F21 (#238): the shipped New sales invoice form defaults its posting date and shows the supply date.</summary>
public sealed class ShippedInvoiceViewDefaultsTests
{
    private static JsonElement InvoiceView() =>
        ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .Single(v => v.GetProperty("id").GetString() == "sales.invoice");

    [Fact]
    public void F21_the_invoice_form_defaults_the_posting_date_to_today()
    {
        // [SCENARIO] F18/F21: opened from Ctrl+K or the list button, the form had an empty posting date and the
        // simulation stayed at "Fill in the required fields". The view itself says "$today", like a record action.
        var view = InvoiceView();

        Assert.True(view.TryGetProperty("defaults", out var defaults), "The sales.invoice view must declare defaults.");
        Assert.Equal("$today", defaults.GetProperty("postingDate").GetString());
    }

    [Fact]
    public void F21_the_invoice_header_shows_the_supply_date_beside_the_document_and_due_dates()
    {
        // [SCENARIO] F21: supplyDate decides the VAT date (services delivered in November, invoiced in December).
        var header = InvoiceView().GetProperty("sections").EnumerateArray().Single(s => s.GetProperty("id").GetString() == "header");
        var fields = header.GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()).ToList();

        Assert.Contains("supplyDate", fields);
        Assert.Contains("documentDate", fields);
        Assert.Contains("dueDate", fields);
        Assert.Equal(fields.Count, fields.Distinct(StringComparer.Ordinal).Count());
    }
}
