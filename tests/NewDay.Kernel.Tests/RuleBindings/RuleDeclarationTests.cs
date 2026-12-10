using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md §1 "Declarations and contracts" (RB1–RB5) and decision 16 (slot existence from the
/// catalog, through the read context), on the G-TOY catalog. No Docker.
/// </summary>
public sealed class RuleDeclarationTests
{
    private static Dictionary<string, string> En(string en) => new(StringComparer.Ordinal) { ["en"] = en };

    private static ModuleCatalog GToy(params IModule[] more) => ModuleCatalog.Build(RuleToys.Modules(new RuleSpy(), more));

    private static InstalledModule Installed(ModuleCatalog catalog, string name) => Assert.Single(catalog.InstalledModules, m => m.Name == name);

    // ---- RB1 ------------------------------------------------------------------------------------------------------

    [Fact]
    public void RB1_the_rule_is_an_extension_point_of_its_declaring_module()
    {
        // [SCENARIO] RB1
        var catalog = GToy();

        var point = Assert.Single(catalog.ExtensionPoints, p => p.Point.Code == "toy.discount");
        Assert.Equal("toy.pricing", point.Module);
        Assert.Equal(RuleToys.T("Customer discount", "Kliendi allahindlus"), point.Point.Title);
        Assert.Equal("en,et", string.Join(",", point.Point.Description.Keys.Order(StringComparer.Ordinal)));
        Assert.DoesNotContain(catalog.ExtensionPoints, p => p.Point.Code == "toy.region");
    }

    [Fact]
    public void RB1_each_providing_module_has_one_provision_titled_with_its_provider_titles_joined_per_language()
    {
        // [SCENARIO] RB1, decision 3
        var catalog = GToy();

        var loyalty = Assert.Single(Installed(catalog, "toy.loyalty").Provides);
        Assert.Equal("toy.discount", loyalty.Point);
        Assert.Equal(RuleToys.T("Loyalty discount", "Püsikliendi allahindlus"), loyalty.Title);

        var flat = Assert.Single(Installed(catalog, "toy.flat").Provides);
        Assert.Equal("toy.discount", flat.Point);
        Assert.Equal(RuleToys.T("Flat 5 %, 5 % on top", "Kindel 5 %, 5 % peale"), flat.Title);

        // The unnamed provider on the plain slot toy.region adds no provision.
        Assert.Empty(Installed(catalog, "toy.region").Provides);
    }

    [Fact]
    public void RB1_the_rules_providers_are_listed_in_module_then_registration_order()
    {
        // [SCENARIO] RB1
        var catalog = GToy();

        var rule = Assert.Single(catalog.DecisionRules, r => r.Module != "kernel");
        Assert.Equal(("toy.pricing", "toy.discount"), (rule.Module, rule.Point.Code));
        Assert.Equal((typeof(DiscountRequest), typeof(DiscountResult)), (rule.RequestType, rule.ResultType));
        Assert.Equal(
            ["toy.loyalty:toy.loyalty", "toy.flat:toy.flat-five", "toy.flat:toy.plus-five"],
            rule.Providers.Select(p => p.Module + ":" + p.Definition.Name));
        Assert.Equal(RuleToys.T("Flat 5 %", "Kindel 5 %"), rule.Providers[1].Definition.Title);
    }

    [Fact]
    public void RB1_registration_order_decides_the_provider_order_not_the_name()
    {
        // Guards against a catalog that sorts providers by name: toy.flat registered before toy.loyalty.
        var spy = new RuleSpy();
        var catalog = ModuleCatalog.Build([new PricingToyModule(spy), new FlatToyModule(spy), new LoyaltyToyModule(spy)]);

        Assert.Equal(["toy.flat-five", "toy.plus-five", "toy.loyalty"], Assert.Single(catalog.DecisionRules, r => r.Module != "kernel").Providers.Select(p => p.Definition.Name));
    }

    // ---- RB2 ------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string, string[]> CatalogProblems() => new()
    {
        { "decision rule on an exclusive slot", "toy.odd", ["toy.odd", "toy.exclusive-discount"] },
        { "a second module declares the rule", "toy.rival", ["toy.rival", "toy.discount"] },
        { "a provider named built-in", "toy.odd", ["toy.odd", "toy.discount", "built-in"] },
        { "a provider name that is not contract-name-shaped", "toy.odd", ["toy.odd", "toy.discount", "Toy Flat"] },
        { "a second provider with the same name", "toy.copy", ["toy.copy", "toy.discount", "toy.flat-five"] },
        { "a named rule provider on an exclusive slot", "toy.odd", ["toy.odd", "toy.exclusive-discount"] },
        { "a statutory refinement on an exclusive slot", "toy.odd", ["toy.odd", "toy.exclusive-discount"] },
    };

    [Theory]
    [MemberData(nameof(CatalogProblems))]
    public void RB2_a_bad_rule_declaration_or_registration_fails_the_build_naming_the_module_slot_and_problem(string problem, string module, string[] named)
    {
        // [SCENARIO] RB2: one ModuleCatalogException per case, naming the module, the slot and the provider.
        var spy = new RuleSpy();
        IModule odd = problem switch
        {
            "decision rule on an exclusive slot" => new Module(module, b => b.DecisionRule(RuleToys.ExclusiveDiscount, RuleToys.T("X", "X"), RuleToys.T("X", "X"))),
            "a second module declares the rule" => new Module(module, b => b.DecisionRule(RuleToys.Discount, RuleToys.T("Rival", "Rival"), RuleToys.T("X", "X"))),
            "a provider named built-in" => new Module(module, b => b.Rule(RuleToys.Discount, Def("built-in"), new Previous())),
            "a provider name that is not contract-name-shaped" => new Module(module, b => b.Rule(RuleToys.Discount, Def("Toy Flat"), new Previous())),
            "a second provider with the same name" => new Module(module, b => b.Rule(RuleToys.Discount, Def("toy.flat-five"), new Previous())),
            "a named rule provider on an exclusive slot" => new Module(module, b => b.Rule(RuleToys.ExclusiveDiscount, Def("toy.odd-one"), new Previous())),
            "a statutory refinement on an exclusive slot" => new Module(module, b => b.Provide(RuleToys.ExclusiveDiscount, new Previous(), Refinement.Statutory)),
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };

        var error = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(RuleToys.Modules(spy, odd)));

        foreach (var name in named)
        {
            Assert.Contains(name, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RB2_two_providers_with_the_same_name_in_one_module_also_fail()
    {
        var odd = new Module("toy.twice", b => b
            .Rule(RuleToys.Discount, Def("toy.twice-one"), new Previous())
            .Rule(RuleToys.Discount, Def("toy.twice-one"), new Previous()));

        var error = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(RuleToys.Modules(new RuleSpy(), odd)));

        Assert.Contains("toy.twice-one", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RB2_the_same_provider_name_on_two_different_slots_is_allowed()
    {
        // Names are unique per slot, not across slots (decision 2).
        var other = ProviderSlot.Chained<DiscountRequest, DiscountResult>("toy.other-rule", _ => new(0m));
        var odd = new Module("toy.second-rule", b => b
            .DecisionRule(other, RuleToys.T("Other", "Muu"), RuleToys.T("Other", "Muu"))
            .Rule(other, Def("toy.flat-five"), new Previous()));

        var catalog = ModuleCatalog.Build(RuleToys.Modules(new RuleSpy(), odd));

        Assert.Equal(["numbering.series", "toy.discount", "toy.other-rule"], catalog.DecisionRules.Select(r => r.Point.Code));
    }

    // ---- RB3 ------------------------------------------------------------------------------------------------------

    [Fact]
    public void RB3_a_rule_provider_without_the_declaring_module_is_a_notice_and_provides_nothing()
    {
        // [SCENARIO] RB3
        var catalog = ModuleCatalog.Build([new FlatToyModule(new RuleSpy())]);

        var notice = Assert.Single(catalog.Notices, n => n.Contains("toy.discount", StringComparison.Ordinal));
        Assert.Contains("toy.flat", notice, StringComparison.Ordinal);
        Assert.Empty(Installed(catalog, "toy.flat").Provides);
        Assert.Equal(["numbering.series"], catalog.DecisionRules.Select(r => r.Point.Code));
    }

    [Fact]
    public void RB3_a_statutory_refinement_without_the_declaring_module_is_a_notice_too()
    {
        var catalog = ModuleCatalog.Build([new LawToyModule(new RuleSpy())]);

        var notice = Assert.Single(catalog.Notices, n => n.Contains("toy.discount", StringComparison.Ordinal));
        Assert.Contains("toy.law", notice, StringComparison.Ordinal);
    }

    // ---- RB4 ------------------------------------------------------------------------------------------------------

    [Fact]
    public void RB4_an_explicit_provides_title_comes_first_in_the_one_provision()
    {
        // [SCENARIO] RB4
        var spy = new RuleSpy();
        var catalog = ModuleCatalog.Build([new PricingToyModule(spy), new LoyaltyToyModule(spy), new FlatToyModule(spy, providesTitle: "Toy flat rates"), new RegionToyModule(spy)]);

        var provision = Assert.Single(Installed(catalog, "toy.flat").Provides);
        Assert.Equal("toy.discount", provision.Point);
        Assert.Equal("Toy flat rates, Flat 5 %, 5 % on top", provision.Title["en"]);
    }

    [Fact]
    public void RB4_a_refinement_adds_no_title_to_its_modules_one_provision()
    {
        // Decision 3: a module with a refinement and a named provider on the slot has one provision, titled by the
        // provider only ("Refinements add no title"). Erratum RBE15 ruling 3 covers refinement-only modules; this mixed
        // case keeps decision 3's text (see RBE15).
        var mixed = new Module("toy.mixed", b => b
            .Provide(RuleToys.Discount, new Previous())
            .Rule(RuleToys.Discount, new RuleProviderDefinition("toy.mixed-one", RuleToys.T("Mixed one", "Segatud üks"), RuleToys.T("M", "M")), new Previous()));

        var catalog = GToy(mixed);

        var provision = Assert.Single(Installed(catalog, "toy.mixed").Provides);
        Assert.Equal(RuleToys.T("Mixed one", "Segatud üks"), provision.Title);
    }

    [Fact]
    public void RBE15_a_module_with_only_a_refinement_on_a_rule_has_one_provision_titled_with_the_module_title()
    {
        // Erratum RBE15 ruling 3: a refinement-only module still gets one provision for the slot, titled with "the
        // refinement's title". A refinement carries no title of its own, so the module's title stands for it.
        var tuned = new Module("toy.tuned", b => b
            .About(ModuleTexts.About(null, "Tuned discounts", "Häälestatud allahindlused", "Tunes.", "Häälestab."))
            .Provide(RuleToys.Discount, new Previous())
            .Provide(RuleToys.Discount, new Previous(), Refinement.Statutory));

        var catalog = GToy(tuned);

        var provision = Assert.Single(Installed(catalog, "toy.tuned").Provides);
        Assert.Equal("toy.discount", provision.Point);
        Assert.Equal(RuleToys.T("Tuned discounts", "Häälestatud allahindlused"), provision.Title);
    }

    [Fact]
    public void RBE15_the_g_toy_refinement_modules_each_have_one_provision_on_the_rule()
    {
        // toy.round (ordinary) and toy.law (statutory) register only refinements on toy.discount; G-TOY does not
        // install them by default.
        var spy = new RuleSpy();
        var catalog = GToy(new RoundToyModule(spy), new LawToyModule(spy));

        foreach (var name in new[] { "toy.round", "toy.law" })
        {
            var installed = Installed(catalog, name);
            var provision = Assert.Single(installed.Provides);
            Assert.Equal("toy.discount", provision.Point);
            Assert.Equal(installed.Title, provision.Title);
        }
    }

    // ---- RB5 ------------------------------------------------------------------------------------------------------

    public static TheoryData<string, string?> BadRequestTypes() => new()
    {
        { nameof(DoubleRequest), "Weight" },
        { nameof(FloatRequest), "Weight" },
        { nameof(FuncRequest), "Next" },
        { nameof(EnumerableRequest), "Tags" },
        { nameof(ObjectRequest), "Anything" },
        { nameof(NestedDoubleRequest), "Weight" },
        { nameof(UnnamedRequest), null },
        { nameof(OpenRequest), null },
    };

    [Theory]
    [MemberData(nameof(BadRequestTypes))]
    public void RB5_a_rule_request_type_breaking_decision_17_fails_the_build_naming_the_type_and_member(string type, string? member)
    {
        // [SCENARIO] RB5
        IModule odd = type switch
        {
            nameof(DoubleRequest) => Declaring<DoubleRequest>(),
            nameof(FloatRequest) => Declaring<FloatRequest>(),
            nameof(FuncRequest) => Declaring<FuncRequest>(),
            nameof(EnumerableRequest) => Declaring<EnumerableRequest>(),
            nameof(ObjectRequest) => Declaring<ObjectRequest>(),
            nameof(NestedDoubleRequest) => Declaring<NestedDoubleRequest>(),
            nameof(UnnamedRequest) => Declaring<UnnamedRequest>(),
            nameof(OpenRequest) => Declaring<OpenRequest>(),
            _ => throw new ArgumentOutOfRangeException(nameof(type)),
        };

        var error = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([odd]));

        Assert.Contains(type, error.Message, StringComparison.Ordinal);
        if (member is not null)
        {
            Assert.Contains(member, error.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RB5_a_rule_result_type_with_a_double_fails_too()
    {
        var slot = ProviderSlot.Chained<DiscountRequest, DoubleResult>("toy.double-result", _ => new(0d));
        var odd = new Module("toy.odd", b => b.DecisionRule(slot, RuleToys.T("X", "X"), RuleToys.T("X", "X")));

        var error = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([odd]));

        Assert.Contains(nameof(DoubleResult), error.Message, StringComparison.Ordinal);
        Assert.Contains("Score", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void RB5_read_only_lists_dictionaries_decimals_dates_and_nested_records_are_accepted()
    {
        // The allowed shapes of decision 17: a plausible over-strict check would refuse these.
        var catalog = ModuleCatalog.Build([Declaring<RichRequest>()]);

        Assert.Equal("toy.rich-rule", Assert.Single(catalog.DecisionRules, r => r.Module != "kernel").Point.Code);
    }

    // ---- Decision 16: DescribeSlot --------------------------------------------------------------------------------

    [Fact]
    public void D16_the_catalog_describes_rules_plain_chained_slots_and_unknown_names()
    {
        var catalog = GToy();

        var rule = catalog.DescribeSlot("toy.discount");
        Assert.NotNull(rule);
        Assert.Equal(("toy.discount", SlotMode.Chained, true), (rule.Name, rule.Mode, rule.IsRule));
        Assert.Equal(["toy.flat-five", "toy.loyalty", "toy.plus-five"], rule.RuleProviders.Order(StringComparer.Ordinal));

        var plain = catalog.DescribeSlot("toy.region");
        Assert.NotNull(plain);
        Assert.Equal((SlotMode.Chained, false), (plain.Mode, plain.IsRule));
        Assert.Empty(plain.RuleProviders);

        Assert.Null(catalog.DescribeSlot("toy.nothing"));
        Assert.Null(catalog.DescribeSlot("toy.none")); // declared as a static but no module registers anything on it
    }

    [Fact]
    public void D16_a_handler_sees_the_same_description_and_reading_it_enters_no_read_set()
    {
        var kernel = new InMemoryKernel(RuleToys.Modules(new RuleSpy()));

        var described = kernel.Execute(TestContexts.Default, CommandPlan.Of(new DescribeToySlot(Guid.NewGuid(), "toy.discount")));
        var unknown = kernel.Execute(TestContexts.Default, CommandPlan.Of(new DescribeToySlot(Guid.NewGuid(), "toy.nothing")));

        Assert.True(described.Succeeded, Text(described));
        Assert.Equal(new ToySlotDescribed("toy.discount", true, true, "toy.flat-five,toy.loyalty,toy.plus-five"), Assert.Single(described.Events).Event);
        // The plan runner records a version read for every stream a step writes; describing the slot adds none.
        var step = Assert.Single(described.Steps);
        var emitted = Assert.Single(described.Events).Stream;
        Assert.All(step.Reads.Where(r => r.Stream != CompanyArchive.RecordOf(TestContexts.Default.Company)), r => Assert.Equal(emitted, Assert.IsType<VersionRead>(r).Stream));
        Assert.Equal(new ToySlotDescribed("toy.nothing", false, false, ""), Assert.Single(unknown.Events).Event);
    }

    // ---- helpers --------------------------------------------------------------------------------------------------

    internal static string Text(ExecutionResult result) => KernelJson.Canonical(result.Errors);

    private static RuleProviderDefinition Def(string name) => new(name, RuleToys.T("P", "P"), RuleToys.T("P", "P"));

    private static Module Declaring<TRequest>()
        where TRequest : IRuleRequest
    {
        var slot = ProviderSlot.Chained<TRequest, DiscountResult>("toy.rich-rule", _ => new(0m));
        return new Module("toy.odd", b => b.DecisionRule(slot, RuleToys.T("X", "X"), RuleToys.T("X", "X")));
    }

    private sealed class Previous : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads) => previous;
    }

    private sealed class Module(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }
}

[ContractName("toy.double-request")]
public sealed record DoubleRequest(CompanyId Company, double Weight) : IRuleRequest;

[ContractName("toy.float-request")]
public sealed record FloatRequest(CompanyId Company, float Weight) : IRuleRequest;

[ContractName("toy.func-request")]
public sealed record FuncRequest(CompanyId Company, Func<int> Next) : IRuleRequest;

[ContractName("toy.enumerable-request")]
public sealed record EnumerableRequest(CompanyId Company, IEnumerable<string> Tags) : IRuleRequest;

[ContractName("toy.object-request")]
public sealed record ObjectRequest(CompanyId Company, object Anything) : IRuleRequest;

public sealed record Measure(string Unit, double Weight);

[ContractName("toy.nested-double-request")]
public sealed record NestedDoubleRequest(CompanyId Company, IReadOnlyList<Measure> Measures) : IRuleRequest;

public sealed record UnnamedRequest(CompanyId Company) : IRuleRequest;

[ContractName("toy.open-request")]
public record OpenRequest(CompanyId Company) : IRuleRequest;

[ContractName("toy.double-result")]
public sealed record DoubleResult(double Score);

public sealed record RichLine(string Item, decimal Quantity, DateOnly Due);

[ContractName("toy.rich-request")]
public sealed record RichRequest(
    CompanyId Company,
    IReadOnlyList<RichLine> Lines,
    IReadOnlyDictionary<string, decimal> Prices,
    DateOnly Today,
    string? Note,
    int Count,
    Guid Item) : IRuleRequest;
