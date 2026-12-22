using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 18, PE102 (#921): a governance command runs as it was sent, so no module
/// may register a defaulter for one.
/// </summary>
public sealed class GovernanceDefaulterTests
{
    private sealed class Unchanged<TCommand> : ICommandDefaulter<TCommand>
        where TCommand : Command
    {
        public TCommand Default(TCommand command, IReadContext context) => command;
    }

    private sealed class Defaulting(Action<IModuleBuilder> register) : IModule
    {
        public string Name => "defaulting";

        public void Register(IModuleBuilder builder) => register(builder);
    }

    private static ModuleCatalog Build(Action<IModuleBuilder> register) =>
        ModuleCatalog.Build([new ToyModule(), new PolicyModule(), new Defaulting(register)]);

    public static TheoryData<string> Governance => [.. Policies.ExemptCommands];

    [Theory]
    [MemberData(nameof(Governance))]
    public void PE102_a_defaulter_by_name_on_a_governance_command_is_a_catalog_problem(string command)
    {
        // [SCENARIO] PE102, with and without claimed fields.
        foreach (string[] fields in new string[][] { [], ["approvalId"] })
        {
            var refused = Assert.Throws<ModuleCatalogException>(() => Build(b => b.DefaultByName(command, (c, _) => c, fields)));
            Assert.Contains("defaulting", refused.Message, StringComparison.Ordinal);
            Assert.Contains(command, refused.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void PE102_a_defaulter_by_type_on_a_governance_command_is_a_catalog_problem()
    {
        Assert.Throws<ModuleCatalogException>(() => Build(b => b.Default(new Unchanged<ApproveApproval>())));
        Assert.Throws<ModuleCatalogException>(() => Build(b => b.Default(new Unchanged<RejectApproval>())));
        Assert.Throws<ModuleCatalogException>(() => Build(b => b.Default(new Unchanged<UpdatePolicy>())));
        Assert.Throws<ModuleCatalogException>(() => Build(b => b.Default(new Unchanged<DismissNotice>())));
    }

    [Fact]
    public void Another_command_may_have_a_defaulter() =>
        Assert.NotNull(Build(b => b.Default(new Unchanged<Deposit>())));
}
