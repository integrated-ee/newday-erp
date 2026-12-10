using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/invoice-line-person-names.md decision 8 (M1), the kernel change: a rule error thrown while a sync reactor
/// asks a slot refuses the <b>triggering step</b> (the step whose event the reactor reacted to) with the exception's
/// typed error. The refused step keeps the reactor's reads with its own, no later step runs, nothing is written, and
/// simulate returns the same refusal. Other exceptions from reactors are unchanged. The Projects scenarios IL26, IL29
/// and IL34 prove the same on the real billing reactor.
/// </summary>
public sealed class RuleInReactorTests
{
    private static (InMemoryKernel Kernel, RuleSpy Spy) Kernel(params Func<RuleSpy, IModule>[] more) =>
        GToy([s => new BadToyModule(s), _ => new ReactingToyModule(), .. more]);

    private static ToyTrigger Trigger(string ask = ReactingToyModule.AskDiscount) => new(Id(), "C1", ask);

    /// <summary>The refused step: the trigger, step 0, the only step that ran.</summary>
    private static StepResult RefusedTrigger(ExecutionResult result, string code)
    {
        Assert.False(result.Committed);
        var step = Assert.Single(result.Steps);
        Assert.IsType<ToyTrigger>(step.Command);
        Assert.Empty(step.Events);
        var error = Assert.Single(step.Errors);
        Assert.Equal(code, error.Code);
        return step;
    }

    [Fact]
    public void Control_without_a_binding_the_reactor_asks_the_built_in_rule_and_the_follow_up_commits()
    {
        // Guards the toy: the same plan commits two steps when no rule error happens.
        var (kernel, spy) = Kernel();
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));

        var result = Run(kernel, spy, P, Trigger());

        Assert.True(result.Committed, Errors(result));
        Assert.Equal([typeof(ToyTrigger), typeof(ToyFollow)], result.Steps.Select(s => s.Command.GetType()));
        Assert.Equal(new ToyFollowed(0m, 12m), Assert.IsType<ToyFollowed>(Assert.Single(result.Steps[1].Events).Event));
    }

    [Fact]
    public void M1_a_result_failing_the_check_in_a_reactor_refuses_the_triggering_step_with_the_reactors_reads()
    {
        var (kernel, spy) = Kernel();
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));
        GivenBound(kernel, "toy.over");
        var before = State(kernel);

        var result = Run(kernel, spy, P, Trigger());

        var step = RefusedTrigger(result, KernelErrorCodes.RuleResultInvalid);
        var error = step.Errors[0];
        Assert.Equal(("toy.discount", "toy.over", RuleToys.Problem), (Arg(error, "slot"), Arg(error, "provider"), Arg(error, "problem")));
        Assert.Equal(1, spy["toy.over"]);
        var reads = step.Reads.Select(r => $"{r}").ToArray();
        Assert.Contains(reads, r => r.StartsWith(RuleToys.Loyalty(RuleToys.A, "C1") + "@", StringComparison.Ordinal));
        Assert.Contains(reads, r => r.StartsWith(RuleToys.Binding(RuleToys.A) + "@", StringComparison.Ordinal));
        Assert.Equal(before, State(kernel));
        Assert.DoesNotContain(kernel.Log, e => e.Event is ToyTriggered or ToyFollowed);
    }

    [Fact]
    public void M1_a_change_to_a_stream_the_reactor_read_is_found_in_the_refused_steps_read_set()
    {
        // The reactor's reads decide the plan again on a conflict, as for any refusal.
        var (kernel, spy) = Kernel();
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));
        GivenBound(kernel, "toy.over");
        var step = RefusedTrigger(Run(kernel, spy, P, Trigger()), KernelErrorCodes.RuleResultInvalid);
        Assert.Empty(ReadSet.FindChanged(step.Reads, kernel));

        Given(kernel, P, new SetLoyalty(Id(), "C1", 20m));

        Assert.StartsWith(RuleToys.Loyalty(RuleToys.A, "C1") + "@", $"{Assert.Single(ReadSet.FindChanged(step.Reads, kernel))}", StringComparison.Ordinal);
    }

    [Fact]
    public void M1_a_throwing_provider_in_a_reactor_refuses_the_triggering_step_without_the_exception_text()
    {
        var (kernel, spy) = Kernel();
        GivenBound(kernel, "toy.throws");
        var before = State(kernel);

        var step = RefusedTrigger(Run(kernel, spy, P, Trigger()), KernelErrorCodes.RuleProviderFailed);

        Assert.Equal(("toy.discount", "toy.throws"), (Arg(step.Errors[0], "slot"), Arg(step.Errors[0], "provider")));
        Assert.DoesNotContain(BadToyModule.Secret, KernelJson.Canonical(step.Errors), StringComparison.Ordinal);
        Assert.Equal(before, State(kernel));
    }

    [Fact]
    public void M1_a_binding_to_an_uninstalled_provider_refuses_the_triggering_step()
    {
        var (full, _) = Kernel();
        GivenBound(full, "toy.over");
        var spy = new RuleSpy();
        var kernel = full.Replay(ModuleCatalog.Build([.. RuleToys.Modules(spy), new ReactingToyModule()]));
        var before = State(kernel);

        var step = RefusedTrigger(Run(kernel, spy, P, Trigger()), KernelErrorCodes.RuleProviderMissing);

        Assert.Equal(("toy.discount", "toy.over"), (Arg(step.Errors[0], "slot"), Arg(step.Errors[0], "provider")));
        Assert.Equal(before, State(kernel));
    }

    [Fact]
    public void M1_an_exclusive_slot_without_a_provider_asked_in_a_reactor_refuses_the_triggering_step_with_no_provider()
    {
        var (kernel, spy) = Kernel();
        var before = State(kernel);

        RefusedTrigger(Run(kernel, spy, P, Trigger(ReactingToyModule.AskNone)), KernelErrorCodes.NoProvider);

        Assert.Equal(before, State(kernel));
    }

    [Fact]
    public void M1_the_refusal_is_the_triggering_steps_even_when_the_trigger_is_not_the_first_step()
    {
        var (kernel, _) = Kernel();
        GivenBound(kernel, "toy.over");
        var first = new SetLoyalty(Id(), "C9", 3m);
        var trigger = Trigger();

        var result = kernel.Execute(P, CommandPlan.Of(first, trigger));

        Assert.False(result.Committed);
        Assert.Equal(2, result.Steps.Count);
        Assert.True(result.Steps[0].Succeeded);
        Assert.Equal(trigger, result.Steps[1].Command);
        Assert.Equal(KernelErrorCodes.RuleResultInvalid, Assert.Single(result.Steps[1].Errors).Code);
        Assert.Null(kernel.State<LoyaltyState>(RuleToys.Loyalty(RuleToys.A, "C9")));
    }

    [Fact]
    public void M1_other_exceptions_from_a_reactor_are_unchanged_and_still_escape()
    {
        var (kernel, _) = Kernel();
        var before = State(kernel);

        var thrown = Assert.Throws<InvalidOperationException>(() => kernel.Execute(P, CommandPlan.Of(Trigger(ReactingToyModule.Crash))));

        Assert.Equal(ReactingToyModule.CrashText, thrown.Message);
        Assert.Equal(before, State(kernel));
    }
}

/// <summary><c>toy.trigger(customer, ask)</c>: emits <c>toy.triggered</c>, which the sync reactor answers with <c>toy.follow</c>.</summary>
[ContractName("toy.trigger")]
public sealed record ToyTrigger(Guid CommandId, string Customer, string Ask) : Command(CommandId);

[ContractName("toy.triggered")]
public sealed record ToyTriggered(Guid Trigger, string Customer, string Ask) : Event;

/// <summary>The reactor's follow-up: the percent the rule answered and the loyalty percent the reactor read.</summary>
[ContractName("toy.follow")]
public sealed record ToyFollow(Guid CommandId, decimal Percent, decimal Loyalty) : Command(CommandId);

[ContractName("toy.followed")]
public sealed record ToyFollowed(decimal Percent, decimal Loyalty) : Event;

/// <summary>
/// <c>toy.reacting</c>: a sync reactor on <c>toy.triggered</c> that reads <c>toy-loyalty/{company}:{customer}</c>, then
/// asks <c>toy.discount</c> (or the empty exclusive slot <c>toy.none</c>, or throws), and returns <c>toy.follow</c>.
/// </summary>
public sealed class ReactingToyModule : IModule
{
    public const string AskDiscount = "discount";
    public const string AskNone = "none";
    public const string Crash = "crash";
    public const string CrashText = "reactor bug 41c2";

    public string Name => "toy.reacting";

    public void Register(IModuleBuilder builder) => builder
        .Event<ToyTriggered>()
        .Event<ToyFollowed>()
        .Projection<ToyTriggered>("toy-trigger", (_, e) => e as ToyTriggered)
        .Projection<ToyFollowed>("toy-follow", (_, e) => e as ToyFollowed)
        .Handle<ToyTrigger>((c, _) => Decision.Emit(StreamId.For("toy-trigger", c.CommandId), new ToyTriggered(c.CommandId, c.Customer, c.Ask)))
        .Handle<ToyFollow>((c, _) => Decision.Emit(StreamId.For("toy-follow", c.CommandId), new ToyFollowed(c.Percent, c.Loyalty)))
        .React<ToyTriggered>(new Reactor());

    private sealed class Reactor : ISyncReactor<ToyTriggered>
    {
        public IEnumerable<Command> React(ToyTriggered @event, IReadContext reads)
        {
            var loyalty = reads.Get<LoyaltyState>(RuleToys.Loyalty(reads.Context.Company, @event.Customer))?.Percent ?? 0m;
            var request = new DiscountRequest(reads.Context.Company, @event.Customer);
            var percent = @event.Ask switch
            {
                AskNone => reads.Provide(RuleToys.None, request).Percent,
                Crash => throw new InvalidOperationException(CrashText),
                _ => reads.Provide(RuleToys.Discount, request).Percent,
            };
            var id = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes("toy.follow:" + @event.Trigger.ToString("D"))).AsSpan(0, 16));
            return [new ToyFollow(id, percent, loyalty)];
        }
    }
}
