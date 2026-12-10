using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec fx-payments-write-off FX30 (#372): the shipped distribution's contracts carry the new members, generated from the C#
/// records (design rule 5): <c>bankAmount</c> on both payment commands (optional money in the base currency), the
/// application's <c>writeOffRemainder</c>, the write-off setup on <c>payment-setup.set</c>, and the new command
/// <c>settlement.write-off</c> as an MCP tool with a provider-safe schema, in REST and in the UI metadata with en and et
/// labels, under scope <c>payment.post</c>. The checked-in <c>contracts/</c> files follow (<see cref="ContractDriftTests"/>).
/// </summary>
public sealed class FxPaymentWriteOffContractTests
{
    // With the scopes, as the shipped contracts are generated (ContractDriftTests): the UI metadata lists each command's scope.
    private static readonly Lazy<ContractSet> Contracts = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static JsonObject UiField(string command, string path)
    {
        var ui = Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == command)
            ?? throw new InvalidOperationException($"The shipped metadata has no command {command}.");
        return Arr(ui["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");
    }

    private static JsonObject ToolSchema(string command) =>
        (Contracts.Value.FindCommand(command) ?? throw new InvalidOperationException($"The distribution must ship {command}.")).ToolInputSchema();

    [Theory]
    [InlineData("payment.record-received")]
    [InlineData("payment.record-made")]
    public void FX30_both_payment_tools_take_an_optional_bank_amount_and_applications_that_can_write_off_the_rest(string command)
    {
        var schema = ToolSchema(command);
        var properties = Obj(schema["properties"]);

        Assert.True(properties.ContainsKey("bankAmount"), $"{command} must take bankAmount.");
        Assert.DoesNotContain("bankAmount", Strings(schema["required"]));
        var application = Obj(Obj(Obj(properties["applications"])["items"])["properties"]);
        Assert.Equal(new[] { "amount", "documentNo", "writeOffRemainder" }, application.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        ProviderSchema.AssertSafe(schema, Contracts.Value.FindCommand(command)!.ToolName);
    }

    [Theory]
    [InlineData("payment.record-received")]
    [InlineData("payment.record-made")]
    public void FX30_the_bank_amount_is_an_optional_money_field_in_the_base_currency_labelled_in_both_languages(string command)
    {
        var field = UiField(command, "bankAmount");

        Assert.Equal(("number", false), (Str(field["kind"]), Bool(field["required"])));
        Assert.True(field["money"] is JsonValue money && money.GetValue<bool>(), "bankAmount must be money.");
        Assert.Null(field["currencyField"]); // the base currency, not the payment's currency
        Assert.Equal(("Amount in account currency", "Summa konto valuutas"), (Str(field["labels"]!["en"]), Str(field["labels"]!["et"])));

        var flag = UiField(command, "applications[].writeOffRemainder");
        Assert.Equal(("Write off the rest", "Kanna jääk maha"), (Str(flag["labels"]!["en"]), Str(flag["labels"]!["et"])));
        Assert.False(Bool(flag["required"]));
    }

    [Fact]
    public void FX30_settlement_write_off_ships_as_a_tool_that_requires_the_item_the_date_and_a_reason()
    {
        var command = Contracts.Value.FindCommand("settlement.write-off");

        Assert.NotNull(command);
        Assert.Equal("settlement_write_off", command.ToolName);
        var schema = command.ToolInputSchema();
        Assert.Equal(new[] { "commandId", "documentNo", "postingDate", "reason" }, Obj(schema["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(new[] { "commandId", "documentNo", "postingDate", "reason" }, Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
        ProviderSchema.AssertSafe(schema, command.ToolName);
        Assert.Equal("open-item", Str(UiField("settlement.write-off", "documentNo")["reference"]));
        Assert.Equal(("Reason", "Põhjus"), (Str(UiField("settlement.write-off", "reason")["labels"]!["en"]), Str(UiField("settlement.write-off", "reason")["labels"]!["et"])));
    }

    [Fact]
    public void FX30_settlement_write_off_is_posted_under_payment_post()
    {
        Assert.Equal(NewDayScopes.PaymentPost, ScopeCatalog.Default.ScopeFor("settlement.write-off"));
        var ui = Arr(Metadata.Value["commands"]).Select(Obj).Single(c => Str(c["name"]) == "settlement.write-off");
        Assert.Equal(new[] { NewDayScopes.PaymentPost }, Strings(ui["scopes"]));
    }

    [Fact]
    public void FX30_the_payment_setup_tool_takes_the_write_off_tolerance_and_accounts()
    {
        var properties = Obj(ToolSchema("payment-setup.set")["properties"]);

        Assert.Equal(
            new[] { "commandId", "realizedGainsAccount", "realizedLossesAccount", "referenceScheme", "writeOffGainsAccount", "writeOffLossesAccount", "writeOffTolerance" },
            properties.Select(p => p.Key).Order(StringComparer.Ordinal).ToArray());
        Assert.True(UiField("payment-setup.set", "writeOffTolerance")["money"] is JsonValue money && money.GetValue<bool>(), "the tolerance is money in the base currency");
        Assert.Null(UiField("payment-setup.set", "writeOffTolerance")["currencyField"]);
    }
}
