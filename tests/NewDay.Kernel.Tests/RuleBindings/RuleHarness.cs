using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// Shared givens of docs/specs/rule-bindings.md on the in-memory kernel: G-TOY with a spy, G-CO's contexts (person P
/// in A and in B, agent G for P, a system actor, a tenant-wide context), and a runner that simulates every command
/// before executing it and checks the two agree and the simulation wrote nothing.
/// </summary>
internal static class RuleHarness
{
    /// <summary>Person P (setup.admin) in company A: the shared test context.</summary>
    public static CommandContext P => TestContexts.Default;

    /// <summary>Person P in company B of the same tenant.</summary>
    public static CommandContext PInB => TestContexts.Default with { Company = RuleToys.B };

    /// <summary>Agent G acting for P in A.</summary>
    public static CommandContext G => TestContexts.AgentForUser;

    /// <summary>The system in A.</summary>
    public static CommandContext SystemActor => TestContexts.Default with { Actor = new Actor("system", ActorKind.System) };

    /// <summary>A plugin in A.</summary>
    public static CommandContext Plugin => TestContexts.Default with { Actor = new Actor("plugin-1", ActorKind.Plugin) };

    /// <summary>A tenant-wide context: no company (decision 13).</summary>
    public static CommandContext TenantWide => TestContexts.Default with { Company = new CompanyId(Guid.Empty) };

    /// <summary><c>rule-binding/{A}:toy.discount</c> as text.</summary>
    public static string BindingOfA => RuleToys.Binding(RuleToys.A).ToString();

    /// <summary><c>rule-binding/{B}:toy.discount</c> as text.</summary>
    public static string BindingOfB => RuleToys.Binding(RuleToys.B).ToString();

    public static Guid Id() => Guid.NewGuid();

    /// <summary>A kernel with G-TOY and <paramref name="more"/>, and the spy every module counts into.</summary>
    public static (InMemoryKernel Kernel, RuleSpy Spy) GToy(params Func<RuleSpy, IModule>[] more)
    {
        var spy = new RuleSpy();
        return (new InMemoryKernel(RuleToys.Modules(spy, [.. more.Select(m => m(spy))])), spy);
    }

    /// <summary>
    /// Simulates, checks the simulation wrote nothing, resets the spy, executes, and checks simulate and execute agree
    /// (events, records, errors, read set). The spy then counts the execution only.
    /// </summary>
    public static ExecutionResult Run(InMemoryKernel kernel, RuleSpy spy, CommandContext context, Command command)
    {
        var before = State(kernel);
        var simulated = kernel.Simulate(context, CommandPlan.Of(command));
        Assert.Equal(before, State(kernel));
        spy.Reset();
        var executed = kernel.Execute(context, CommandPlan.Of(command));
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary>Executes a given command that must commit.</summary>
    public static void Given(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Succeeded && result.Committed, "Given " + command.GetType().Name + " must commit; got " + Errors(result));
    }

    /// <summary>P binds <c>toy.discount</c> to <paramref name="provider"/> in the context's company (a given).</summary>
    public static void GivenBound(InMemoryKernel kernel, string provider, CommandContext? context = null) =>
        Given(kernel, context ?? P, new SetRuleBinding(Id(), RuleToys.DiscountSlot, provider));

    public static QuoteDiscount Quote(string customer = "C1") => new(Id(), customer);

    public static SetRuleBinding Bind(string provider, string slot = RuleToys.DiscountSlot) => new(Id(), slot, provider);

    /// <summary>The percent of the one <c>toy.quoted</c> event.</summary>
    public static decimal Percent(ExecutionResult result)
    {
        Assert.True(result.Succeeded, Errors(result));
        return Assert.IsType<DiscountQuoted>(Assert.Single(result.Events).Event).Percent;
    }

    /// <summary>The one step's read set as <c>stream@version</c> texts.</summary>
    public static string[] Reads(ExecutionResult result) => [.. Assert.Single(result.Steps).Reads.Select(r => $"{r}")];

    /// <summary>The one error.</summary>
    public static TypedError Refusal(ExecutionResult result, string code)
    {
        Assert.False(result.Committed, "A refused command must not commit.");
        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        return error;
    }

    public static string? Arg(TypedError error, string name) => error.Args?.GetValueOrDefault(name);

    public static string Errors(ExecutionResult result) => KernelJson.Canonical(result.Errors);

    public static string Describe(ExecutionResult result) => KernelJson.Canonical(result.Steps.Select(s => new
    {
        events = s.Events,
        records = s.Records,
        errors = s.Errors,
        reads = s.Reads.Select(r => r.ToString()).ToArray(),
    }).ToArray());

    public static string State(InMemoryKernel kernel) => KernelJson.Canonical(new
    {
        log = kernel.Log.Count,
        audit = kernel.Audit.Count,
        versions = kernel.RecordVersions.Count,
        streams = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => $"{s.Key}@{s.Value.Version}").ToArray(),
    });
}
