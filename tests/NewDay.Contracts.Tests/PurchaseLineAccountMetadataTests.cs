using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #468 in the UI metadata the web reads (GET /contracts and the checked-in contracts/ui-metadata.json). The purchase line
/// is shared by <c>purchase.post-invoice</c> and <c>purchase.post-standalone-credit-memo</c>; after orders O1 (#139,
/// OR201) its <c>account</c> is optional in the contract and required on unmatched lines
/// (<c>purchase-invoice.account-required</c>, docs/specs/orders.md "Purchase invoices matched to receipts"). The forms
/// are generic, so the rule "account is required unless <c>receiptNo</c> is set" must reach the browser through the
/// metadata (design rule 5: no second, hand-written definition in the web), and the standalone credit memo, which always
/// refuses a receipt reference (<c>purchase.receipt-matching-unavailable</c>), must not offer its receipt cells, while
/// the purchase invoice keeps them.
/// The tests do not fix how the metadata says it (member names are the implementer's); they require that the account
/// field's metadata names <c>receiptNo</c>, and that the credit memo's receipt fields are hidden (<c>ui.hidden</c>, as
/// other hidden fields are) or absent.
/// </summary>
public sealed class PurchaseLineAccountMetadataTests
{
    private const string Invoice = "purchase.post-invoice";
    private const string CreditMemo = "purchase.post-standalone-credit-memo";

    private static JsonObject Metadata(string source) => source == "generated"
        ? ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata()
        : JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject();

    private static JsonObject[] Fields(JsonObject metadata, string command)
    {
        var found = Arr(metadata["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == command)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{command}'.");
        return [.. Arr(found["fields"]).Select(Obj)];
    }

    private static JsonObject? Field(JsonObject metadata, string command, string path) =>
        Fields(metadata, command).SingleOrDefault(f => Str(f["path"]) == path);

    private static bool Hidden(JsonObject field) =>
        (field["ui"] is JsonObject ui && ui["hidden"] is JsonValue u && u.GetValueKind() == JsonValueKind.True)
        || (field["hints"] is JsonObject hints && hints["hidden"] is JsonValue h && h.GetValueKind() == JsonValueKind.True);

    [Theory]
    [InlineData("generated", Invoice)]
    [InlineData("generated", CreditMemo)]
    [InlineData("checked-in", Invoice)]
    [InlineData("checked-in", CreditMemo)]
    public void Issue468_the_line_account_says_it_is_required_unless_the_line_names_a_receipt(string source, string command)
    {
        var account = Field(Metadata(source), command, "lines[].account")
            ?? throw new Xunit.Sdk.XunitException($"{command} has no lines[].account.");
        var json = account.ToJsonString();

        // Still optional for a matched line (OR201), but no longer silently optional: the rule names receiptNo.
        Assert.True(json.Contains("receiptNo\"", StringComparison.Ordinal), $"{command} lines[].account must name receiptNo as what lifts the requirement: {json}");
        Assert.False(Hidden(account), $"{command} lines[].account is a cell the person fills in");
    }

    [Theory]
    [InlineData("generated")]
    [InlineData("checked-in")]
    public void Issue468_the_standalone_credit_memo_does_not_offer_its_receipt_cells(string source)
    {
        var metadata = Metadata(source);
        foreach (var path in new[] { "lines[].receiptNo", "lines[].receiptLineNo" })
        {
            var field = Field(metadata, CreditMemo, path);
            Assert.True(field is null || Hidden(field), $"{CreditMemo} {path} is always refused (purchase.receipt-matching-unavailable), so it must be hidden: {field?.ToJsonString()}");
        }
    }

    [Theory]
    [InlineData("generated")]
    [InlineData("checked-in")]
    public void Issue468_control_the_purchase_invoice_keeps_its_receipt_cells_visible(string source)
    {
        var metadata = Metadata(source);
        foreach (var path in new[] { "lines[].receiptNo", "lines[].receiptLineNo" })
        {
            var field = Field(metadata, Invoice, path) ?? throw new Xunit.Sdk.XunitException($"{Invoice} must keep {path} (orders O1).");
            Assert.False(Hidden(field), $"{Invoice} {path} matches a line to a receipt: it stays visible");
        }
    }
}
