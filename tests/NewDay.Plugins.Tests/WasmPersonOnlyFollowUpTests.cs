using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Review of PR #860 (#813), m6: a partner's sync reactor runs as WebAssembly and returns its follow-up commands by
/// contract name, as an in-process reactor does. A command only a person signed in now may run is refused as such a
/// follow-up too (<c>kernel.person-only-in-follow-up</c>), even when a person signed in sent the first command, in simulate
/// and execute, and nothing of the plan is saved. The fixture's reactor (<c>react_account_opened</c> of
/// <c>test_hooks.wasm</c>) returns <c>toy.deposit</c>; the domain here declares that contract person-only.
/// </summary>
public sealed class WasmPersonOnlyFollowUpTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 8, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_wasm_sync_reactors_follow_up_that_only_a_person_signed_in_may_run_is_refused()
    {
        using var plugin = WelcomeBonus();

        var result = Scenario.For(new PersonOnlyDepositModule(), plugin)
            .As(TestContexts.SignedIn(At))
            .When(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))
            .ThenRefused(KernelErrorCodes.PersonOnlyInFollowUp);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal((KernelErrorCodes.PersonOnlyInFollowUp, RequiresSignedInPersonAttribute.FollowUpRule), (error.Code, error.Rule));
        Assert.False(result.Executed.Committed);
        Assert.Null(result.Kernel.State<ToyAccount>(Account("A1")));
    }

    [Fact]
    public void The_same_command_sent_by_a_person_signed_in_runs()
    {
        using var plugin = WelcomeBonus();

        Scenario.For(new PersonOnlyDepositModule(), plugin)
            .As(TestContexts.SignedIn(At))
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new PersonOnlyDeposit(Guid.NewGuid(), "A1", 25.00m))
            .ThenEvents(new Deposited("A1", 25.00m))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 25.00m));
    }

    private static WasmPluginModule WelcomeBonus()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.welcome-bonus",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.SyncReactor, "toy.account-opened", "react_account_opened")]);
        return new WasmPluginModule(bundle, trust);
    }
}

/// <summary>The toy accounts of <see cref="PluginTestDomainModule"/>, with <c>toy.deposit</c> declared person-only.</summary>
public sealed class PersonOnlyDepositModule : IModule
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
        .Handle<OpenAccount>((c, reads) =>
            reads.Get<ToyAccount>(Account(c.AccountNo)) is not null
                ? Decision.Refuse(new TypedError("toy.account-exists", "Account already exists.", "accountNo"))
                : Decision.Emit(Account(c.AccountNo), new AccountOpened(c.AccountNo, c.Name)))
        .Handle<PersonOnlyDeposit>((c, reads) =>
            reads.Get<ToyAccount>(Account(c.AccountNo)) is null
                ? Decision.Refuse(new TypedError("toy.account-not-found", "Account not found.", "accountNo"))
                : Decision.Emit(Account(c.AccountNo), new Deposited(c.AccountNo, c.Amount)));
}

/// <summary><c>toy.deposit</c>, which only a person signed in now may run.</summary>
[RequiresSignedInPerson]
[ContractName("toy.deposit")]
public sealed record PersonOnlyDeposit(Guid CommandId, string AccountNo, decimal Amount) : Command(CommandId);
