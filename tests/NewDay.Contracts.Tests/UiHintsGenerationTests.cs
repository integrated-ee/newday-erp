using System.Text.Json.Nodes;
using NewDay.Contracts.Tests.Toy;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/ui-hints.md UH1–UH14 (#199): UI hints come from attributes on the command records and are
/// generated into the schema (<c>x-*</c>) and the UI metadata; the web adapter then reads them instead of guessing
/// from names. One definition (design rule 5): what the form shows is what the record says.
/// </summary>
public sealed class UiHintsGenerationTests
{
    private static JsonObject UiMetadata() =>
        ContractSet.Generate(ModuleCatalog.Build([new UiHintsModule()])).ToUiMetadata();

    private static JsonObject Command(string name) =>
        Arr(UiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == name);

    private static JsonObject Field(string command, string path) =>
        Arr(Command(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");

    private static JsonObject SchemaMember(string command, string member)
    {
        var schema = Obj(Command(command)["schema"]);
        return Obj(Obj(schema["properties"])[member]);
    }

    private static JsonObject LineSchemaMember(string command, string lines, string member)
    {
        var items = Obj(SchemaMember(command, lines)["items"]);
        return Obj(Obj(items["properties"])[member]);
    }

    private static IReadOnlyList<string> Problems(IModule module) =>
        Assert.Throws<ContractGenerationException>(() => ContractSet.Generate(ModuleCatalog.Build([module]))).Problems;

    private static void AssertOneProblem(IModule module, params string[] mentions)
    {
        var problems = Problems(module);
        Assert.True(
            problems.Any(p => mentions.All(m => p.Contains(m, StringComparison.Ordinal))),
            $"Expected a problem mentioning {string.Join(" and ", mentions)}; got:{Environment.NewLine}{string.Join(Environment.NewLine, problems)}");
    }

    private static string VersionOf(IModule module) => ContractSet.Generate(ModuleCatalog.Build([module])).Version;

    // ---------------------------------------------------------------- money

    [Fact]
    public void UH1_money_with_a_currency_field_is_generated_on_the_field_and_in_the_schema()
    {
        // [SCENARIO] UH1: [Money("currency")] on a decimal. The client shows an amount with its currency; before #199 the
        // server sent kind "number" only and the web app learned "money" from a hand-written view hint.
        var amount = Field("uh.record-payment", "amount");
        Assert.Equal("number", Str(amount["kind"]));
        Assert.Equal(2, amount["scale"]!.GetValue<int>());
        Assert.True(Bool(amount["money"]), "amount carries [Money(\"currency\")]: the field must say money: true.");
        Assert.Equal("currency", Str(amount["currencyField"]));

        var schema = SchemaMember("uh.record-payment", "amount");
        Assert.True(Bool(schema["x-money"]));
        Assert.Equal("currency", Str(schema["x-currency-field"]));
    }

    [Fact]
    public void UH1_a_line_amount_names_the_commands_currency_field()
    {
        // [SCENARIO] UH1: lines[].unitPrice is in the invoice currency, a member of the command (not of the line).
        var unitPrice = Field("uh.record-payment", "lines[].unitPrice");
        Assert.Equal("number", Str(unitPrice["kind"]));
        Assert.Equal(6, unitPrice["scale"]!.GetValue<int>());
        Assert.True(Bool(unitPrice["money"]));
        Assert.Equal("currency", Str(unitPrice["currencyField"]));

        var schema = LineSchemaMember("uh.record-payment", "lines", "unitPrice");
        Assert.True(Bool(schema["x-money"]));
        Assert.Equal("currency", Str(schema["x-currency-field"]));

        var quantity = Field("uh.record-payment", "lines[].quantity");
        Assert.Null(quantity["money"]);
    }

    [Fact]
    public void UH2_money_in_the_base_currency_has_no_currency_field_and_a_plain_decimal_has_no_money()
    {
        // [SCENARIO] UH2: [Money] without a field is the company's base currency; a decimal without [Money] stays a decimal.
        var fee = Field("uh.record-payment", "fee");
        Assert.True(Bool(fee["money"]));
        Assert.False(fee.ContainsKey("currencyField"), "[Money] without a currency field must not write a currencyField key.");
        Assert.False(SchemaMember("uh.record-payment", "fee").ContainsKey("x-currency-field"));

        var rate = Field("uh.record-payment", "rate");
        Assert.Equal("number", Str(rate["kind"]));
        Assert.False(rate.ContainsKey("money"), "A decimal without [Money] must not be money.");
        Assert.False(rate.ContainsKey("currencyField"));
        Assert.False(rate.ContainsKey("ui"));
        Assert.False(SchemaMember("uh.record-payment", "rate").ContainsKey("x-money"));
    }

    [Fact]
    public void UH3_money_on_an_int_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhMoneyOnInt>(), "UhMoneyOnInt.Count", "[Money]");

    [Fact]
    public void UH3_money_naming_a_currency_field_the_record_does_not_have_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhMoneyUnknownCurrency>(), "UhMoneyUnknownCurrency.Amount", "[Money]", "curr");

    [Fact]
    public void UH3_money_naming_a_currency_field_that_is_not_text_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhMoneyCurrencyNotText>(), "UhMoneyCurrencyNotText.Amount", "[Money]", "rate");

    [Fact]
    public void UH3_money_on_a_shared_line_naming_a_currency_field_no_using_command_has_is_a_generation_problem()
    {
        // [SCENARIO] UH3 (review): "currncy" is on neither the line nor any command using it; without the check the
        // generated field would name a currency the form cannot find and fall back to the company currency.
        AssertOneProblem(new UhSharedTypoModule(), "UhSharedTypoLine.Price", "[Money]", "currncy");
    }

    // ---------------------------------------------------------------- UI hints: group, importance, widget, hidden

    [Fact]
    public void UH4_group_importance_widget_and_hidden_become_the_fields_ui_and_the_schemas_x_ui()
    {
        // [SCENARIO] UH4: the layout algorithm orders by importance, sections by group and picks the preferred widget;
        // until now the server never sent them for commands, so every generated form was one flat section.
        var expected = new Dictionary<string, JsonObject>
        {
            ["amount"] = new() { ["group"] = "payment", ["importance"] = "primary" },
            ["bankAccount"] = new() { ["group"] = "payment", ["widget"] = "lookup" },
            ["note"] = new() { ["group"] = "notes", ["importance"] = "tertiary", ["widget"] = "text" },
            ["channel"] = new() { ["hidden"] = true },
        };

        foreach (var (path, ui) in expected)
        {
            var field = Field("uh.record-payment", path);
            Assert.True(JsonNode.DeepEquals(ui, field["ui"]), $"{path}.ui: expected {ui.ToJsonString()}, got {field["ui"]?.ToJsonString() ?? "nothing"}");
            Assert.True(
                JsonNode.DeepEquals(ui, SchemaMember("uh.record-payment", path)["x-ui"]),
                $"{path}: the schema's x-ui must equal the field's ui, got {SchemaMember("uh.record-payment", path)["x-ui"]?.ToJsonString() ?? "nothing"}");
        }

        Assert.False(Field("uh.record-payment", "currency").ContainsKey("ui"), "A member without hints has no ui key.");
        Assert.False(SchemaMember("uh.record-payment", "currency").ContainsKey("x-ui"));
    }

    [Fact]
    public void UH5_the_commands_groups_follow_their_first_member_with_labels_per_language()
    {
        // [SCENARIO] UH5: "notes" is declared first on the record but first used after "payment"; reflection does not
        // promise attribute order, so the order is the members'. Labels per language, English first.
        var expected = JsonNode.Parse("""
            [
              { "id": "payment", "labels": { "en": "Payment", "et": "Makse" } },
              { "id": "notes", "labels": { "en": "Notes" } }
            ]
            """);
        var command = Command("uh.record-payment");
        Assert.True(JsonNode.DeepEquals(expected, command["groups"]), $"groups: {command["groups"]?.ToJsonString() ?? "nothing"}");
        Assert.True(JsonNode.DeepEquals(expected, Obj(command["schema"])["x-groups"]), $"x-groups: {Obj(command["schema"])["x-groups"]?.ToJsonString() ?? "nothing"}");
    }

    [Fact]
    public void UH5_a_command_without_groups_has_no_groups_key()
    {
        var command = Command("uh.create");
        Assert.False(command.ContainsKey("groups"));
        Assert.False(Obj(command["schema"]).ContainsKey("x-groups"));
    }

    [Fact]
    public void UH6_a_group_the_record_does_not_declare_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhGroupUndeclared>(), "UhGroupUndeclared.Name", "[FieldGroup]", "terms");

    [Fact]
    public void UH6_a_declared_group_no_member_uses_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhGroupUnused>(), "UhGroupUnused", "spare");

    [Fact]
    public void UH6_a_group_without_an_english_label_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhGroupNoEnglish>(), "UhGroupNoEnglish", "payment");

    [Fact]
    public void UH6_a_group_on_a_member_of_a_line_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhGroupOnLine>(), "UhGroupedLine.Text", "[FieldGroup]");

    [Theory]
    [InlineData("Payment")]
    [InlineData("payment terms")]
    [InlineData("1st")]
    [InlineData("")]
    public void UH6_a_group_id_that_is_not_lowercase_kebab_case_is_refused_by_the_attribute(string id)
    {
        Assert.Throws<ArgumentException>(() => new FieldGroupAttribute(id));
        Assert.Throws<ArgumentException>(() => new GroupLabelAttribute(id, "en", "Payment"));
    }

    [Theory]
    [InlineData(typeof(UhWidgetDateOnString), "UhWidgetDateOnString.Name")]
    [InlineData(typeof(UhWidgetMoneyOnInt), "UhWidgetMoneyOnInt.Count")]
    [InlineData(typeof(UhWidgetGridOnString), "UhWidgetGridOnString.Name")]
    [InlineData(typeof(UhWidgetLookupOnPlainString), "UhWidgetLookupOnPlainString.Name")]
    [InlineData(typeof(UhWidgetNumberOnList), "UhWidgetNumberOnList.Lines")]
    public void UH7_a_widget_that_cannot_show_the_member_is_a_generation_problem(Type command, string member)
    {
        // [SCENARIO] UH7: the web layout silently falls back to the default widget for an incompatible hint, so a wrong
        // attribute would never be noticed; generation refuses it instead.
        var module = (IModule)Activator.CreateInstance(typeof(UhOneModule<>).MakeGenericType(command))!;
        AssertOneProblem(module, member, "[Widget]");
    }

    [Fact]
    public void UH7_every_compatible_widget_generates_with_its_kebab_case_name()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new UhOneModule<UhWidgetsCompatible>()])).ToUiMetadata();
        var fields = Arr(Arr(contracts["commands"]).Select(Obj).Single()["fields"]).Select(Obj).ToDictionary(f => Str(f["path"]));
        var expected = new Dictionary<string, string>
        {
            ["price"] = "number",
            ["count"] = "number",
            ["choice"] = "lookup",
            ["flag"] = "lookup",
            ["customerCode"] = "lookup",
            ["amount"] = "money",
            ["day"] = "date",
            ["lines"] = "grid",
            ["name"] = "text",
        };
        foreach (var (path, widget) in expected)
        {
            Assert.Equal(widget, Str(Obj(fields[path]["ui"])["widget"]));
        }
    }

    [Fact]
    public void UH7_an_undefined_widget_is_refused_by_the_attribute() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new WidgetAttribute((FieldWidget)99));

    // ---------------------------------------------------------------- new ids

    [Fact]
    public void UH8_new_id_marks_the_created_records_id_and_nothing_else()
    {
        // [SCENARIO] UH8: the client draws the new payment's id per intent, like commandId; before #199 it guessed this
        // from "<entity>.create" + "<entity>Id", which missed every other command shape.
        var paymentId = Field("uh.record-payment", "paymentId");
        Assert.Equal("uuid", Str(paymentId["kind"]));
        Assert.True(Bool(paymentId["newId"]));
        Assert.False(paymentId.ContainsKey("reference"));
        Assert.True(Bool(SchemaMember("uh.record-payment", "paymentId")["x-new-id"]));

        var customerId = Field("uh.record-payment", "customerId");
        Assert.False(customerId.ContainsKey("newId"), "A referenced id is an existing record, never a new id.");
        Assert.Equal("customer", Str(customerId["reference"]));
    }

    [Fact]
    public void UH8_a_create_command_without_new_id_gets_none_by_its_name()
    {
        // [SCENARIO] UH8: "uh.create" with a Guid "uhId": the old name rule would have hidden it; the generator must not
        // move the guess to the server.
        Assert.False(Field("uh.create", "uhId").ContainsKey("newId"));
        Assert.False(SchemaMember("uh.create", "uhId").ContainsKey("x-new-id"));
    }

    [Fact]
    public void UH9_new_id_on_a_string_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhNewIdOnString>(), "UhNewIdOnString.Code", "[NewId]");

    [Fact]
    public void UH9_new_id_with_a_reference_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhNewIdWithReference>(), "UhNewIdWithReference.CustomerId", "[NewId]");

    // ---------------------------------------------------------------- keywords, references, hidden, version, shape

    [Fact]
    public void UH10_a_create_command_without_keywords_gets_no_keywords()
    {
        // [SCENARIO] UH10: "new"/"uus" for create commands came from a name guess in the adapter; they now come only from
        // [Keywords] on the record, and the generator does not invent them either.
        Assert.False(Command("uh.create").ContainsKey("keywords"));
    }

    [Fact]
    public void UH11_a_reference_is_generated_as_before()
    {
        Assert.Equal("bank-account", Str(Field("uh.record-payment", "bankAccount")["reference"]));
        Assert.Equal("bank-account", Str(SchemaMember("uh.record-payment", "bankAccount")["x-reference"]));
    }

    [Fact]
    public void UH12_hidden_on_a_required_member_is_a_generation_problem() =>
        AssertOneProblem(new UhOneModule<UhHiddenRequired>(), "UhHiddenRequired.Channel", "[Hidden]");

    [Fact]
    public void UH13_changing_only_a_hint_changes_the_version()
    {
        // [SCENARIO] UH13: clients cache the metadata by version; a hint change must reach them.
        Assert.NotEqual(VersionOf(new VersionModule<RenameV1>()), VersionOf(new VersionModule<RenameTertiary>()));
        Assert.NotEqual(VersionOf(new VersionModule<RenameGroupA>()), VersionOf(new VersionModule<RenameGroupB>()));
    }

    [Fact]
    public void UH14_commands_without_hints_keep_their_shape()
    {
        // [SCENARIO] UH14: only set keys are written; the toy module carries no hint attribute.
        var metadata = ToyHost.ToyContracts().ToUiMetadata();
        foreach (var command in Arr(metadata["commands"]).Select(Obj))
        {
            Assert.False(command.ContainsKey("groups"), $"{Str(command["name"])} has no groups.");
            foreach (var field in Arr(command["fields"]).Select(Obj))
            {
                foreach (var key in new[] { "money", "currencyField", "ui", "newId" })
                {
                    Assert.False(field.ContainsKey(key), $"{Str(command["name"])} {Str(field["path"])} must not have '{key}'.");
                }
            }
        }
    }

    [Fact]
    public void The_mcp_tool_schemas_carry_none_of_the_ui_keywords()
    {
        // Tool schemas are reduced to keywords every provider accepts (McpToolSchema); x-* UI keywords never reach them.
        var tool = ContractSet.Generate(ModuleCatalog.Build([new UiHintsModule()])).FindCommand("uh.record-payment")!.ToolInputSchema().ToJsonString();
        foreach (var keyword in new[] { "x-money", "x-currency-field", "x-ui", "x-new-id", "x-groups" })
        {
            Assert.DoesNotContain(keyword, tool, StringComparison.Ordinal);
        }
    }
}
