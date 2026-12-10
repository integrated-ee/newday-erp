using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md "Invariants (property-tested)" RB100–RB107 and RB53, in memory, over random toy catalogs
/// (<see cref="RuleProps"/>: 0–3 ordinary and 0–2 statutory refinements, 0–4 named providers, random checks and
/// prefetches), random requests and random sequences of <c>rule-binding.set</c> per company, checked against the model
/// <see cref="RuleProps.Expect"/>. The PostgreSQL half is in NewDay.Kernel.Postgres.Tests (RuleBindingPostgresTests).
/// </summary>
public sealed class RuleBindingPropertyTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly string[] Customers = ["c1", "c2"];

    private static readonly Gen<PropStepSpec> Step = Gen.Select(Gen.Int[0, 2], Gen.Int[0, 30], Gen.Bool, (k, n, p) => new PropStepSpec(k, n, p));

    internal static readonly Gen<PropCatalog> Catalogs = Gen.Select(
        Step.Array[0, 3], Step.Array[0, 2], Step.Array[0, 4], Gen.Int[0, 5], Gen.Int[-40, 120],
        (o, s, n, init, max) => new PropCatalog(o, s, n, init, max < 0 ? null : max));

    /// <summary>One action: kind 0 binds (value picks built-in, a named provider or an unknown name), 1 sets data, 2 quotes.</summary>
    internal sealed record Act(int Kind, bool InB, int Customer, int Value)
    {
        public override string ToString() => $"{(Kind == 0 ? "bind" : Kind == 1 ? "data" : "quote")}({(InB ? "B" : "A")},{Customer},{Value})";
    }

    internal static readonly Gen<Act> Acts = Gen.Select(Gen.Int[0, 2], Gen.Bool, Gen.Int[0, 1], Gen.Int[0, 60], (k, b, c, v) => new Act(k, b, c, v));

    internal static string ProviderFor(PropCatalog spec, int value)
    {
        var pick = value % (spec.Named.Length + 2);
        return pick < spec.Named.Length ? RuleProps.Named(pick) : pick == spec.Named.Length ? RuleBindings.BuiltIn : RuleProps.Unknown;
    }

    internal static Command CommandOf(PropCatalog spec, Act act) => act.Kind switch
    {
        0 => new SetRuleBinding(Guid.NewGuid(), RuleProps.Slot, ProviderFor(spec, act.Value)),
        1 => new SetPropData(Guid.NewGuid(), Customers[act.Customer], act.Value),
        _ => new PropQuote(Guid.NewGuid(), Customers[act.Customer]),
    };

    [Fact]
    public void RB100_to_RB105_random_catalogs_and_bindings_answer_as_the_model_and_only_the_bound_provider_runs() =>
        Gen.Select(Catalogs, Acts.Array[1, 16], (c, a) => (Spec: c, Acts: a)).Sample(
            sample =>
            {
                var (spec, acts) = sample;
                var spy = new PropSpy();
                var kernel = new InMemoryKernel(RuleProps.Modules(spec, spy));
                var binding = new Dictionary<CompanyId, string> { [RuleToys.A] = RuleBindings.BuiltIn, [RuleToys.B] = RuleBindings.BuiltIn };
                var bindingVersion = new Dictionary<CompanyId, long> { [RuleToys.A] = 0, [RuleToys.B] = 0 };
                var data = new Dictionary<(CompanyId, string), decimal>();

                foreach (var act in acts)
                {
                    var context = act.InB ? PInB : P;
                    var company = context.Company;
                    var command = CommandOf(spec, act);
                    var simulated = kernel.Simulate(context, CommandPlan.Of(command));
                    spy.Reset();
                    var executed = kernel.Execute(context, CommandPlan.Of(command));
                    Assert.Equal(Describe(simulated), Describe(executed));

                    switch (command)
                    {
                        case SetRuleBinding bind when bind.Provider == RuleProps.Unknown:
                            Assert.Equal(RuleBindingErrorCodes.ProviderUnknown, Assert.Single(executed.Errors).Code);
                            break;
                        case SetRuleBinding bind:
                            Assert.True(executed.Committed, Errors(executed));
                            var changes = bind.Provider != binding[company] && !(bindingVersion[company] == 0 && bind.Provider == RuleBindings.BuiltIn);
                            Assert.Equal(changes ? 1 : 0, executed.Records.Count); // decision 5
                            if (changes)
                            {
                                binding[company] = bind.Provider;
                                bindingVersion[company]++;
                            }

                            break;
                        case SetPropData set:
                            Assert.True(executed.Committed, Errors(executed));
                            data[(company, set.Customer)] = set.Value;
                            break;
                        case PropQuote quote:
                            var expected = RuleProps.Expect(spec, binding[company], data.TryGetValue((company, quote.Customer), out var d) ? d : null);
                            var reads = Reads(executed);

                            // RB103: the binding stream (absent at 0) is in what decided, committed or refused.
                            Assert.Contains(RuleBindings.RecordOf(company, RuleProps.Slot) + "@" + bindingVersion[company], reads);

                            // RB101: at most one named provider ran, the bound one.
                            for (var n = 0; n < spec.Named.Length; n++)
                            {
                                var name = RuleProps.Named(n);
                                if (name != binding[company])
                                {
                                    Assert.Equal(0, spy[name]);
                                }
                            }

                            if (expected.Value is { } value)
                            {
                                Assert.True(executed.Committed, $"{spec}: expected {value}, got {Errors(executed)}");
                                var percent = Assert.IsType<PropQuoted>(Assert.Single(executed.Events).Event).Percent;
                                Assert.Equal(value, percent);

                                // RB105: nothing failing the check reaches the caller. Decision 7: the check runs on every
                                // provider step's result, never on the initial value, so it binds only when a step ran.
                                var stepRan = binding[company] != RuleBindings.BuiltIn || spec.Ordinary.Length > 0 || spec.Statutory.Length > 0;
                                Assert.True(!stepRan || spec.CheckMax is not { } max || percent <= max);

                                // RB100: unbound with no refinement is exactly the initial value.
                                if (binding[company] == RuleBindings.BuiltIn && spec.Ordinary.Length == 0 && spec.Statutory.Length == 0)
                                {
                                    Assert.Equal(spec.Initial, percent);
                                }

                                if (binding[company] != RuleBindings.BuiltIn)
                                {
                                    Assert.Equal(1, spy[binding[company]]);
                                }
                            }
                            else
                            {
                                var error = Assert.Single(executed.Errors);
                                Assert.Equal((KernelErrorCodes.RuleResultInvalid, expected.Failed), (error.Code, error.Args?["provider"]));
                                Assert.False(executed.Committed);
                            }

                            break;
                    }
                }
            },
            iter: 150);

    [Fact]
    public void RB102_a_binding_in_one_company_never_changes_an_answer_in_the_other() =>
        Gen.Select(Catalogs, Acts.Array[1, 12], (c, a) => (Spec: c, Acts: a)).Sample(
            sample =>
            {
                // The same sequence run twice: once as given, once with every binding of A dropped. B's quotes agree.
                var (spec, acts) = sample;
                string QuotesOfB(IEnumerable<Act> sequence)
                {
                    var kernel = new InMemoryKernel(RuleProps.Modules(spec, new PropSpy()));
                    var answers = new List<string>();
                    foreach (var act in sequence)
                    {
                        var result = kernel.Execute(act.InB ? PInB : P, CommandPlan.Of(CommandOf(spec, act)));
                        if (act.InB && act.Kind == 2)
                        {
                            answers.Add(result.Succeeded ? KernelJson.Canonical(result.Events.Select(e => e.Event)) : Assert.Single(result.Errors).Code);
                        }
                    }

                    return string.Join("|", answers);
                }

                Assert.Equal(QuotesOfB(acts), QuotesOfB(acts.Where(a => a.InB || a.Kind != 0)));
            },
            iter: 100);

    [Fact]
    public void RB53_RB106_re_simulating_every_committed_command_at_its_read_versions_gives_the_committed_decision() =>
        Gen.Select(Catalogs, Acts.Array[1, 12], (c, a) => (Spec: c, Acts: a)).Sample(
            sample =>
            {
                var (spec, acts) = sample;
                var kernel = new InMemoryKernel(RuleProps.Modules(spec, new PropSpy()));
                var committed = new List<(CommandContext Context, Command Command, ExecutionResult Result)>();
                foreach (var act in acts)
                {
                    var context = act.InB ? PInB : P;
                    var command = CommandOf(spec, act);
                    var result = kernel.Execute(context, CommandPlan.Of(command));
                    if (result.Committed)
                    {
                        committed.Add((context, command, result));
                    }
                }

                // The state at a command's recorded read versions is the state after the commands committed before it
                // (one writer); re-simulate it there.
                for (var k = 0; k < committed.Count; k++)
                {
                    var replay = new InMemoryKernel(RuleProps.Modules(spec, new PropSpy()));
                    foreach (var (context, command, _) in committed.Take(k))
                    {
                        Assert.True(replay.Execute(context, CommandPlan.Of(command)).Committed);
                    }

                    var again = replay.Simulate(committed[k].Context, CommandPlan.Of(committed[k].Command));
                    Assert.Equal(Describe(committed[k].Result), Describe(again));
                }
            },
            iter: 60);

    [Fact]
    public void Random_plans_of_bindings_and_quotes_keep_the_kernel_invariants()
    {
        // Simulate equals execute, a refused plan changes nothing, replay rebuilds state, one audit record per
        // committed step (KernelProperties), on G-TOY with every provider and a refinement and a statutory refinement.
        var providers = new[] { RuleBindings.BuiltIn, "toy.loyalty", "toy.flat-five", "toy.plus-five", "toy.over", "acme.other" };
        var commands = Gen.OneOf<Command>(
            Gen.Select(Gen.Guid, Gen.OneOf(providers), (id, p) => (Command)new SetRuleBinding(id, RuleToys.DiscountSlot, p)),
            Gen.Select(Gen.Guid, Gen.OneOf("C1", "C2"), Gen.Int[0, 120], (id, c, v) => (Command)new SetLoyalty(id, c, v)),
            Gen.Select(Gen.Guid, Gen.OneOf("C1", "C2"), (id, c) => (Command)new QuoteDiscount(id, c)));

        KernelProperties.Check(
            () =>
            {
                var spy = new RuleSpy();
                return new InMemoryKernel(RuleToys.Modules(spy, new RoundToyModule(spy), new LawToyModule(spy), new BadToyModule(spy)));
            },
            commands,
            iterations: 100);
    }

    // ---- Read side: RB103 (second half), RB104, RB107 --------------------------------------------------------------

    private static async Task<(string Answers, IReadOnlyList<string> Reads)> ComputeAsync(InMemoryKernel kernel, CommandContext context, int customers)
    {
        var session = await ReadSideRules.For(kernel.Catalog, kernel, context).OpenAsync([RuleProps.Slot], customers, Ct);
        string Run(IRuleSession s) => string.Join("|", Enumerable.Range(0, customers).Select(i =>
        {
            try
            {
                return s.Provide(Slot(kernel), new PropRequest(context.Company, Customers[i % Customers.Length])).Percent.ToString(System.Globalization.CultureInfo.InvariantCulture);
            }
            catch (RuleRefusedException e)
            {
                return e.Error.Code;
            }
        }));

        if (session.NeedsDiscovery)
        {
            session.BeginPass(discovery: true);
            _ = Run(session);
            await session.LoadPendingAsync(Ct);
        }

        for (var pass = 0; ; pass++)
        {
            Assert.True(pass < 100);
            session.BeginPass(discovery: false);
            try
            {
                return (Run(session), session.Reads);
            }
            catch (StreamNotLoadedException)
            {
                await session.LoadPendingAsync(Ct);
            }
        }
    }

    /// <summary>The kernel's rule slot: the one the owner module of this kernel's catalog holds.</summary>
    private static ProviderSlot<PropRequest, PropResult> Slot(InMemoryKernel kernel) =>
        SlotsByKernel.TryGetValue(kernel, out var slot) ? slot : throw new InvalidOperationException("Unknown kernel.");

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<InMemoryKernel, ProviderSlot<PropRequest, PropResult>> SlotsByKernel = [];

    private static InMemoryKernel Kernel(PropCatalog spec, bool prefetch, IEnumerable<Act> acts)
    {
        var modules = RuleProps.Modules(spec, new PropSpy(), prefetch);
        var kernel = new InMemoryKernel(modules);
        SlotsByKernel.Add(kernel, ((PropOwnerModule)modules[0]).Slot);
        foreach (var act in acts.Where(a => a.Kind != 2))
        {
            _ = kernel.Execute(act.InB ? PInB : P, CommandPlan.Of(CommandOf(spec, act)));
        }

        return kernel;
    }

    [Fact]
    public async Task RB107_prefetch_changes_nothing_but_the_number_of_passes() =>
        await Gen.Select(Catalogs, Acts.Array[0, 10], (c, a) => (Spec: c, Acts: a)).SampleAsync(
            async sample =>
            {
                var (spec, acts) = sample;
                var with = await ComputeAsync(Kernel(spec, prefetch: true, acts), P, 2);
                var without = await ComputeAsync(Kernel(spec, prefetch: false, acts), P, 2);

                Assert.Equal(with.Answers, without.Answers);
                Assert.Equal(with.Reads, without.Reads);
            },
            iter: 80);

    [Fact]
    public async Task RB103_RB104_changing_a_binding_or_any_stream_a_provider_read_changes_the_sessions_reads() =>
        await Gen.Select(Catalogs, Acts.Array[0, 10], Gen.Int[0, 60], (c, a, v) => (Spec: c, Acts: a, Value: v)).SampleAsync(
            async sample =>
            {
                var (spec, acts, value) = sample;
                var kernel = Kernel(spec, prefetch: true, acts);
                var (_, before) = await ComputeAsync(kernel, P, 2);
                Assert.Equal(before.Order(StringComparer.Ordinal), before);

                // Every provider read stream: a new version (or its creation when read at @0) changes the reads.
                var fresh = 1000 + value;
                foreach (var read in before.Where(r => r.StartsWith("prop-data/", StringComparison.Ordinal)).ToArray())
                {
                    var customer = read[(read.IndexOf(':', StringComparison.Ordinal) + 1)..read.IndexOf('@', StringComparison.Ordinal)];
                    var changed = kernel.Execute(P, CommandPlan.Of(new SetPropData(Guid.NewGuid(), customer, fresh++)));
                    Assert.True(changed.Committed);
                    var (_, after) = await ComputeAsync(kernel, P, 2);
                    Assert.NotEqual(before, after);
                    Assert.DoesNotContain(read, after);
                    before = after;
                }

                // The binding: created or moved to another version changes the reads too (RB103).
                var current = kernel.State<RuleBindingState>(RuleBindings.RecordOf(RuleToys.A, RuleProps.Slot))?.Provider;
                var next = current is null or RuleBindings.BuiltIn ? (spec.Named.Length > 0 ? RuleProps.Named(0) : null) : RuleBindings.BuiltIn;
                if (next is not null)
                {
                    Assert.True(kernel.Execute(P, CommandPlan.Of(new SetRuleBinding(Guid.NewGuid(), RuleProps.Slot, next))).Committed);
                    var (_, rebound) = await ComputeAsync(kernel, P, 2);
                    Assert.NotEqual(before, rebound);
                    Assert.Contains(rebound, r => r.StartsWith(RuleBindings.RecordOf(RuleToys.A, RuleProps.Slot).ToString() + "@", StringComparison.Ordinal));
                }
            },
            iter: 80);
}
