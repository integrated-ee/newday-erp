using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// #468, the generic parts the purchase forms use (design rule 5: the rule reaches the forms through the contract, never a
/// hand-written copy in the web): <see cref="RequiredUnlessAttribute"/> states that an optional member must be filled
/// while none of the named members of its record has a value (<c>x-required-unless</c> in the schema, the field's
/// <c>requiredUnless</c>), and <see cref="HiddenItemMembersAttribute"/> hides members of a list's items in one command only
/// (<c>x-ui.hidden</c>), so a record shared by commands keeps them in the others. Misuse is a generation problem.
/// </summary>
public sealed class RequiredUnlessAndHiddenItemsTests
{
    private static JsonObject UiMetadata(IModule module) => ContractSet.Generate(ModuleCatalog.Build([module])).ToUiMetadata();

    private static JsonObject Field(JsonObject metadata, string command, string path) =>
        Arr(Arr(metadata["commands"]).Select(Obj).Single(c => Str(c["name"]) == command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"{command} has no field {path}.");

    private static bool Hidden(JsonObject field) => field["ui"] is JsonObject ui && ui["hidden"] is JsonValue hidden && hidden.GetValue<bool>();

    private static void AssertOneProblem(IModule module, params string[] mentions)
    {
        var problems = Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([module]))).Problems;
        Assert.True(
            problems.Any(p => mentions.All(m => p.Contains(m, StringComparison.Ordinal))),
            $"Expected a problem mentioning {string.Join(" and ", mentions)}; got:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    [Fact]
    public void RU1_required_unless_names_the_members_by_their_json_names_and_the_member_stays_optional()
    {
        var account = Field(UiMetadata(new RuModule()), "ru.post", "lines[].account");

        Assert.False(Bool(account["required"]), "the contract still takes the member absent");
        Assert.Equal(["matchNo", "chargeNo"], Arr(account["requiredUnless"]).Select(n => n!.GetValue<string>()).ToArray());
    }

    [Fact]
    public void RU2_a_member_without_the_rule_has_no_required_unless()
    {
        var description = Field(UiMetadata(new RuModule()), "ru.post", "lines[].description");

        Assert.False(description.ContainsKey("requiredUnless"));
    }

    [Fact]
    public void RU3_the_rule_is_not_in_the_mcp_tool_schema()
    {
        // Tool schemas are reduced to keywords every provider accepts; the x-* form keywords never reach them.
        var tool = ContractSet.Generate(ModuleCatalog.Build([new RuModule()])).FindCommand("ru.post")!.ToolInputSchema().ToJsonString();

        Assert.DoesNotContain("x-required-unless", tool, StringComparison.Ordinal);
    }

    [Fact]
    public void RU4_on_a_member_the_contract_requires_it_is_a_generation_problem() =>
        AssertOneProblem(new RuOneModule<RuRequiredUnlessOnRequired>(), "RuRequiredLine.Account", "[RequiredUnless]");

    [Fact]
    public void RU5_naming_a_member_the_record_does_not_have_is_a_generation_problem() =>
        AssertOneProblem(new RuOneModule<RuRequiredUnlessUnknown>(), "RuUnknownLine.Account", "'Nothing'");

    [Fact]
    public void HI1_hidden_item_members_are_hidden_in_that_command_only()
    {
        var metadata = UiMetadata(new RuModule());

        Assert.True(Hidden(Field(metadata, "ru.credit", "lines[].matchNo")), "ru.credit hides matchNo of its lines");
        Assert.False(Hidden(Field(metadata, "ru.credit", "lines[].chargeNo")), "only the named members are hidden");
        Assert.False(Hidden(Field(metadata, "ru.post", "lines[].matchNo")), "ru.post shares the line and keeps matchNo");
    }

    [Fact]
    public void HI2_naming_a_member_the_items_do_not_have_is_a_generation_problem() =>
        AssertOneProblem(new RuOneModule<RuHiddenUnknown>(), "RuHiddenUnknown.Lines", "'Nothing'");

    [Fact]
    public void HI3_on_a_member_that_is_not_a_list_of_records_is_a_generation_problem() =>
        AssertOneProblem(new RuOneModule<RuHiddenOnText>(), "RuHiddenOnText.Name", "[HiddenItemMembers]");

    [Fact]
    public void HI4_hiding_an_item_member_the_contract_requires_is_a_generation_problem() =>
        AssertOneProblem(new RuOneModule<RuHiddenRequired>(), "RuLine.Description", "[HiddenItemMembers]");

    [Theory]
    [InlineData("purchase.post-invoice")]
    [InlineData("purchase.post-standalone-credit-memo")]
    public void Issue468_the_purchase_line_account_is_required_unless_the_line_names_a_receipt_a_return_or_a_charge(string command)
    {
        // The handlers' rule (PurchaseInvoiceHandlers.CheckLineAccount): no account is needed on a line matched to a
        // receipt, crediting a return or charging a receipt, named by either member of each pair.
        var metadata = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata();
        var account = Field(metadata, command, "lines[].account");

        Assert.Equal(
            ["receiptNo", "receiptLineNo", "returnShipmentNo", "returnLineNo", "chargeReceiptNo", "chargeReceiptLineNo"],
            Arr(account["requiredUnless"]).Select(n => n!.GetValue<string>()).ToArray());
        Assert.False(Hidden(Field(metadata, command, "lines[].returnShipmentNo")), "a return is named on the form");
        Assert.False(Hidden(Field(metadata, command, "lines[].chargeReceiptNo")), "a charge is named on the form");
    }

    [Fact]
    public void Issue748_the_contract_billing_errors_are_marked_as_stored_errors()
    {
        var metadata = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata();
        var contract = Arr(metadata["records"]).Select(Obj).Single(r => Str(r["entity"]) == "contract");
        var problem = Arr(contract["fields"]).Select(Obj).Single(f => Str(f["name"]) == "billingProblem");
        var errors = Arr(problem["fields"]).Select(Obj).Single(f => Str(f["name"]) == "errors");

        Assert.Equal("object", Str(problem["type"]));
        Assert.True(Bool(Obj(errors["hints"])["storedErrors"]), "the record words each error from the catalogue, not as a table of codes");
    }

    /// <summary>The valid commands: two share <see cref="RuLine"/>; ru.credit hides its matchNo.</summary>
    private sealed class RuModule : IModule
    {
        public string Name => "ru";

        public void Register(IModuleBuilder builder) =>
            builder
                .Handle<RuPost>((_, _) => Decision.None)
                .Handle<RuCredit>((_, _) => Decision.None);
    }

    /// <summary>A module with one (broken) command, generated on its own.</summary>
    private sealed class RuOneModule<TCommand> : IModule
        where TCommand : Command
    {
        public string Name => "ru";

        public void Register(IModuleBuilder builder) => builder.Handle<TCommand>((_, _) => Decision.None);
    }
}

/// <summary>A line shared by two commands: the account is needed unless the line names a match or a charge.</summary>
public sealed record RuLine(
    string Description,
    [OptionalInContract, RequiredUnless(nameof(RuLine.MatchNo), nameof(RuLine.ChargeNo))] string? Account,
    string? MatchNo = null,
    string? ChargeNo = null);

[ContractName("ru.post")]
[Label("en", "Post")]
public sealed record RuPost(Guid CommandId, IReadOnlyList<RuLine> Lines) : Command(CommandId);

[ContractName("ru.credit")]
[Label("en", "Credit")]
public sealed record RuCredit(Guid CommandId, [HiddenItemMembers(nameof(RuLine.MatchNo))] IReadOnlyList<RuLine> Lines) : Command(CommandId);

/// <summary>[RequiredUnless] on a member the contract requires.</summary>
public sealed record RuRequiredLine([RequiredUnless(nameof(RuRequiredLine.MatchNo))] string Account, string? MatchNo = null);

[ContractName("ru.required-unless-on-required")]
public sealed record RuRequiredUnlessOnRequired(Guid CommandId, IReadOnlyList<RuRequiredLine> Lines) : Command(CommandId);

/// <summary>[RequiredUnless] naming a member the record does not have.</summary>
public sealed record RuUnknownLine([OptionalInContract, RequiredUnless("Nothing")] string? Account);

[ContractName("ru.required-unless-unknown")]
public sealed record RuRequiredUnlessUnknown(Guid CommandId, IReadOnlyList<RuUnknownLine> Lines) : Command(CommandId);

[ContractName("ru.hidden-unknown")]
public sealed record RuHiddenUnknown(Guid CommandId, [HiddenItemMembers("Nothing")] IReadOnlyList<RuLine> Lines) : Command(CommandId);

[ContractName("ru.hidden-on-text")]
public sealed record RuHiddenOnText(Guid CommandId, [HiddenItemMembers(nameof(RuLine.MatchNo))] string Name) : Command(CommandId);

[ContractName("ru.hidden-required")]
public sealed record RuHiddenRequired(Guid CommandId, [HiddenItemMembers(nameof(RuLine.Description))] IReadOnlyList<RuLine> Lines) : Command(CommandId);
