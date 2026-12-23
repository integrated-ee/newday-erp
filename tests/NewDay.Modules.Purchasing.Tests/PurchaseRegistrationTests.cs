using System.Reflection;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// The purchasing module's registration (spec purchases P51, P54–P58): the commands of the slice, en/et labels on
/// every command and field (ADR 0005 item 12; design rule 5: the generated schemas, MCP tools and UI metadata carry
/// both languages from the one record), and the read surface and views the web app opens by name. No Docker: only the
/// catalog is built.
/// </summary>
public sealed class PurchaseRegistrationTests
{
    private static readonly string[] Languages = ["en", "et"];

    private static readonly string[] Contracts =
    [
        "purchase.mark-internal-correction", // annex-internal-pairs AP7, AP36 (#435)
        "purchase.post-credit-memo",
        "purchase.post-invoice",
        "purchase.post-standalone-credit-memo", // standalone-credit-memos SCM60 (#405)
        "purchase.reverse-credit-memo",
        "purchase.unmark-internal-correction", // annex-internal-pairs AP7, AP36 (#435)
        "vendor.accept-vat-treatment", // vat-treatment-person-only T71
        "vendor.confirm-bank-account-change",
        "vendor.create",
        "vendor.propose-vat-treatment",
        "vendor.record-bank-account-callback",
        "vendor.reject-bank-account-change",
        "vendor.reject-vat-treatment",
        "vendor.request-bank-account-change",
        "vendor.restore-version",
        "vendor.set-callback-phone",
        "vendor.update",
    ];

    /// <summary>Built per use, so a failing build fails each test with its own exception.</summary>
    private static ModuleCatalog Catalog => ModuleCatalog.Build(PurchaseTestData.AllModules());

    private static (Type Type, string Contract)[] PurchaseCommands() =>
        [.. ModuleCatalog.Build([new FinanceModule(), new PurchasingModule()]).Commands
            .Where(c => c.Key.Assembly == typeof(PurchasingModule).Assembly)
            .Select(c => (c.Key, c.Value))
            .OrderBy(c => c.Value, StringComparer.Ordinal)];

    [Fact]
    public void P51_the_purchasing_module_handles_exactly_the_vendor_and_purchase_commands_of_the_slice() =>
        // [SCENARIO] A missing command is a missing feature, an extra one an unreviewed contract.
        Assert.Equal(Contracts, PurchaseCommands().Select(c => c.Contract).ToArray());

    [Fact]
    public void P51_finance_handles_the_vendor_posting_group_commands()
    {
        var finance = ModuleCatalog.Build([new FinanceModule()]).Commands.Values.ToArray();

        Assert.Contains("posting.create-vendor-group", finance);
        Assert.Contains("posting.update-vendor-group", finance);
    }

    [Fact]
    public void P51_every_purchase_command_has_exactly_one_non_blank_title_per_language() =>
        Assert.Empty(PurchaseCommands().SelectMany(c => Problems(c.Contract, c.Type.GetCustomAttributes<LabelAttribute>(inherit: false))));

    [Fact]
    public void P51_every_field_of_a_purchase_command_and_of_its_nested_records_has_exactly_one_non_blank_label_per_language() =>
        Assert.Empty(Fields().SelectMany(f => Problems($"{f.Owner.Name}.{f.Parameter.Name}", f.Parameter.GetCustomAttributes<LabelAttribute>())));

    [Fact]
    public void The_label_walk_covers_the_commands_their_fields_and_the_nested_records()
    {
        // Guards the walk, so the label tests cannot pass on an empty list.
        var fields = Fields().Select(f => $"{f.Owner.Name}.{JsonNamingPolicy.CamelCase.ConvertName(f.Parameter.Name!)}").ToArray();

        Assert.Contains("CreateVendor.bankAccounts", fields);
        Assert.Contains("VendorBankAccount.iban", fields);
        Assert.Contains("ConfirmVendorBankAccountChange.expectedVersion", fields);
        Assert.Contains("PostPurchaseInvoice.vendorInvoiceNo", fields);
        Assert.Contains("PurchaseLine.account", fields);
        Assert.Contains("PurchaseLine.dimensions", fields);
        Assert.Contains("PostPurchaseCreditMemo.vendorCreditMemoNo", fields);
        Assert.DoesNotContain(fields, f => f.EndsWith(".commandId", StringComparison.Ordinal));
    }

    [Fact]
    public void Pickers_come_from_the_contract_references()
    {
        // [SCENARIO] P55, P57: a person cannot guess "DOMESTIC", "4100" or "STANDARD"; the generated metadata must name
        // the lookup of every code field (ADR 0009 item 9).
        Assert.Equal(PurchaseReadNames.VendorPostingGroup, Reference(typeof(CreateVendor), nameof(CreateVendor.PostingGroup)));
        Assert.Equal(PurchaseReadNames.Vendor, Reference(typeof(PostPurchaseInvoice), nameof(PostPurchaseInvoice.VendorId)));
        Assert.Equal(FinanceReadNames.PostingAccount, Reference(typeof(PurchaseLine), nameof(PurchaseLine.Account))); // finance's lookup since #227
        Assert.Equal(FinanceReadNames.TaxCategory, Reference(typeof(PurchaseLine), nameof(PurchaseLine.TaxCategory)));
        Assert.Equal(PurchaseReadNames.Invoice, Reference(typeof(PostPurchaseCreditMemo), nameof(PostPurchaseCreditMemo.InvoiceNo)));
        Assert.Null(Reference(typeof(CreateVendor), nameof(CreateVendor.VendorId))); // the new vendor's id is generated, not picked
    }

    // --- read surface (P54–P58) ------------------------------------------------------------------

    [Fact]
    public void P56_the_module_registers_the_vendor_and_purchase_document_records_on_their_own_categories()
    {
        var records = Catalog.RecordReads.ToDictionary(r => r.Entity, StringComparer.Ordinal);

        Assert.Equal(PurchaseStreams.VendorCategory, records[PurchaseReadNames.Vendor].Category);
        Assert.Equal(PurchaseStreams.InvoiceCategory, records[PurchaseReadNames.Invoice].Category);
        Assert.Equal(PurchaseStreams.CreditMemoCategory, records[PurchaseReadNames.CreditMemo].Category);
        Assert.True(records[PurchaseReadNames.Vendor].History, "The vendor record has a History tab (P56).");
        Assert.True(records[PurchaseReadNames.Invoice].Journal, "A posted purchase invoice shows its journal lines (P58).");
    }

    [Fact]
    public void P56_the_vendor_record_offers_confirm_and_reject_of_a_pending_bank_account_change_and_a_new_purchase_invoice()
    {
        var actions = Catalog.RecordReads.Single(r => r.Entity == PurchaseReadNames.Vendor).Actions.Select(a => a.Command).ToArray();

        Assert.Contains("purchase.post-invoice", actions);
        Assert.Contains("vendor.update", actions);
        Assert.Contains("vendor.request-bank-account-change", actions);
        Assert.Contains("vendor.confirm-bank-account-change", actions);
        Assert.Contains("vendor.reject-bank-account-change", actions);
    }

    [Fact]
    public void P58_a_posted_purchase_invoice_offers_the_credit_action()
    {
        var actions = Catalog.RecordReads.Single(r => r.Entity == PurchaseReadNames.Invoice).Actions;

        var credit = Assert.Single(actions, a => a.Command == "purchase.post-credit-memo");
        Assert.Equal("$self", credit.Prefill["invoiceNo"]);
    }

    [Fact]
    public void P54_the_lists_and_lookups_are_registered_per_company()
    {
        var queries = Catalog.Queries.ToDictionary(q => q.Name, StringComparer.Ordinal);
        foreach (var name in new[] { PurchaseReadNames.VendorList, PurchaseReadNames.InvoiceList, PurchaseReadNames.CreditMemoList })
        {
            Assert.True(queries.ContainsKey(name), $"Query {name} must be registered.");
            Assert.Equal(ReadScopeKind.Company, queries[name].Scope);
        }

        // The vendor list filters by an unknown country (docs/specs/slice-4/parties.md P64).
        Assert.Equal(["unknownCountry"], queries[PurchaseReadNames.VendorList].Filters);
        // The invoice list also filters by status (docs/specs/slice-4/list-usability.md LU1, LU37).
        Assert.Equal(["vendorId", "status"], queries[PurchaseReadNames.InvoiceList].Filters);
        Assert.Equal(["invoiceNo", "vendorId"], queries[PurchaseReadNames.CreditMemoList].Filters.Order(StringComparer.Ordinal));

        var lookups = Catalog.Lookups.Select(l => l.Entity).ToArray();
        Assert.Contains(PurchaseReadNames.Vendor, lookups);
        Assert.Contains(PurchaseReadNames.Invoice, lookups);
        Assert.Contains(PurchaseReadNames.VendorPostingGroup, lookups);
        Assert.Contains(FinanceReadNames.PostingAccount, lookups); // registered by finance since #227
    }

    [Fact]
    public void P54_P57_the_module_ships_the_vendor_forms_the_designed_purchase_invoice_and_the_lists()
    {
        var views = Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        Assert.Equal(("form", "vendor.create"), (Str(views["vendor.create"], "kind"), Str(views["vendor.create"], "command")));
        Assert.Equal(("form", "purchase.post-invoice"), (Str(views["purchase.invoice"], "kind"), Str(views["purchase.invoice"], "command")));
        Assert.Equal("journal-lines", Str(views["purchase.invoice"], "preview"));
        Assert.Equal(("form", "purchase.post-credit-memo"), (Str(views["purchase.credit-memo"], "kind"), Str(views["purchase.credit-memo"], "command")));
        Assert.Equal(("grid", PurchaseReadNames.VendorList), (Str(views["vendor.list"], "kind"), Str(views["vendor.list"], "query")));
        Assert.Equal(("grid", PurchaseReadNames.InvoiceList), (Str(views["purchase.invoice-list"], "kind"), Str(views["purchase.invoice-list"], "query")));

        // P54: the navigation names the lists in both languages.
        Assert.Equal("Hankijad", views["vendor.list"].GetProperty("title").GetProperty("et").GetString());
        Assert.Equal("Vendors", views["vendor.list"].GetProperty("title").GetProperty("en").GetString());
        Assert.Equal("Ostuarved", views["purchase.invoice-list"].GetProperty("title").GetProperty("et").GetString());
        Assert.Equal("Purchase invoices", views["purchase.invoice-list"].GetProperty("title").GetProperty("en").GetString());

        // P57: the designed invoice totals come from the posted event (net, VAT, total) like the sales invoice's.
        var totals = views["purchase.invoice"].GetProperty("totals").EnumerateArray().Select(t => (Str(t, "event"), Str(t, "field"))).ToArray();
        Assert.Equal(new (string?, string?)[] { ("purchase.invoice-posted", "net"), ("purchase.invoice-posted", "tax"), ("purchase.invoice-posted", "total") }, totals);
    }

    private static string? Reference(Type record, string parameter) =>
        record.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters()
            .Single(p => p.Name == parameter)
            .GetCustomAttribute<ReferenceAttribute>()?.Entity;

    private static string? Str(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static (Type Owner, ParameterInfo Parameter)[] Fields()
    {
        var fields = new List<(Type, ParameterInfo)>();
        var seen = new HashSet<Type>();
        foreach (var (type, _) in PurchaseCommands())
        {
            AddFields(type, fields, seen);
        }

        return [.. fields];
    }

    private static void AddFields(Type recordType, List<(Type, ParameterInfo)> fields, HashSet<Type> seen)
    {
        if (!seen.Add(recordType))
        {
            return;
        }

        foreach (var parameter in recordType.GetConstructors().OrderByDescending(c => c.GetParameters().Length).First().GetParameters())
        {
            if (parameter.Name == nameof(Command.CommandId))
            {
                continue;
            }

            fields.Add((recordType, parameter));
            var type = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            if (type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IReadOnlyList<>))
            {
                type = type.GetGenericArguments()[0];
            }

            if (type.IsClass && type.Assembly == typeof(PurchasingModule).Assembly)
            {
                AddFields(type, fields, seen);
            }
        }
    }

    private static IEnumerable<string> Problems(string what, IEnumerable<LabelAttribute> labels)
    {
        var list = labels.ToArray();
        foreach (var language in Languages)
        {
            var matching = list.Where(l => l.Language == language).ToArray();
            if (matching.Length != 1)
            {
                yield return FormattableString.Invariant($"{what}: {matching.Length} '{language}' labels, expected exactly one");
            }
            else if (string.IsNullOrWhiteSpace(matching[0].Text))
            {
                yield return $"{what}: the '{language}' label is blank";
            }
        }
    }
}
