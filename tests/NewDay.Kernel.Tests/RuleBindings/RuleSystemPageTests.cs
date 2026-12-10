using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md §6 System page (RB80–RB82): <see cref="SystemCompanyInfo.Rules"/> composed by
/// <see cref="SystemOverview.Build(SystemCoreInfo, ModuleCatalog, CompanyCountryPacks?, IReadOnlyCollection{RuleBindingVersion}, bool)"/>
/// from the catalog and the company's binding records. Pure; no Docker. The host's loader and <c>GET /system/modules</c>
/// are in NewDay.Host.Tests (RuleBindingHostTests).
/// </summary>
public sealed class RuleSystemPageTests
{
    private static readonly SystemCoreInfo Core = new("1.0.0", "3f2a9c1", 9, "sha256:0123456789abcdef");

    private static readonly CompanyCountryPacks Company = new("XL", []);

    private static ModuleCatalog GToy() => ModuleCatalog.Build(RuleToys.Modules(new RuleSpy()));

    private static ModuleCatalog WithoutFlat()
    {
        var spy = new RuleSpy();
        return ModuleCatalog.Build([new PricingToyModule(spy), new LoyaltyToyModule(spy), new RegionToyModule(spy)]);
    }

    private static SystemCompanyRule Rule(ModuleCatalog catalog, params RuleBindingVersion[] bindings) =>
        Assert.Single(SystemOverview.Build(Core, catalog, Company, bindings).Company!.Rules, r => r.Slot != "numbering.series");

    [Fact]
    public void RB80_company_A_shows_the_bound_provider_its_version_and_every_provider_in_order()
    {
        // [SCENARIO] RB80 (A)
        var rule = Rule(GToy(), new RuleBindingVersion("toy.discount", "toy.flat-five", 1));

        Assert.Equal(("toy.discount", "toy.pricing"), (rule.Slot, rule.Module));
        Assert.Equal(RuleToys.T("Customer discount", "Kliendi allahindlus"), rule.Title);
        Assert.Equal(("toy.flat-five", (long?)1L, false), (rule.Provider, rule.BindingVersion, rule.ProviderMissing));
        Assert.Equal(
            ["toy.loyalty/toy.loyalty", "toy.flat-five/toy.flat", "toy.plus-five/toy.flat"],
            rule.Providers.Select(p => p.Name + "/" + p.Module));
        Assert.Equal(RuleToys.T("Flat 5 %", "Kindel 5 %"), rule.Providers[1].Title);
        Assert.Equal("en,et", string.Join(",", rule.Providers[0].Description.Keys.Order(StringComparer.Ordinal)));
    }

    [Fact]
    public void RB80_company_B_without_a_record_shows_built_in_and_no_version()
    {
        // [SCENARIO] RB80 (B)
        var rule = Rule(GToy());

        Assert.Equal((RuleBindings.BuiltIn, (long?)null, false), (rule.Provider, rule.BindingVersion, rule.ProviderMissing));
        Assert.Equal(3, rule.Providers.Count);
    }

    [Fact]
    public void RB80_the_existing_overload_without_bindings_lists_the_rules_as_built_in()
    {
        var company = SystemOverview.Build(Core, GToy(), Company).Company!;

        var rule = Assert.Single(company.Rules, r => r.Slot != "numbering.series");
        Assert.Equal((RuleBindings.BuiltIn, (long?)null), (rule.Provider, rule.BindingVersion));
    }

    [Fact]
    public void RB80_a_binding_back_to_built_in_shows_built_in_with_its_version()
    {
        var rule = Rule(GToy(), new RuleBindingVersion("toy.discount", RuleBindings.BuiltIn, 2));

        Assert.Equal((RuleBindings.BuiltIn, (long?)2L, false), (rule.Provider, rule.BindingVersion, rule.ProviderMissing));
    }

    [Fact]
    public void RB80_a_rules_extension_point_is_always_provided_because_the_built_in_rule_counts()
    {
        // §6: even with no provider module installed.
        var catalog = ModuleCatalog.Build([new PricingToyModule(new RuleSpy())]);

        var company = SystemOverview.Build(Core, catalog, Company, []).Company!;

        Assert.Equal(SystemPointStatus.Provided, Assert.Single(company.ExtensionPoints, p => p.Point == "toy.discount").Status);
        var rule = Assert.Single(company.Rules, r => r.Slot != "numbering.series");
        Assert.Empty(rule.Providers);
    }

    [Fact]
    public void RB80_bindings_of_slots_that_are_not_rules_are_not_listed()
    {
        var rules = SystemOverview.Build(Core, GToy(), Company, [new RuleBindingVersion("toy.discount", "toy.loyalty", 3), new RuleBindingVersion("acme.gone", "acme.x", 1)]).Company!.Rules;

        var rule = Assert.Single(rules, r => r.Slot != "numbering.series");
        Assert.Equal(("toy.loyalty", (long?)3L), (rule.Provider, rule.BindingVersion));
    }

    [Fact]
    public void RB81_a_bound_provider_that_is_not_installed_is_flagged()
    {
        // [SCENARIO] RB81
        var rule = Rule(WithoutFlat(), new RuleBindingVersion("toy.discount", "toy.flat-five", 1));

        Assert.Equal(("toy.flat-five", true), (rule.Provider, rule.ProviderMissing));
        Assert.Equal(["toy.loyalty"], rule.Providers.Select(p => p.Name));
    }

    [Fact]
    public void RB82_the_same_inputs_give_a_byte_identical_answer_with_no_time_in_it()
    {
        // [SCENARIO] RB82: bindings in any order.
        RuleBindingVersion[] bindings = [new("toy.discount", "toy.flat-five", 1), new("acme.gone", "acme.x", 4)];

        var first = KernelJson.Canonical(SystemOverview.Build(Core, GToy(), Company, bindings));
        var second = KernelJson.Canonical(SystemOverview.Build(Core, GToy(), Company, [.. bindings.Reverse()]));

        Assert.Equal(first, second);
        Assert.Contains("toy.flat-five", first, StringComparison.Ordinal);
        Assert.DoesNotMatch(@"\d{4}-\d{2}-\d{2}T\d{2}:\d{2}", first);
    }
}
