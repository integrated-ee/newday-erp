using System.Reflection;
using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/refunds.md §5 (RF50–RF53) and the contracts: the open item list shows refunds as payments of their own
/// kind (filterable, labelled en and et), the open item record reads them, the two commands are on every surface (REST,
/// MCP tools, UI metadata, labelled en and et, scope <c>payment.post</c>), and the designed refund forms.
/// </summary>
public sealed class RefundSurfaceTests
{
    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    /// <summary>RF50's givens: PM-1 of V open +200.00; PR-1 of C open -66.00; a vendor refund PR-2 of 50.00 and a customer refund PM-2 of 10.00, both unapplied.</summary>
    private static InMemoryKernel Rf50Kernel() => RefundKernel(
        PurchaseInvoice("PI-1", 1000.00m),
        Pay(1200.00m, applications: Apply("PI-1")),
        V1Invoice(),
        ReceiveFor(500.00m, Apply("SI-1")),
        VendorRefund(50.00m),
        CustomerRefund(10.00m));

    private static async Task<OpenItemListRow[]> ListAsync(InMemoryKernel kernel, params (string Name, string Value)[] filters)
    {
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == PaymentReadNames.OpenItemList);
        var page = await query.Read(Scope(kernel), new QueryRequest(filters.ToDictionary(f => f.Name, f => f.Value, StringComparer.Ordinal), null, 100), Ct);
        return [.. page.Rows.Cast<OpenItemListRow>()];
    }

    // --- RF50–RF51 the open item list and record ------------------------------------------------------

    [Fact]
    public async Task RF50_the_vendors_open_items_show_the_refund_as_a_vendor_refund_beside_the_over_payment()
    {
        // [SCENARIO] RF50
        var rows = await ListAsync(Rf50Kernel(), ("partyId", VendorV.ToString("D")));

        Assert.Equal(new[] { "PM-1", "PR-2" }, rows.Select(r => r.Number).ToArray());
        Assert.Equal(
            Json(new OpenItemListRow("PR-2", "PR-2", VendorRefundKind, "vendor", VendorV.ToString("D"), VendorName, Nov20, Nov20, Eur, -50.00m, -50.00m, null, OpenItemStatus.Open)),
            Json(rows[1]));
        Assert.Equal((OpenItemKinds.Payment, 200.00m), (rows[0].Kind, rows[0].Remaining));
    }

    [Fact]
    public async Task RF50_the_kind_filter_finds_vendor_and_customer_refunds_and_nothing_else()
    {
        // [SCENARIO] RF50: a refund is not listed as kind payment; a payment is not listed as a refund.
        var kernel = Rf50Kernel();

        var vendorRefunds = await ListAsync(kernel, ("kind", VendorRefundKind));
        var customerRefunds = await ListAsync(kernel, ("kind", CustomerRefundKind));
        var payments = await ListAsync(kernel, ("kind", OpenItemKinds.Payment));

        Assert.Equal(new[] { "PR-2" }, vendorRefunds.Select(r => r.Number).ToArray());
        var pm2 = Assert.Single(customerRefunds);
        Assert.Equal(("PM-2", "customer", 10.00m, 10.00m), (pm2.Number, pm2.PartyKind, pm2.Amount, pm2.Remaining));
        Assert.Equal(new[] { "PM-1", "PR-1" }, payments.Select(r => r.Number).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void RF51_the_kind_options_label_both_refunds_in_english_and_estonian()
    {
        // [SCENARIO] RF51
        var kind = typeof(OpenItemListRow).GetConstructors().Single().GetParameters().Single(p => p.Name == "Kind");
        var options = kind.GetCustomAttributes<OptionAttribute>().ToDictionary(o => (o.Value, o.Language), o => o.Text);

        Assert.Equal("Refund from vendor", options[(VendorRefundKind, "en")]);
        Assert.Equal("Hankija tagasimakse", options[(VendorRefundKind, "et")]);
        Assert.Equal("Refund to customer", options[(CustomerRefundKind, "en")]);
        Assert.Equal("Tagasimakse kliendile", options[(CustomerRefundKind, "et")]);
        Assert.Equal("Payment", options[(OpenItemKinds.Payment, "en")]); // the existing kinds stay
        Assert.Equal((VendorRefundKind, CustomerRefundKind), (OpenItemKinds.VendorRefund, OpenItemKinds.CustomerRefund));
    }

    [Fact]
    public async Task RF51_the_open_item_record_reads_a_refund_as_a_payment_of_its_kind()
    {
        // [SCENARIO] RF51
        var kernel = Rf50Kernel();
        var read = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == PaymentReadNames.OpenItem);

        var snapshot = await read.Read(Scope(kernel), "PR-2", Ct);

        var view = Assert.IsType<OpenItemView>(snapshot?.Values);
        Assert.Equal(("PR-2", VendorRefundKind, "payment", Payables, -50.00m, -50.00m, OpenItemStatus.Open), (view.Number, view.Kind, view.Role, view.Account, view.Amount, view.Remaining, view.Status));
        Assert.Equal(new RecordRef(VendorV.ToString("D"), VendorName), view.Party);
    }

    // --- contracts ---------------------------------------------------------------------------------------

    [Fact]
    public void RF_the_payments_module_handles_both_refund_commands()
    {
        var catalog = Catalog;

        Assert.Equal("payment.record-vendor-refund", catalog.Commands[typeof(RecordVendorRefund)]);
        Assert.Equal("payment.record-customer-refund", catalog.Commands[typeof(RecordCustomerRefund)]);
    }

    [Theory]
    [InlineData(typeof(RecordVendorRefund), "Record refund from vendor", "Registreeri hankija tagasimakse")]
    [InlineData(typeof(RecordCustomerRefund), "Record refund to customer", "Registreeri tagasimakse kliendile")]
    public void RF_the_refund_commands_are_labelled_in_english_and_estonian(Type type, string en, string et)
    {
        var labels = type.GetCustomAttributes<LabelAttribute>(inherit: false).ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);

        Assert.Equal((en, et), (labels["en"], labels["et"]));
    }

    [Theory]
    [InlineData(typeof(RecordVendorRefund), typeof(RecordReceivedPayment))]
    [InlineData(typeof(RecordCustomerRefund), typeof(RecordMadePayment))]
    public void RF_the_refund_commands_have_the_members_and_labels_of_the_payment_commands_but_the_party(Type refund, Type payment)
    {
        // Open question 1: one meaning per contract; every member but the party is the payment command's.
        static Dictionary<string, (Type Type, string En, string Et)> Members(Type type) =>
            type.GetConstructors().Single().GetParameters().Where(p => p.Name is not ("CommandId" or "CustomerId" or "VendorId")).ToDictionary(
                p => p.Name!,
                p => (p.ParameterType, p.GetCustomAttributes<LabelAttribute>().Single(l => l.Language == "en").Text, p.GetCustomAttributes<LabelAttribute>().Single(l => l.Language == "et").Text),
                StringComparer.Ordinal);

        Assert.Equal(Json(Members(payment).Select(m => $"{m.Key}:{m.Value}")), Json(Members(refund).Select(m => $"{m.Key}:{m.Value}")));
    }

    [Fact]
    public void RF_the_UI_metadata_gives_each_refund_its_party_picker_and_money_fields()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));
        var commands = contracts.ToUiMetadata()["commands"]!.AsArray().Select(c => c!.AsObject()).ToDictionary(c => (string)c["name"]!, StringComparer.Ordinal);

        var vendorRefund = commands["payment.record-vendor-refund"]["fields"]!.AsArray().Select(f => f!.AsObject()).ToDictionary(f => (string)f["path"]!, StringComparer.Ordinal);
        Assert.Equal(PurchaseReadNames.Vendor, (string?)vendorRefund["vendorId"]["reference"]);
        Assert.Equal("Hankija", (string?)vendorRefund["vendorId"]["labels"]!["et"]);
        Assert.Equal(PaymentReadNames.BankAccount, (string?)vendorRefund["bankAccount"]["reference"]);
        Assert.False(vendorRefund.ContainsKey("customerId"));

        var customerRefund = commands["payment.record-customer-refund"]["fields"]!.AsArray().Select(f => f!.AsObject()).ToDictionary(f => (string)f["path"]!, StringComparer.Ordinal);
        Assert.Equal(SalesReadNames.Customer, (string?)customerRefund["customerId"]["reference"]);
        Assert.False(customerRefund.ContainsKey("vendorId"));
        Assert.Equal("Registreeri tagasimakse kliendile", (string?)commands["payment.record-customer-refund"]["labels"]!["et"]);
    }

    [Fact]
    public void RF_the_MCP_tools_offer_both_refunds_by_name_with_the_bank_entry_and_bank_amount()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));
        var tools = contracts.ToMcpTools()["tools"]!.AsArray().Select(t => t!.AsObject()).ToDictionary(t => (string)t["name"]!, StringComparer.Ordinal);

        Assert.Equal("Record refund from vendor", (string?)tools["payment_record_vendor_refund"]["title"]);
        Assert.Equal("Record refund to customer", (string?)tools["payment_record_customer_refund"]["title"]);
        var properties = tools["payment_record_vendor_refund"]["inputSchema"]!["properties"]!.AsObject();
        Assert.True(properties.ContainsKey("vendorId") && properties.ContainsKey("applications") && properties.ContainsKey("bankEntryId") && properties.ContainsKey("bankAmount"));
        var required = tools["payment_record_vendor_refund"]["inputSchema"]!["required"]!.AsArray().Select(r => (string)r!).ToArray();
        Assert.Contains("vendorId", required);
        Assert.DoesNotContain("customerId", properties.Select(p => p.Key));
    }

    // --- RF53 forms --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(PaymentReadNames.VendorRefundView, "payment.record-vendor-refund", "vendorId", "Record refund from vendor", "Registreeri hankija tagasimakse")]
    [InlineData(PaymentReadNames.CustomerRefundView, "payment.record-customer-refund", "customerId", "Record refund to customer", "Registreeri tagasimakse kliendile")]
    public void RF53_the_refund_forms_are_designed_like_the_payment_forms(string viewId, string command, string party, string en, string et)
    {
        // [SCENARIO] RF53
        var view = Catalog.Views.Select(v => JsonElement.Parse(v)).SingleOrDefault(v => v.GetProperty("id").GetString() == viewId);
        Assert.True(view.ValueKind == JsonValueKind.Object, $"The payments module registers no view {viewId}.");

        Assert.Equal(("form", command, "journal-lines"), (view.GetProperty("kind").GetString(), view.GetProperty("command").GetString(), view.GetProperty("preview").GetString()));
        Assert.Equal((en, et), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        var sections = view.GetProperty("sections").EnumerateArray().ToArray();
        Assert.Equal(
            new[] { party, "postingDate", "bankAccount", "amount", "currency", "bankAmount", "reference" },
            sections[0].GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()).ToArray());
        Assert.Equal(new[] { "applications" }, sections[1].GetProperty("fields").EnumerateArray().Select(f => f.GetProperty("field").GetString()).ToArray());
        Assert.Equal("$" + party, view.GetProperty("fieldHints").GetProperty("applications[].documentNo").GetProperty("lookupFilter").GetProperty("partyId").GetString());
    }
}
