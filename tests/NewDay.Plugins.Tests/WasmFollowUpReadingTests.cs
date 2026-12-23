using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #854, WPH33–WPH36: a plugin's follow-up command is read with the rules of a
/// command from outside. The fixture's reactor (<c>react_account_opened</c> of <c>test_hooks.wasm</c>) always returns
/// <c>toy.deposit</c> with <c>accountNo</c> and <c>amount</c> 25.00; each test declares that contract differently. That a
/// person-only command is refused is in <see cref="WasmPersonOnlyFollowUpTests"/>. <see cref="Scenario"/> simulates and
/// executes every plan and compares the two.
/// </summary>
public sealed class WasmFollowUpReadingTests
{
    private const string Extension = "acme.welcome-bonus";

    private static WasmPluginModule WelcomeBonus()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        return new WasmPluginModule(
            PluginTestFixtures.CreateSignedBundle(
                Extension,
                PluginTestFixtures.TestHooksWasm,
                key,
                [new ExtensionHookDeclaration(ExtensionHookKind.SyncReactor, "toy.account-opened", "react_account_opened")]),
            trust);
    }

    /// <summary>Opens an account; the plugin's follow-up refuses the plan, and nothing of it is kept.</summary>
    private static TypedError Refused(IModule domain)
    {
        using var plugin = WelcomeBonus();

        var result = Scenario.For(domain, plugin)
            .When(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))
            .ThenRefused(PluginErrorCodes.InvalidOutput);

        Assert.False(result.Executed.Committed);
        Assert.Null(result.Kernel.State<ToyAccount>(Account("A1")));
        var error = Assert.Single(result.Executed.Errors);
        Assert.Null(error.Field);
        Assert.Equal(("toy.deposit", "react_account_opened"), (error.Args?["command"], error.Args?["function"]));
        return error;
    }

    [Fact]
    public void WPH33_a_plugins_follow_up_is_not_an_internal_command()
    {
        // [SCENARIO] WPH33: only the platform sends an internal command.
        var error = Refused(new DepositVariantModule<InternalDeposit>(c => (c.AccountNo, c.Amount)));

        Assert.Equal("internal-command", error.Rule);
    }

    [Fact]
    public void WPH34_a_plugins_follow_up_does_not_give_a_member_only_the_server_fills()
    {
        // [SCENARIO] WPH34: the amount is the server's here; the plugin sends 25.00.
        var error = Refused(new DepositVariantModule<ServerFilledDeposit>(c => (c.AccountNo, c.Amount ?? 1m)));

        Assert.Equal((ServerFilledAttribute.Rule, "amount"), (error.Rule, error.Args?["member"]));
    }

    [Fact]
    public void WPH35_a_plugins_follow_up_has_no_member_the_command_does_not_have()
    {
        // [SCENARIO] WPH35: this command has no amount, so the plugin's would otherwise be lost without a word.
        _ = Refused(new DepositVariantModule<PlainDeposit>(c => (c.AccountNo, 1m)));
    }

    [Fact]
    public void WPH36_an_ordinary_follow_up_of_a_plugin_runs()
    {
        // [SCENARIO] WPH36: the same plugin and the same module, the command an ordinary one.
        using var plugin = WelcomeBonus();

        Scenario.For(new DepositVariantModule<OrdinaryDeposit>(c => (c.AccountNo, c.Amount)), plugin)
            .When(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))
            .ThenEvents(new AccountOpened("A1", "Alice"), new Deposited("A1", 25.00m))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 25.00m));
    }

    [Fact]
    public void WPH36_an_in_process_reactor_may_still_return_an_internal_command()
    {
        // [SCENARIO] WPH36: our own modules are trusted code.
        Scenario.For(new DepositVariantModule<InternalDeposit>(c => (c.AccountNo, c.Amount)), new InProcessBonusModule())
            .When(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))
            .ThenEvents(new AccountOpened("A1", "Alice"), new Deposited("A1", 25.00m))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 25.00m));
    }
}

[ContractName("toy.deposit")]
[InternalCommand]
public sealed record InternalDeposit(Guid CommandId, string AccountNo, decimal Amount) : Command(CommandId);

[ContractName("toy.deposit")]
public sealed record ServerFilledDeposit(Guid CommandId, string AccountNo, [ServerFilled] decimal? Amount = null) : Command(CommandId);

[ContractName("toy.deposit")]
public sealed record PlainDeposit(Guid CommandId, string AccountNo) : Command(CommandId);

[ContractName("toy.deposit")]
public sealed record OrdinaryDeposit(Guid CommandId, string AccountNo, decimal Amount) : Command(CommandId);

/// <summary>The toy accounts, with <c>toy.deposit</c> declared as <typeparamref name="TDeposit"/>.</summary>
public sealed class DepositVariantModule<TDeposit>(Func<TDeposit, (string AccountNo, decimal Amount)> read) : IModule
    where TDeposit : Command
{
    public string Name => "toy";

    public void Register(IModuleBuilder builder) => builder
        .Event<AccountOpened>()
        .Event<Deposited>()
        .Projection<ToyAccount>(AccountCategory, (s, e) => e switch
        {
            AccountOpened o => new ToyAccount(o.AccountNo, o.Name, 0m),
            Deposited d => s is null ? null : s with { Balance = s.Balance + d.Amount },
            _ => s,
        })
        .Handle<OpenAccount>((c, _) => Decision.Emit(Account(c.AccountNo), new AccountOpened(c.AccountNo, c.Name)))
        .Handle<TDeposit>((c, _) =>
        {
            var (accountNo, amount) = read(c);
            return Decision.Emit(Account(accountNo), new Deposited(accountNo, amount));
        });
}

/// <summary>The plugin's bonus as an in-process module.</summary>
public sealed class InProcessBonusModule : IModule
{
    private static readonly Guid FollowUp = new("5a1d6a3e-54c1-5d0e-9b0f-0d6c1b7a8541");

    public string Name => "bonus";

    public void Register(IModuleBuilder builder) =>
        builder.ReactByName("toy.account-opened", (e, _) => [new InternalDeposit(FollowUp, ((AccountOpened)e).AccountNo, 25.00m)]);
}
