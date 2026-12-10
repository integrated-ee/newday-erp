using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/invoice-line-person-names.md on the shipped catalog, no Docker:
/// <list type="bullet">
/// <item>IL19f: generated forms never show <c>lines[].personText</c> (<c>[Hidden]</c>) on <c>sales.post-invoice</c>, the
/// standalone credit memo and the quote forms;</item>
/// <item>IL23: the System page lists the decision rule <c>projects.invoice-line-text</c> of module <c>projects</c>, built-in,
/// with the spec's titles; the generator emits its request and result schemas and the reference page lists it.</item>
/// </list>
/// </summary>
public sealed class InvoiceLinePersonContractTests
{
    private const string Slot = "projects.invoice-line-text";

    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static CommandContract Command(string name) =>
        Contracts.Value.FindCommand(name) ?? throw new Xunit.Sdk.XunitException($"The distribution must ship {name}.");

    // ==== IL19f =============================================================================================================

    [Theory]
    [InlineData("sales.post-invoice")]
    [InlineData("sales.post-standalone-credit-memo")]
    [InlineData("sales.create-quote")]
    [InlineData("sales.update-quote")]
    public void IL19f_the_person_text_of_a_line_is_hidden_in_generated_forms(string command)
    {
        // [SCENARIO] IL19f
        var field = Assert.Single(Command(command).Fields, f => f.Path == "lines[].personText");

        Assert.True(field.Ui?.Hidden, $"{command} lines[].personText must carry ui.hidden.");
        Assert.False(field.Required);
        Assert.Equal(("Text with the person's name", "Tekst isiku nimega"), (field.Labels.GetValueOrDefault("en"), field.Labels.GetValueOrDefault("et")));
    }

    [Fact]
    public void IL19f_the_description_of_a_line_stays_visible()
    {
        var description = Assert.Single(Command("sales.post-invoice").Fields, f => f.Path == "lines[].description");

        Assert.False(description.Ui?.Hidden ?? false);
    }

    // ==== IL23 ==============================================================================================================

    private static SystemCompanyInfo DemoCompany() =>
        SystemOverview.Build(Core, Catalog.Value, new CompanyCountryPacks("EE", []), []).Company!;

    [Fact]
    public void IL23_the_system_page_lists_the_invoice_line_text_rule_built_in_in_module_projects()
    {
        // [SCENARIO] IL23
        var company = DemoCompany();
        var rule = Assert.Single(company.Rules, r => r.Slot == Slot);

        Assert.Equal(("projects", RuleBindings.BuiltIn), (rule.Module, rule.Provider));
        Assert.Null(rule.BindingVersion);
        Assert.False(rule.ProviderMissing);
        Assert.Empty(rule.Providers);
        Assert.Equal(("Invoice line text", "Arve rea tekst"), (rule.Title["en"], rule.Title["et"]));
        Assert.Equal("what a time or expense line of a project invoice says", rule.Description["en"].TrimEnd('.'), ignoreCase: true);
        Assert.Equal("mida projekti arve aja- või kulurida ütleb", rule.Description["et"].TrimEnd('.'), ignoreCase: true);
        Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == Slot).Status);
    }

    [Fact]
    public void IL23_the_catalog_knows_the_slot_as_a_chained_decision_rule_declared_by_projects()
    {
        var described = Catalog.Value.DescribeSlot(Slot);

        Assert.NotNull(described);
        Assert.Equal((SlotMode.Chained, true), (described.Mode, described.IsRule));
        var declared = Assert.Single(Catalog.Value.DecisionRules, r => r.Point.Code == Slot);
        Assert.Equal("projects", declared.Module);
        Assert.Equal(Slot + "-request", ContractNameAttribute.Of(declared.RequestType));
        Assert.Equal(Slot + "-result", ContractNameAttribute.Of(declared.ResultType));
    }

    [Fact]
    public void IL23_the_generator_emits_the_request_and_result_schemas_with_the_spec_members_and_lists_the_rule()
    {
        // [SCENARIO] IL23
        var schemas = Obj(Obj(Contracts.Value.ToOpenApi()["components"])["schemas"]);
        string[] Members(string name) => [.. Obj(Obj(schemas[name])["properties"]).Select(p => p.Key).Order(StringComparer.Ordinal)];

        Assert.Equal(
            ["company", "date", "description", "kind", "person", "projectCode", "resourceId", "resourceName", "roleCode", "roleName"],
            Members(Slot + "-request"));
        Assert.Equal(["personText", "text"], Members(Slot + "-result"));

        var rule = Arr(Contracts.Value.ToUiMetadata()["rules"]).Select(Obj).SingleOrDefault(r => Str(r["slot"]) == Slot)
            ?? throw new Xunit.Sdk.XunitException($"No generated rule {Slot}.");
        Assert.Equal("projects", Str(rule["module"]));
        Assert.Equal(Slot + "-request", Str(rule["request"]));
        Assert.Equal(Slot + "-result", Str(rule["result"]));
    }

    [Fact]
    public void IL23_the_reference_decision_rules_page_lists_the_rule()
    {
        // docs/system/reference/decision-rules.md is generated by tools/system-docs.py from the UI metadata.
        var page = File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "docs", "system", "reference", "decision-rules.md"));

        Assert.Contains(Slot + "-request", page, StringComparison.Ordinal);
        Assert.Contains(Slot + "-result", page, StringComparison.Ordinal);
    }
}
