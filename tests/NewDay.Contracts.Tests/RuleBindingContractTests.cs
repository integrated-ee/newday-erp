using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/rule-bindings.md decision 17 and RB6 (#549): the contracts generator over the shipped catalog plus G-TOY
/// emits the rule's request and result schemas under their contract names and lists every decision rule with its
/// providers in the UI metadata (from which tools/system-docs.py renders the reference's Decision rules page); and
/// <c>rule-binding.set</c> is generated like any command (design rule 5), needing <c>setup.admin</c>. No Docker.
/// </summary>
public sealed class RuleBindingContractTests
{
    private static ModuleCatalog ShippedPlusToy() =>
        ModuleCatalog.Build([.. global::NewDay.Server.Distribution.Modules(), .. RuleToys.Modules(new RuleSpy())]);

    private static ContractSet Generate(ModuleCatalog catalog) =>
        ContractSet.Generate(catalog).WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor);

    private static JsonObject Schemas(ContractSet contracts) => Obj(Obj(contracts.ToOpenApi()["components"])["schemas"]);

    private static JsonObject Rule(JsonObject ui, string slot) =>
        Arr(ui["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == slot) ?? throw new Xunit.Sdk.XunitException($"No generated rule {slot}.");

    [Fact]
    public void RB6_the_generator_accepts_the_shipped_catalog_plus_G_TOY()
    {
        // [SCENARIO] RB6: "The generator's check passes."
        var contracts = Generate(ShippedPlusToy());

        Assert.NotNull(contracts.FindCommand("toy.quote"));
        Assert.NotNull(contracts.FindCommand("rule-binding.set"));
    }

    [Fact]
    public void RB6_the_request_schema_is_named_by_contract_and_has_company_and_customer()
    {
        // [SCENARIO] RB6
        var request = Obj(Schemas(Generate(ShippedPlusToy()))["toy.discount-request"]);

        Assert.Equal(["company", "customer"], Keys(request["properties"]));
        Assert.Equal(["company", "customer"], Strings(request["required"]).Order(StringComparer.Ordinal));
        Assert.Contains("string", Types(Obj(request["properties"]!["customer"])["type"]));
    }

    [Fact]
    public void RB6_the_result_schema_has_the_percent_as_a_number()
    {
        // [SCENARIO] RB6: "percent, a number" - decimals are "type": "number" as in every other generated schema
        // (erratum RBE15 ruling 1).
        var result = Obj(Schemas(Generate(ShippedPlusToy()))["toy.discount-result"]);

        Assert.Equal(["percent"], Keys(result["properties"]));
        var percent = Obj(result["properties"]!["percent"]);
        Assert.Equal(["number"], Types(percent["type"]));
    }

    [Fact]
    public void RB6_the_ui_metadata_lists_the_rule_with_its_schemas_and_three_providers_in_order()
    {
        // [SCENARIO] RB6: the source of the reference's Decision rules page.
        var rule = Rule(Generate(ShippedPlusToy()).ToUiMetadata(), "toy.discount");

        Assert.Equal("toy.pricing", Str(rule["module"]));
        Assert.Equal(("Customer discount", "Kliendi allahindlus"), (Str(Obj(rule["labels"])["en"]), Str(Obj(rule["labels"])["et"])));
        Assert.Equal("toy.discount-request", Str(rule["request"]));
        Assert.Equal("toy.discount-result", Str(rule["result"]));
        var providers = Arr(rule["providers"]).Select(Obj).ToArray();
        Assert.Equal(["toy.loyalty", "toy.flat-five", "toy.plus-five"], providers.Select(p => Str(p["name"])));
        Assert.Equal(["toy.loyalty", "toy.flat", "toy.flat"], providers.Select(p => Str(p["module"])));
        Assert.Equal("Flat 5 %", Str(Obj(providers[1]["labels"])["en"]));
    }

    [Fact]
    public void RB6_a_plain_chained_slot_is_not_listed_as_a_rule()
    {
        var ui = Generate(ShippedPlusToy()).ToUiMetadata();

        Assert.DoesNotContain(Arr(ui["rules"]).Select(Obj), r => Str(r["slot"]) == "toy.region");
        Assert.False(Schemas(Generate(ShippedPlusToy())).ContainsKey("toy.region"));
    }

    [Fact]
    public void RB6_adding_a_rule_changes_the_contract_version()
    {
        // A rule's schemas are part of the contracts: the version fingerprint must move when one is added.
        var shipped = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        var spy = new RuleSpy();
        var withRule = ContractSet.Generate(ModuleCatalog.Build([.. global::NewDay.Server.Distribution.Modules(), new PricingToyModule(spy)]));
        var withRuleAndProvider = ContractSet.Generate(ModuleCatalog.Build([.. global::NewDay.Server.Distribution.Modules(), new PricingToyModule(spy), new FlatToyModule(spy)]));

        Assert.NotEqual(shipped.Version, withRule.Version);
        Assert.NotEqual(withRule.Version, withRuleAndProvider.Version);
    }

    [Fact]
    public void The_shipped_ui_metadata_has_a_rules_list()
    {
        var ui = ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata();

        Assert.NotNull(Arr(ui["rules"]));
    }

    // ---- rule-binding.set ------------------------------------------------------------------------------------------

    [Fact]
    public void The_binding_command_is_generated_with_slot_and_provider_required_and_reason_optional()
    {
        var shipped = Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));
        var command = shipped.FindCommand("rule-binding.set");

        Assert.NotNull(command);
        Assert.Equal("rule_binding_set", command.ToolName);
        Assert.Equal(["commandId", "provider", "slot"], Strings(command.ToolInputSchema()["required"]).Order(StringComparer.Ordinal));
        Assert.Contains("reason", Keys(command.ToolInputSchema()["properties"]));
        var entry = Arr(shipped.ToUiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == "rule-binding.set");
        Assert.Equal([NewDay.Host.Identity.NewDayScopes.SetupAdmin], Strings(entry["scopes"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(entry["labels"])["et"])), "rule-binding.set needs an Estonian title.");
    }
}
