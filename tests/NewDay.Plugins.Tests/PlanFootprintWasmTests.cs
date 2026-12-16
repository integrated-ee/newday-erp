using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// #318, docs/specs/slice-4/period-close.md PC92 (ii) and decision 17 ("the abort passes through every kernel guard"): the
/// plan footprint counts a partner (Wasm) hook's host reads like any other read, and when a host read is the one that
/// takes the plan over the limit, the refusal is <c>kernel.plan-too-large</c>, never <c>plugin.host-function-failed</c>
/// (<c>WasmPluginHost.RecordFailure</c> lets the abort through).
/// </summary>
/// <remarks>
/// The spec's given is a Wasm validator reading <c>toy.s/1…25</c>, with <c>TestHooksWasm</c> "if it can make 25 host
/// reads of given names, otherwise a new one". It cannot (each hook reads at most one account), and no Rust toolchain is
/// available to build a new fixture here, so the same claim is tested with the existing <c>validate_deposit</c> validator
/// (it reads <c>toy.account/{accountNo}</c> through the host before the handler runs) on a plan of 25 deposits into 25
/// accounts: the read that makes the footprint 21 is the Wasm host read of step 20's account. Erratum item 9 (#318) makes
/// this the scenario's given: validators run before the handler, so the refused step is step 20 (19 accounts and the
/// kernel's <c>company-archive</c> read make 20 names; step 20's account is the 21st).
/// </remarks>
public sealed class PlanFootprintWasmTests
{
    private const int Limit = 20;

    private static Guid Id() => Guid.NewGuid();

    private static string No(int i) => "A" + i.ToString("D2", CultureInfo.InvariantCulture);

    private static (WasmPluginModule Plugin, InMemoryKernel Kernel) Start(int? limit)
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.deposit-guard",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            readCategories: [AccountCategory]);
        var plugin = new WasmPluginModule(bundle, trust);
        var catalog = ModuleCatalog.Build([new PluginTestDomainModule(), plugin]);
        var kernel = limit is { } l ? new InMemoryKernel(catalog) { MaxPlanFootprint = l } : new InMemoryKernel(catalog);
        for (var i = 1; i <= 25; i++)
        {
            kernel.Seed(Account(No(i)), new AccountOpened(No(i), "Owner " + i.ToString(CultureInfo.InvariantCulture)));
        }

        return (plugin, kernel);
    }

    private static CommandPlan Deposits() => new(Id(), [.. Enumerable.Range(1, 25).Select(i => (Command)new Deposit(Id(), No(i), 5m))]);

    [Fact]
    public void PC92_a_wasm_validator_whose_host_read_goes_over_the_limit_is_refused_plan_too_large_not_host_function_failed()
    {
        // [SCENARIO] PC92 (ii), as erratum item 9 gives it: validate_deposit on a plan of 25 deposits into 25 accounts,
        // limit 20; execute and simulate are refused kernel.plan-too-large (rule plan-footprint, limit 20, command
        // toy.deposit: the step's contract name) at step 20, whose validator's host read of A20 is the 21st name; never
        // plugin.host-function-failed, kernel.rule-provider-failed or kernel.policy-facts-failed; nothing written.
        var (plugin, kernel) = Start(Limit);
        using var _ = plugin;
        var logBefore = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, Deposits());
        var executed = kernel.Execute(TestContexts.Default, Deposits());

        foreach (var result in new[] { simulated, executed })
        {
            Assert.False(result.Committed);
            Assert.DoesNotContain(result.Errors, e => e.Code is PluginErrorCodes.HostFunctionFailed or KernelErrorCodes.RuleProviderFailed or KernelErrorCodes.PolicyFactsFailed);
            var error = Assert.Single(result.Errors);
            Assert.Equal((KernelErrorCodes.PlanTooLarge, (string?)null, "plan-footprint"), (error.Code, error.Field, error.Rule));
            Assert.Null(error.Suggestion);
            Assert.Equal(("20", "toy.deposit"), (error.Args!["limit"], error.Args["command"]));
            Assert.Equal(20, result.Steps.Count); // The plan stops at step 20, the step that goes over the limit.
            Assert.Equal(No(20), Assert.IsType<Deposit>(result.Steps[^1].Command).AccountNo);
            Assert.All(result.Steps.Take(19), s => Assert.True(s.Succeeded));
            Assert.Empty(result.Steps[^1].Reads);
            Assert.Empty(result.Steps[^1].Events);
        }

        Assert.Equal(Canon(simulated), Canon(executed));
        Assert.Equal(logBefore, kernel.Log.Count);
    }

    [Fact]
    public void PC92_control_the_same_plan_under_the_default_limit_commits()
    {
        // [SCENARIO] PC92 (control): with no limit set the 25 deposits (about 26 names) commit, so the refusal above is the
        // footprint, not the validator.
        var (plugin, kernel) = Start(null);
        using var _ = plugin;

        var executed = kernel.Execute(TestContexts.Default, Deposits());

        Assert.True(executed.Committed, string.Join("; ", executed.Errors.Select(e => e.Code + ": " + e.Message)));
        Assert.Equal(25, executed.Events.Count);
    }

    private static string Canon(ExecutionResult result) => KernelJson.Canonical(new { result.Errors, Events = result.Events.Select(e => e.Event) });
}
