using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>#221: a grid view may name the form view that creates its rows; every shipped module's must exist.</summary>
public sealed class ShippedViewCreateTests
{
    [Fact]
    public void Every_create_a_shipped_grid_names_is_a_form_view_some_shipped_module_ships()
    {
        // [SCENARIO] #221: the web app's validateView drops a grid whose create names an unknown or non-form view,
        // so a typo here would make the whole list disappear. Checked over every module the server ships.
        var views = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);
        var named = 0;
        foreach (var (id, view) in views)
        {
            // create: false (operations-web.md OW7, OW8, decision 14) names no form: the list offers no New.
            if (!view.TryGetProperty("create", out var create) || create.ValueKind == JsonValueKind.False)
            {
                continue;
            }

            named++;
            Assert.Equal("grid", view.GetProperty("kind").GetString());
            var target = create.GetProperty("view").GetString();
            Assert.NotNull(target);
            Assert.True(views.TryGetValue(target, out var form), $"{id} names create view '{target}', which no shipped module has.");
            Assert.Equal("form", form.GetProperty("kind").GetString());
        }

        Assert.True(named >= 2, "Sales invoices and purchase invoices name their create forms.");
    }

    [Theory]
    [InlineData("sales.invoice-list", "sales.invoice")]
    [InlineData("purchase.invoice-list", "purchase.invoice")]
    public void Invoice_lists_name_their_designed_invoice_form(string list, string form)
    {
        // [SCENARIO] #221: Sales invoices offers New sales invoice; Purchase invoices offers New purchase invoice.
        var view = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views
            .Select(v => JsonElement.Parse(v))
            .Single(v => v.GetProperty("id").GetString() == list);
        Assert.Equal(form, view.GetProperty("create").GetProperty("view").GetString());
    }
}
