using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec Y80–Y83: the payments contracts on every surface (REST, MCP tools, UI metadata, labelled en and et, in the
/// shipped distribution), and the read surface the screens use: the open item list and record, the bank account
/// and open item lookups, the payment forms, and the customer record's open items and "Record payment".
/// </summary>
public sealed class PaymentsSurfaceTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] PaymentContracts =
    [
        "payment-setup.set",
        "payment.record-customer-refund", // spec refunds RF (#401)
        "payment.record-made",
        "payment.record-received",
        "payment.record-vendor-refund", // spec refunds RF (#401)
        "payment.reverse",
        "settlement.apply-credit-memo",
        "settlement.apply-payment",
        "settlement.unapply",
        "settlement.write-off", // spec fx-payments-write-off FX30 (#372)
    ];

    private static ModuleCatalog Catalog => ModuleCatalog.Build(AllModules());

    private static (Type Type, string Contract)[] PaymentCommands() =>
        [.. Catalog.Commands
            .Where(c => c.Key.Assembly == typeof(PaymentsModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    // --- Y80 contracts ------------------------------------------------------------------------------

    [Fact]
    public void Y80_the_payments_module_handles_exactly_the_commands_of_the_spec()
    {
        Assert.Equal(PaymentContracts, PaymentCommands().Select(c => c.Contract).ToArray());
    }

    [Fact]
    public void Y80_every_payments_command_and_field_has_one_label_per_language()
    {
        var problems = new List<string>();
        foreach (var (type, contract) in PaymentCommands())
        {
            problems.AddRange(Problems(contract, type.GetCustomAttributes<LabelAttribute>(inherit: false)));
            foreach (var parameter in Parameters(type).Where(p => p.Name != nameof(Command.CommandId)))
            {
                problems.AddRange(Problems($"{contract}.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
            }
        }

        foreach (var parameter in Parameters(typeof(PaymentApplication)))
        {
            problems.AddRange(Problems($"PaymentApplication.{parameter.Name}", parameter.GetCustomAttributes<LabelAttribute>()));
        }

        Assert.Empty(problems);
    }

    [Fact]
    public void Y80_the_shipped_distribution_installs_payments_after_sales()
    {
        var modules = Server.Distribution.Modules().Select(m => m.Name).ToList();

        Assert.Contains(PaymentsModule.ModuleName, modules);
        Assert.True(modules.IndexOf(PaymentsModule.ModuleName) > modules.IndexOf(SalesModule.ModuleName), "payments contributes to sales commands, so it registers after sales");
    }

    [Fact]
    public void Y80_the_generated_MCP_tools_include_every_payments_command_with_its_english_title()
    {
        // [SCENARIO] Y80 / design rule 5: MCP tools come from the command records; an agent can simulate and execute them.
        var contracts = ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));
        var tools = contracts.ToMcpTools()["tools"]!.AsArray().Select(t => t!.AsObject()).ToDictionary(t => (string)t["name"]!, StringComparer.Ordinal);

        Assert.Equal("Record received payment", (string?)tools["payment_record_received"]["title"]);
        Assert.Equal("Record payment made", (string?)tools["payment_record_made"]["title"]);
        Assert.Equal("Apply payment", (string?)tools["settlement_apply_payment"]["title"]);
        Assert.Equal("Apply credit memo", (string?)tools["settlement_apply_credit_memo"]["title"]);
        Assert.Equal("Unapply", (string?)tools["settlement_unapply"]["title"]);
        Assert.Equal("Reverse payment", (string?)tools["payment_reverse"]["title"]);
        Assert.Equal("Set payment setup", (string?)tools["payment_setup_set"]["title"]);
        var properties = tools["payment_record_received"]["inputSchema"]!["properties"]!.AsObject();
        Assert.True(properties.ContainsKey("applications"), "the agent applies a payment in the same call");
        Assert.True(properties.ContainsKey("reference"));
        var simulate = JsonSerializer.Serialize(tools[McpToolSchema.SimulateTool]);
        Assert.Contains("payment.record-received", simulate, StringComparison.Ordinal);
    }

    [Fact]
    public void Y80_the_UI_metadata_labels_the_payment_form_in_estonian()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build(Server.Distribution.Modules()));
        var command = contracts.ToUiMetadata()["commands"]!.AsArray().Select(c => c!.AsObject()).Single(c => (string?)c["name"] == "payment.record-received");

        Assert.Equal("Registreeri laekumine", (string?)command["labels"]!["et"]);
        var fields = command["fields"]!.AsArray().Select(f => f!.AsObject()).ToDictionary(f => (string)f["path"]!, StringComparer.Ordinal);
        Assert.Equal("Panga- või kassakonto", (string?)fields["bankAccount"]["labels"]!["et"]);
        Assert.Equal(PaymentReadNames.BankAccount, (string?)fields["bankAccount"]["reference"]);
        Assert.Equal(SalesReadNames.Customer, (string?)fields["customerId"]["reference"]);
        Assert.Equal("Viitenumber", (string?)fields["reference"]["labels"]!["et"]);
    }

    // --- Y81–Y83 read surface -----------------------------------------------------------------------

    [Fact]
    public void Y81_the_payments_module_registers_the_open_item_record_list_lookups_and_views()
    {
        var catalog = Catalog;

        var record = Assert.Single(catalog.RecordReads, r => r.Entity == PaymentReadNames.OpenItem);
        Assert.Equal((PaymentStreams.OpenItemCategory, typeof(OpenItemView)), (record.Category, record.ViewType));
        Assert.True(record.History, "an open item's History is how its open amount explains to its settlements (Y70)");
        Assert.Equal("number", record.NumberField);

        var list = Assert.Single(catalog.Queries, q => q.Name == PaymentReadNames.OpenItemList);
        Assert.Equal((PaymentReadNames.OpenItem, typeof(OpenItemListRow), ReadScopeKind.Company), (list.Entity, list.RowType, list.Scope));
        // Amended by docs/specs/list-usability-2.md LV1 (#364): open items also filter by kind and currency; and by
        // docs/specs/filter-pickers.md section 3 (#367): by receivables or payables (partyKind).
        Assert.Equal(new[] { "currency", "kind", "partyId", "partyKind", "status" }, list.Filters.Order(StringComparer.Ordinal).ToArray());

        Assert.Contains(catalog.Lookups, l => l.Entity == PaymentReadNames.BankAccount);
        Assert.Contains(catalog.Lookups, l => l.Entity == PaymentReadNames.OpenItem);

        var views = catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Equal("payment.record-received", views[PaymentReadNames.ReceiveView].GetProperty("command").GetString());
        Assert.Equal("journal-lines", views[PaymentReadNames.ReceiveView].GetProperty("preview").GetString());
        Assert.Equal("payment.record-made", views[PaymentReadNames.PayView].GetProperty("command").GetString());
        Assert.Equal("settlement.apply-payment", views[PaymentReadNames.ApplyView].GetProperty("command").GetString());
        Assert.Equal(PaymentReadNames.OpenItemList, views[PaymentReadNames.OpenItemListView].GetProperty("query").GetString());
    }

    [Fact]
    public void Y81_the_customer_record_lists_its_open_items_and_offers_record_payment()
    {
        // [SCENARIO] Y81: from the customer, a person sees what is open and records a payment prefilled with the customer.
        var customer = Assert.Single(Catalog.RecordReads, r => r.Entity == SalesReadNames.Customer);

        var related = Assert.Single(customer.Related, r => r.Query == PaymentReadNames.OpenItemList);
        Assert.Equal("partyId", related.Filter);
        Assert.Equal("Open items", related.Labels["en"]);
        Assert.False(string.IsNullOrWhiteSpace(related.Labels["et"]));
        var action = Assert.Single(customer.Actions, a => a.Command == "payment.record-received");
        Assert.Equal("$self", action.Prefill["customerId"]);
        Assert.Equal("$today", action.Prefill["postingDate"]);
    }

    [Fact]
    public async Task Y81_the_open_item_list_of_a_customer_shows_what_is_open_with_amounts_and_references()
    {
        var kernel = NewKernel(NewCustomer(), NewCustomer(CustomerD, CustomerDName), V1Invoice(), Invoice124(), V1Invoice(CustomerD), ReceiveFor(434.00m, Apply("SI-1")));
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == PaymentReadNames.OpenItemList);

        var page = await query.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string> { ["partyId"] = CustomerC.ToString("D"), ["status"] = OpenItemStatus.Open }, null, 100), Ct);

        var row = Assert.IsType<OpenItemListRow>(Assert.Single(page.Rows));
        Assert.Equal(
            // Amended by docs/specs/filter-pickers.md section 3 (#367): the row carries its party kind after its kind.
            Json(new OpenItemListRow("SI-2", "SI-2", OpenItemKinds.SalesInvoice, "customer", CustomerC.ToString("D"), CustomerName, Nov5, Nov19, Eur, 124.00m, 124.00m, "26", OpenItemStatus.Open)),
            Json(row));

        // docs/specs/paged-read-models.md L35 (#251) amends Y81: the record's related list passes only partyId and shows
        // the open items; closed items are listed with status=closed.
        var unfiltered = await query.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string> { ["partyId"] = CustomerC.ToString("D") }, null, 100), Ct);
        Assert.Equal(["SI-2"], unfiltered.Rows.Cast<OpenItemListRow>().Select(r => r.Number));
        var closed = await query.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string> { ["partyId"] = CustomerC.ToString("D"), ["status"] = OpenItemStatus.Closed }, null, 100), Ct);
        Assert.Equal(new[] { "PR-1", "SI-1" }, closed.Rows.Cast<OpenItemListRow>().Select(r => r.Number).Order(StringComparer.Ordinal).ToArray());
        Assert.All(closed.Rows.Cast<OpenItemListRow>(), r => Assert.Equal(OpenItemStatus.Closed, r.Status));
    }

    [Fact]
    public async Task Y83_the_open_item_record_shows_the_original_the_open_amount_and_the_settlements()
    {
        var record = ReceiveFor(200.00m, Apply("SI-1"));
        var kernel = NewKernel(NewCustomer(), V1Invoice(), record);
        var read = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == PaymentReadNames.OpenItem);

        var snapshot = await read.Read(Scope(kernel), "SI-1", Ct);

        Assert.NotNull(snapshot);
        Assert.Equal(PaymentStreams.OpenItem(Company, "SI-1"), snapshot.Stream);
        var view = Assert.IsType<OpenItemView>(snapshot.Values);
        Assert.Equal(("SI-1", 434.00m, 234.00m, "13", OpenItemStatus.Open), (view.Number, view.Amount, view.Remaining, view.PaymentReference, view.Status));
        Assert.Equal(new RecordRef(CustomerC.ToString("D"), CustomerName), view.Party);
        var settlement = Assert.Single(view.Settlements);
        Assert.Equal((record.CommandId.ToString("D"), Nov10, "PR-1", 200.00m, (DateOnly?)null), (settlement.SettlementId, settlement.PostingDate, settlement.Documents, settlement.Amount, settlement.UnappliedOn));
        Assert.Null(await read.Read(Scope(kernel), "SI-9", Ct));
    }

    [Fact]
    public async Task Y82_the_bank_account_lookup_offers_bank_and_cash_but_not_control_or_income_accounts()
    {
        var kernel = NewKernel();
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == PaymentReadNames.BankAccount);

        var options = await lookup.Search(Scope(kernel), "", LookupDefinition.MaxLimit, Ct);

        var ids = options.Select(o => o.Id).ToArray();
        Assert.Contains(Bank, ids);
        Assert.Contains(Cash, ids);
        Assert.DoesNotContain(Receivables, ids);
        Assert.DoesNotContain(Payables, ids);
        Assert.DoesNotContain("3000", ids);
        var bank = Assert.Single(options, o => o.Id == Bank);
        Assert.Contains("Arvelduskontod", $"{bank.Label} {bank.Detail}", StringComparison.Ordinal);
    }

    [Fact]
    public async Task Y82_the_open_item_lookup_offers_open_items_only()
    {
        var kernel = NewKernel(NewCustomer(), V1Invoice(), Invoice124(), ReceiveFor(434.00m, Apply("SI-1")));
        var lookup = Assert.Single(kernel.Catalog.Lookups, l => l.Entity == PaymentReadNames.OpenItem);

        var options = await lookup.Search(Scope(kernel), "SI", LookupDefinition.DefaultLimit, Ct);

        Assert.Equal(new[] { "SI-2" }, options.Select(o => o.Id).ToArray());
    }

    private static ReadScope Scope(InMemoryKernel kernel) => new(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer());

    private static ParameterInfo[] Parameters(Type type) =>
        type.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters();

    private static IEnumerable<string> Problems(string owner, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in Languages)
        {
            var count = list.Count(l => l.Language == language && !string.IsNullOrWhiteSpace(l.Text));
            if (count != 1)
            {
                yield return $"{owner}: {count} '{language}' labels";
            }
        }
    }
}
