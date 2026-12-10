using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/planning-extensions.md X1 on the shipped catalog (#549), no Docker: PX1 (the System page lists the four
/// planning decision rules, answered by the built-in rule, with no providers; composed by <see cref="SystemOverview"/>,
/// which <c>GET /system/modules</c> returns, erratum PXE16) and PX4 (the contracts generator emits the rules' request
/// and result schemas and lists the rules in the UI metadata, from which the reference's Decision rules page is
/// generated).
/// </summary>
public sealed class PlanningRulesContractTests
{
    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    /// <summary>The four slots and their titles (spec "Labels").</summary>
    public static TheoryData<string, string, string> Slots() => new()
    {
        { "planning.sourcing-choice", "Purchase vendor choice", "Hankija valik ostul" },
        { "planning.demand-order", "Demand priority", "Vajaduste järjekord" },
        { "planning.supply-order", "Stock and receipt order", "Varude ja laekumiste järjekord" },
        { "planning.lot-size", "Order quantity (lot size)", "Tellimiskogus (partii suurus)" },
    };

    private static readonly string[] SlotNames = ["planning.cut-candidate-order", "planning.demand-order", "planning.draft-order-join", "planning.lot-size", "planning.sourcing-choice", "planning.supply-order"];

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    // ==== PX1 =================================================================================================================

    [Fact]
    public void PX1_the_system_page_lists_the_four_planning_rules_built_in_with_no_providers()
    {
        // [SCENARIO] PX1: Demo OÜ, no binding record.
        var rules = DemoCompany().Rules.Where(r => r.Slot.StartsWith("planning.", StringComparison.Ordinal)).ToArray();

        Assert.Equal(SlotNames, rules.Select(r => r.Slot).Order(StringComparer.Ordinal));
        Assert.All(rules, r =>
        {
            Assert.Equal("planning", r.Module);
            Assert.Equal(RuleBindings.BuiltIn, r.Provider);
            Assert.Null(r.BindingVersion);
            Assert.False(r.ProviderMissing);
            Assert.Empty(r.Providers);
            Assert.False(string.IsNullOrWhiteSpace(r.Description.GetValueOrDefault("en")), $"{r.Slot} needs an English description.");
            Assert.False(string.IsNullOrWhiteSpace(r.Description.GetValueOrDefault("et")), $"{r.Slot} needs an Estonian description.");
        });
    }

    [Theory]
    [MemberData(nameof(Slots))]
    public void PX1_each_rule_has_the_spec_title_in_en_and_et_and_its_extension_point_is_provided(string slot, string en, string et)
    {
        // [SCENARIO] PX1 with the Labels table; rule-bindings §6: a rule's extension point is always Provided.
        var company = DemoCompany();
        var rule = Assert.Single(company.Rules, r => r.Slot == slot);

        Assert.Equal((en, et), (rule.Title["en"], rule.Title["et"]));
        Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == slot).Status);
    }

    [Fact]
    public void PX1_the_sourcing_rules_description_says_what_the_built_in_does()
    {
        // Labels: "Cheapest on-time vendor; if none is on time, the earliest arrival", et with "hankija" (errata PXE17, PXE22: the one description
        // the spec words; a final full stop is allowed).
        var rule = Assert.Single(DemoCompany().Rules, r => r.Slot == "planning.sourcing-choice");

        Assert.Equal("Cheapest on-time vendor; if none is on time, the earliest arrival", rule.Description["en"].TrimEnd('.'));
        Assert.Equal("Odavaim õigeaegne hankija; kui ükski pole õigeaegne, siis varaseim saabumine", rule.Description["et"].TrimEnd('.'));
    }

    [Theory]
    [MemberData(nameof(Slots))]
    public void PX1_the_catalog_knows_each_slot_as_a_chained_decision_rule_declared_by_planning(string slot, string en, string et)
    {
        _ = (en, et);
        var described = Catalog.Value.DescribeSlot(slot);

        Assert.NotNull(described);
        Assert.Equal((SlotMode.Chained, true), (described.Mode, described.IsRule));
        Assert.Empty(described.RuleProviders);
        var declared = Assert.Single(Catalog.Value.DecisionRules, r => r.Point.Code == slot);
        Assert.Equal("planning", declared.Module);
        Assert.Equal(slot + "-request", ContractNameAttribute.Of(declared.RequestType));
        Assert.Equal(slot + "-result", ContractNameAttribute.Of(declared.ResultType));
    }

    // ==== PX4 =================================================================================================================

    private static JsonObject Schemas() => Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);

    private static JsonObject UiRule(string slot) =>
        Arr(Contracts.Value.ToUiMetadata()["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {slot}.");

    [Theory]
    [MemberData(nameof(Slots))]
    public void PX4_the_generator_emits_each_rules_request_and_result_schema_and_lists_the_rule(string slot, string en, string et)
    {
        // [SCENARIO] PX4
        var schemas = Schemas();
        Assert.True(schemas.ContainsKey(slot + "-request"), $"No schema {slot}-request.");
        Assert.True(schemas.ContainsKey(slot + "-result"), $"No schema {slot}-result.");

        var rule = UiRule(slot);
        Assert.Equal("planning", Str(rule["module"]));
        Assert.Equal((en, et), (Str(Obj(rule["labels"])["en"]), Str(Obj(rule["labels"])["et"])));
        Assert.Equal(slot + "-request", Str(rule["request"]));
        Assert.Equal(slot + "-result", Str(rule["result"]));
        Assert.Empty(Arr(rule["providers"]));
    }

    [Fact]
    public void PX4_the_request_and_result_schemas_have_the_spec_members()
    {
        // [SCENARIO] PX4: the members of the records in "The slots", camelCase; decimals as numbers (RBE15).
        var schemas = Schemas();
        string[] Members(string name) => [.. Obj(Obj(schemas[name])["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

        Assert.Equal(["asOf", "candidates", "company", "cut", "itemNo", "locationCode", "neededOn"], Members("planning.sourcing-choice-request"));
        Assert.Equal(["candidate"], Members("planning.sourcing-choice-result"));
        Assert.Equal(["asOf", "company", "demands", "itemNo", "locationCode", "phase"], Members("planning.demand-order-request"));
        Assert.Equal(["order"], Members("planning.demand-order-result"));
        Assert.Equal(["asOf", "company", "itemNo", "locationCode", "supplies"], Members("planning.supply-order-request"));
        Assert.Equal(["order"], Members("planning.supply-order-result"));
        Assert.Equal(
            ["alternative", "changesOrder", "company", "cut", "dueDate", "itemMinimumQuantity", "itemNo", "itemOrderMultiple", "kind", "locationCode", "minimumQuantity", "orderMultiple", "outputPerBatch", "proposalId", "quantityBefore", "serial", "served", "sourcingMinimumQuantity", "sourcingOrderMultiple", "startOrOrderDate", "vendorId"],
            Members("planning.lot-size-request"));
        Assert.Equal(["batches", "quantity"], Members("planning.lot-size-result"));
        Assert.Contains("number", Types(Obj(Obj(Obj(schemas["planning.lot-size-result"])["properties"])["quantity"])["type"]));
    }

    [Fact]
    public void PX4_the_reference_decision_rules_page_lists_the_four_planning_rules()
    {
        // [SCENARIO] PX4: docs/system/reference/decision-rules.md, generated by tools/system-docs.py from the UI metadata.
        var page = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "docs", "system", "reference", "decision-rules.md"));

        Assert.DoesNotContain("No installed module declares a decision rule yet.", page, StringComparison.Ordinal);
        foreach (var slot in SlotNames)
        {
            Assert.Contains(slot, page, StringComparison.Ordinal);
            Assert.Contains(slot + "-request", page, StringComparison.Ordinal);
        }
    }
}
