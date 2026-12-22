using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/inventory.md erratum #945, HS1: a slot of <see cref="HostSlots"/> is answered by the host's own module only.
/// Every way to register an answer from another module is a catalog problem that names the module and the slot.
/// </summary>
public sealed class HostSlotCatalogTests
{
    private const string Slot = "company.member";

    private static readonly RuleProviderDefinition Definition = new("other.members", ModuleTexts.Of("Members", "Liikmed"), ModuleTexts.Of("Who is a member.", "Kes on liige."));

    private static readonly Dictionary<string, Action<IModuleBuilder>> Ways = new(StringComparer.Ordinal)
    {
        ["provider"] = b => b.Provide(KernelSlots.CompanyMember, new Everybody()),
        ["statutory refinement"] = b => b.Provide(KernelSlots.CompanyMember, new Everybody(), Refinement.Statutory),
        ["rule provider"] = b => b.Rule(KernelSlots.CompanyMember, Definition, new Everybody()),
        ["provider by name"] = b => b.ProvideByName(Slot, SlotMode.Chained, (_, previous, _) => previous!),
        ["rule provider by name"] = b => b.RuleByName(Slot, Definition, (_, previous, _) => previous!),
    };

    public static TheoryData<string> AllWays() => [.. Ways.Keys];

    private static string Problem(string module) => $"Module '{module}' answers slot '{Slot}', which only the host fills.";

    [Theory]
    [MemberData(nameof(AllWays))]
    public void A_module_that_is_not_the_hosts_does_not_answer_who_is_a_member(string way)
    {
        foreach (var modules in new IModule[][] { [new Host(), new Other("other", Ways[way])], [new Other("other", Ways[way]), new Host()] })
        {
            var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(modules));

            Assert.Equal(Problem("other"), Assert.Single(failure.Problems));
        }
    }

    [Theory]
    [MemberData(nameof(AllWays))]
    public void The_slot_is_closed_in_a_server_without_the_hosts_module_too(string way)
    {
        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new Other("other", Ways[way])]));

        var problem = Assert.Single(failure.Problems);
        Assert.Contains("Module 'other'", problem, StringComparison.Ordinal);
        Assert.Contains($"slot '{Slot}'", problem, StringComparison.Ordinal);
    }

    [Fact]
    public void A_module_that_is_not_the_hosts_does_not_make_it_a_decision_rule()
    {
        // The kernel's own request is no rule request, so such a module brings a slot of the same name.
        var slot = ProviderSlot.Chained<DiscountRequest, DiscountResult>(Slot, _ => new(0m));
        var other = new Other("other", b => b.DecisionRule(slot, Definition.Title, Definition.Description));

        Assert.Equal(Problem("other"), Assert.Single(Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([other])).Problems));
        Assert.Contains(Problem("other"), Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([other, new Host()])).Problems);
    }

    [Fact]
    public void Each_such_module_is_named_once()
    {
        void Twice(IModuleBuilder b)
        {
            Ways["provider"](b);
            Ways["statutory refinement"](b);
        }

        var failure = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new Host(), new Other("first", Twice), new Other("second", Twice)]));

        Assert.Equal([Problem("first"), Problem("second")], failure.Problems);
    }

    [Fact]
    public void The_hosts_module_answers_and_other_slots_stay_open()
    {
        var catalog = ModuleCatalog.Build([new Host(), new Other("other", b => b.Provide(CompanyTime.Zone, new Zone()))]);

        Assert.NotNull(catalog.SlotTypes(Slot));
    }

    private sealed class Host : IHostModule
    {
        public string Name => "host";

        public void Register(IModuleBuilder builder) => builder.Provide(KernelSlots.CompanyMember, new Everybody());
    }

    private sealed class Other(string name, Action<IModuleBuilder> register) : IModule
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => register(builder);
    }

    private sealed class Zone : IChainedProvider<CompanyTimeZoneRequest, string?>
    {
        public string? Provide(CompanyTimeZoneRequest request, string? previous, IReadContext reads) => previous;
    }

    private sealed class Everybody : IChainedProvider<CompanyMemberRequest, CompanyMembership?>
    {
        public CompanyMembership? Provide(CompanyMemberRequest request, CompanyMembership? previous, IReadContext reads) =>
            new(request.PersonId, MembershipStatus.Active);
    }
}
