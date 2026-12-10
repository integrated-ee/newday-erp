using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/planning-extensions.md X3 PX45 on the shipped catalog (#549), no Docker: the System page
/// (<see cref="SystemOverview"/>, which <c>GET /system/modules</c> returns) lists six planning rules, each built-in, with
/// <c>planning.cut-candidate-order</c> among them; the contracts generator emits its request and result schemas and
/// lists it in the UI metadata; the sourcing and lot-size request schemas have the nullable <c>cut</c> member. PX1 and
/// PX4 in <see cref="PlanningRulesContractTests"/> cover the reference page through their slot list (PX46's allowed edit).
/// </summary>
public sealed class PlanningCutRuleContractTests
{
    private const string Slot = "planning.cut-candidate-order";

    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    private static JsonObject Schemas() => Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);

    private static string[] Members(JsonObject schema) => [.. Obj(schema["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

    [Fact]
    public void PX45_the_system_page_lists_five_planning_rules_each_built_in_with_the_cut_rule_among_them()
    {
        // [SCENARIO] PX45: Demo OÜ, no binding record.
        var rules = DemoCompany().Rules.Where(r => r.Slot.StartsWith("planning.", StringComparison.Ordinal)).ToArray();

        Assert.Equal(
            ["planning.cut-candidate-order", "planning.demand-order", "planning.draft-order-join", "planning.lot-size", "planning.sourcing-choice", "planning.supply-order"],
            rules.Select(r => r.Slot).Order(StringComparer.Ordinal));
        Assert.All(rules, r => Assert.Equal((RuleBindings.BuiltIn, (int?)null, false), (r.Provider, r.BindingVersion, r.ProviderMissing)));
    }

    [Fact]
    public void PX45_the_cut_rule_has_the_spec_title_and_a_description_in_en_and_et_and_its_point_is_provided()
    {
        // [SCENARIO] PX45 with the Labels table: "Coil choice for cutting" / "Rulli valik lõikamisel".
        var company = DemoCompany();
        var rule = Assert.Single(company.Rules, r => r.Slot == Slot);

        Assert.Equal("planning", rule.Module);
        Assert.Equal(("Coil choice for cutting", "Rulli valik lõikamisel"), (rule.Title["en"], rule.Title["et"]));
        Assert.False(string.IsNullOrWhiteSpace(rule.Description.GetValueOrDefault("en")), "The cut rule needs an English description.");
        Assert.False(string.IsNullOrWhiteSpace(rule.Description.GetValueOrDefault("et")), "The cut rule needs an Estonian description.");
        Assert.Empty(rule.Providers);
        Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == Slot).Status);
    }

    [Fact]
    public void PX45_the_catalog_knows_the_cut_slot_as_a_chained_decision_rule_declared_by_planning()
    {
        var described = Catalog.Value.DescribeSlot(Slot);

        Assert.NotNull(described);
        Assert.Equal((SlotMode.Chained, true), (described.Mode, described.IsRule));
        Assert.Empty(described.RuleProviders);
        var declared = Assert.Single(Catalog.Value.DecisionRules, r => r.Point.Code == Slot);
        Assert.Equal("planning", declared.Module);
        Assert.Equal(Slot + "-request", ContractNameAttribute.Of(declared.RequestType));
        Assert.Equal(Slot + "-result", ContractNameAttribute.Of(declared.ResultType));
        Assert.Equal(6, Catalog.Value.DecisionRules.Count(r => r.Module == "planning"));
    }

    [Fact]
    public void PX45_the_generator_emits_the_cut_request_and_result_schemas_with_the_spec_members()
    {
        // [SCENARIO] PX45: the records of "The slots" (X3), camelCase members; enum wire values as the spec comments (kebab-case).
        var schemas = Schemas();
        Assert.True(schemas.ContainsKey(Slot + "-request"), $"No schema {Slot}-request.");
        Assert.True(schemas.ContainsKey(Slot + "-result"), $"No schema {Slot}-result.");
        var request = Obj(schemas[Slot + "-request"]);

        Assert.Equal(
            ["asOf", "candidates", "company", "document", "itemNo", "kind", "lineNo", "locationCode", "neededOn", "remaining", "stage"],
            Members(request));
        Assert.Equal(["coils", "new-supply"], Arr(Obj(Obj(request["properties"])["stage"])["enum"]).Select(Str));
        var entry = Obj(Obj(Obj(request["properties"])["candidates"])["items"]);
        Assert.Equal(
            ["alternative", "availableLength", "availableOn", "class", "coil", "coils", "costPerUnit", "cutStart", "inputItemNo", "lineNo", "lot", "materialCost", "offer", "orderNo", "outputPerBatch", "pieceLength", "proposalId", "source", "supplyRank", "width"],
            Members(entry));
        Assert.Equal(
            ["lot", "new-production", "new-purchase", "own-receipt", "planned-supply", "receipt"],
            Arr(Obj(Obj(entry["properties"])["source"])["enum"]).Select(Str).Order(StringComparer.Ordinal));
        Assert.Contains("null", Types(Obj(Obj(entry["properties"])["supplyRank"])["type"]));
        Assert.Equal(["order"], Members(Obj(schemas[Slot + "-result"])));
    }

    [Fact]
    public void PX45_the_sourcing_and_lot_size_requests_have_a_nullable_cut_member_with_the_spec_fields()
    {
        // [SCENARIO] PX45: "The sourcing and lot-size request schemas have the nullable cut member."
        var schemas = Schemas();
        var sourcingCut = Obj(Obj(Obj(schemas["planning.sourcing-choice-request"])["properties"])["cut"]);
        var lotCut = Obj(Obj(Obj(schemas["planning.lot-size-request"])["properties"])["cut"]);

        Assert.Equal(["null", "object"], Types(sourcingCut["type"]).Order(StringComparer.Ordinal));
        Assert.Equal(["null", "object"], Types(lotCut["type"]).Order(StringComparer.Ordinal));
        Assert.Equal(["alternative", "costPerUnit", "cutItemNo"], Members(sourcingCut));
        Assert.Equal(["coilLength", "cutBatches", "floor", "pieceLength"], Members(lotCut));
    }

    [Fact]
    public void PX45_the_ui_metadata_lists_the_cut_rule_with_its_titles_and_contracts()
    {
        var rule = Arr(Contracts.Value.ToUiMetadata()["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == Slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {Slot}.");

        Assert.Equal("planning", Str(rule["module"]));
        Assert.Equal(("Coil choice for cutting", "Rulli valik lõikamisel"), (Str(Obj(rule["labels"])["en"]), Str(Obj(rule["labels"])["et"])));
        Assert.Equal(Slot + "-request", Str(rule["request"]));
        Assert.Equal(Slot + "-result", Str(rule["result"]));
        Assert.Empty(Arr(rule["providers"]));
    }
}
