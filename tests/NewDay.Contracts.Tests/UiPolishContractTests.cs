using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/ui-polish.md in the generated contracts of the shipped distribution (design rule 5: REST, MCP and the UI
/// metadata come from the C# records): the optional credit memo reason (U13) as an additive change of an approved
/// contract, the credit memo link and status tag of the records (U15, U16), the setup pickers (U47) and period.close on
/// the surface (U44).
/// </summary>
public sealed class UiPolishContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static JsonObject UiCommand(ContractSet contracts, string name) =>
        Obj(Arr(contracts.ToUiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == name));

    private static JsonObject UiRecord(ContractSet contracts, string entity) =>
        Obj(Arr(contracts.ToUiMetadata()["records"]).Select(Obj).Single(r => Str(r["entity"]) == entity));

    private static string? ReferenceOf(JsonNode? reference) => reference switch
    {
        JsonObject o => o["entity"] is JsonValue v ? v.GetValue<string>() : null,
        JsonValue v => v.GetValue<string>(),
        _ => null,
    };

    [Fact]
    public void U13_the_credit_memo_command_takes_an_optional_nullable_labelled_reason()
    {
        var contracts = Shipped();
        var schema = Obj(UiCommand(contracts, "sales.post-credit-memo")["schema"]);
        var reason = Obj(Obj(schema["properties"])["reason"]);

        Assert.DoesNotContain("reason", Strings(schema["required"]));
        Assert.Equal(["null", "string"], Strings(reason["type"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(("Reason", "Põhjus"), (Str(Obj(reason["x-labels"])["en"]), Str(Obj(reason["x-labels"])["et"])));
        Assert.Contains("reason", Keys(contracts.FindCommand("sales.post-credit-memo")!.ToolInputSchema()["properties"]));
    }

    [Fact]
    public void U13_the_credit_memo_posted_event_has_an_optional_reason_so_older_events_stay_valid()
    {
        var schema = Obj(Obj(Arr(Shipped().ToUiMetadata()["events"]).Select(Obj).Single(e => Str(e["name"]) == "sales.credit-memo-posted"))["schema"]);

        Assert.Contains("reason", Keys(schema["properties"]));
        Assert.DoesNotContain("reason", Strings(schema["required"]));
    }

    [Fact]
    public void U15_U16_the_invoice_links_its_credit_memo_and_the_credit_memo_has_a_status_tag_and_a_reason()
    {
        var contracts = Shipped();
        var invoice = UiRecord(contracts, "sales-invoice");
        var memo = UiRecord(contracts, "sales-credit-memo");
        var invoiceFields = Arr(invoice["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);
        var memoFields = Arr(memo["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

        Assert.Equal("sales-credit-memo", ReferenceOf(invoiceFields["creditMemoNo"]["reference"]));
        Assert.Equal("status", Str(memo["statusField"]));
        // Amended by standalone credit memos SCM14/SCM20 (#405): a reversed standalone credit memo shows reversed.
        Assert.Equal(["posted", "reversed"], Arr(memoFields["status"]["options"]).Select(o => Str(Obj(o)["value"])).ToArray());
        Assert.Equal(("Reason", "Põhjus"), (Str(Obj(memoFields["reason"]["label"])["en"]), Str(Obj(memoFields["reason"]["label"])["et"])));
    }

    [Theory]
    [InlineData("posting.set-general-setup", "businessGroup", "business-posting-group")]
    [InlineData("posting.set-general-setup", "productGroup", "product-posting-group")]
    [InlineData("posting.set-general-setup", "salesAccount", "posting-account")]
    [InlineData("posting.set-general-setup", "purchaseAccount", "posting-account")]
    [InlineData("posting.update-customer-group", "code", "customer-posting-group")]
    [InlineData("posting.update-customer-group", "receivablesAccount", "posting-account")]
    [InlineData("posting.update-vendor-group", "payablesAccount", "posting-account")]
    [InlineData("tax.set-rate", "category", "tax-category")]
    public void U47_the_setup_forms_have_pickers(string command, string field, string entity)
    {
        var fields = Arr(UiCommand(Shipped(), command)["fields"]).Select(Obj).ToDictionary(f => Str(f["path"]), StringComparer.Ordinal);

        Assert.Equal(entity, ReferenceOf(fields[field]["reference"]));
    }

    [Fact]
    public void U44_period_close_is_offered_with_labels_in_both_languages()
    {
        var close = UiCommand(Shipped(), "period.close");
        var labels = Obj(close["labels"]);

        Assert.Equal(("Close period", "Sulge periood"), (Str(labels["en"]), Str(labels["et"])));
        Assert.Contains("start", Arr(close["fields"]).Select(f => Str(Obj(f)["path"])));
    }
}
