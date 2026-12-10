using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md RBE16 (review of #554) and ADR 0041 item 1 ("a failed check is the typed error
/// <c>kernel.rule-result-invalid</c>, never a crash"): a provider step that returns null is
/// <c>kernel.rule-provider-failed</c>; a <c>Check</c> that throws is <c>kernel.rule-result-invalid</c>; a rule prefetch
/// that throws is <c>kernel.rule-provider-failed</c>; all on the command side and the read side. RBE16 item 3: no
/// tenant-wide binding. Every command is simulated before it executes (<see cref="RuleHarness.Run"/>), so an exception
/// from either path fails the test.
/// </summary>
public sealed class RuleRobustnessTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Texts an escaped <see cref="NullReferenceException"/> would put into a refusal.</summary>
    private static readonly string[] NullReferenceTexts = ["Object reference", "NullReference", "null reference"];

    private static Task<IRuleSession> OpenAsync(InMemoryKernel kernel, IReadOnlyList<string> slots, CommandContext? context = null) =>
        ReadSideRules.For(kernel.Catalog, kernel, context ?? P).OpenAsync(slots, 0, Ct);

    /// <summary>Runs a read-side computation as §3 says a caller does (discovery, load, real passes until loaded).</summary>
    private static async Task<T> ComputeAsync<T>(IRuleSession session, Func<IRuleSession, T> compute)
    {
        if (session.NeedsDiscovery)
        {
            session.BeginPass(discovery: true);
            _ = compute(session);
            await session.LoadPendingAsync(Ct);
        }

        for (var pass = 0; ; pass++)
        {
            session.BeginPass(discovery: false);
            try
            {
                return compute(session);
            }
            catch (StreamNotLoadedException)
            {
                Assert.True(pass < 100, "A real pass must converge.");
                await session.LoadPendingAsync(Ct);
            }
        }
    }

    private static void AssertNoNullReferenceText(TypedError error)
    {
        var text = KernelJson.Canonical(error);
        foreach (var leak in NullReferenceTexts)
        {
            Assert.DoesNotContain(leak, text, StringComparison.OrdinalIgnoreCase);
        }
    }

    // ---- 1. A provider step that returns null ---------------------------------------------------------------------

    [Fact]
    public void RBE16_a_bound_provider_returning_null_is_refused_as_provider_failed_not_a_crash()
    {
        // RBE16 item 1: null result -> kernel.rule-provider-failed. A naive engine passes null to the slot's check, whose
        // `r.Percent` throws NullReferenceException (a crash, or rule-result-invalid once checks are guarded).
        var (kernel, spy) = GToy(s => new NullToyModule(s));
        GivenBound(kernel, NullToyModule.Provider);
        var before = kernel.Log.Count;

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleProviderFailed);

        Assert.Null(error.Field);
        Assert.Equal("provider-total", error.Rule);
        Assert.Equal((RuleToys.DiscountSlot, NullToyModule.Provider), (Arg(error, "slot"), Arg(error, "provider")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        AssertNoNullReferenceText(error);
        Assert.Equal(1, spy[NullToyModule.Provider]); // the execution ran the provider (the spy was reset after simulate)
        Assert.Equal(before, kernel.Log.Count);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DiscountQuoted);
    }

    [Fact]
    public void RBE16_a_refinement_returning_null_is_refused_as_provider_failed_naming_its_module()
    {
        // RBE16 item 1 for a refinement step (§2: provider = the refinement's module name). Unbound.
        var (kernel, spy) = GToy(s => new NullRefinementToyModule(s));

        var error = Refusal(Run(kernel, spy, P, Quote()), KernelErrorCodes.RuleProviderFailed);

        Assert.Equal((RuleToys.DiscountSlot, NullRefinementToyModule.ModuleName), (Arg(error, "slot"), Arg(error, "provider")));
        AssertNoNullReferenceText(error);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DiscountQuoted);
    }

    [Fact]
    public async Task RBE16_a_bound_provider_returning_null_refuses_on_the_read_side_too()
    {
        // RBE16 item 1, read side: a typed RuleRefusedException, never a NullReferenceException.
        var (kernel, _) = GToy(s => new NullToyModule(s));
        GivenBound(kernel, NullToyModule.Provider);
        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);

        var refused = await Assert.ThrowsAsync<RuleRefusedException>(
            () => ComputeAsync(session, s => s.Provide(RuleToys.Discount, new DiscountRequest(RuleToys.A, "C1")).Percent));

        Assert.Equal(KernelErrorCodes.RuleProviderFailed, refused.Error.Code);
        Assert.Equal((RuleToys.DiscountSlot, NullToyModule.Provider), (refused.Error.Args?["slot"], refused.Error.Args?["provider"]));
        AssertNoNullReferenceText(refused.Error);
    }

    // ---- 2. A check that throws -----------------------------------------------------------------------------------

    [Fact]
    public void RBE16_a_check_that_throws_refuses_with_rule_result_invalid_not_a_crash()
    {
        // ADR 0041 item 1 and RBE16 item 1: the slot `toy.fragile` has a check that dereferences a null member of the
        // result (a real NullReferenceException inside Check). The bound provider's result makes it throw.
        var (kernel, spy) = GToy(s => new FragileToyModule(s), s => new FragileProvidersToyModule(s));
        Given(kernel, P, new SetRuleBinding(Id(), FragileToyModule.Slot, FragileProvidersToyModule.Noteless));
        var before = kernel.Log.Count;

        var error = Refusal(Run(kernel, spy, P, new QuoteFragile(Id(), "C1")), KernelErrorCodes.RuleResultInvalid);

        Assert.Null(error.Field);
        Assert.Equal("rule-result-valid", error.Rule);
        Assert.Equal((FragileToyModule.Slot, FragileProvidersToyModule.Noteless), (Arg(error, "slot"), Arg(error, "provider")));
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
        Assert.Equal(1, spy[FragileProvidersToyModule.Noteless]);
        Assert.Equal(before, kernel.Log.Count);
        Assert.DoesNotContain(kernel.Log, e => e.Event is FragileQuoted);
    }

    [Fact]
    public void RBE16_the_same_slot_answers_when_its_check_does_not_throw()
    {
        // Control for the test above: the fixture itself works, so the refusal comes from the throwing check only.
        var (kernel, spy) = GToy(s => new FragileToyModule(s), s => new FragileProvidersToyModule(s));
        Given(kernel, P, new SetRuleBinding(Id(), FragileToyModule.Slot, FragileProvidersToyModule.Noted));

        var result = Run(kernel, spy, P, new QuoteFragile(Id(), "C1"));

        Assert.True(result.Committed, Errors(result));
        Assert.Equal(4m, Assert.IsType<FragileQuoted>(Assert.Single(result.Events).Event).Percent);
    }

    [Fact]
    public async Task RBE16_a_check_that_throws_refuses_on_the_read_side_too()
    {
        // RBE16 item 1, read side.
        var (kernel, _) = GToy(s => new FragileToyModule(s), s => new FragileProvidersToyModule(s));
        Given(kernel, P, new SetRuleBinding(Id(), FragileToyModule.Slot, FragileProvidersToyModule.Noteless));
        var session = await OpenAsync(kernel, [FragileToyModule.Slot]);

        var refused = await Assert.ThrowsAsync<RuleRefusedException>(
            () => ComputeAsync(session, s => s.Provide(FragileToyModule.Fragile, new FragileRequest(RuleToys.A, "C1")).Percent));

        Assert.Equal(KernelErrorCodes.RuleResultInvalid, refused.Error.Code);
        Assert.Equal((FragileToyModule.Slot, FragileProvidersToyModule.Noteless), (refused.Error.Args?["slot"], refused.Error.Args?["provider"]));
    }

    // ---- 3. A prefetch that throws --------------------------------------------------------------------------------

    [Fact]
    public async Task RBE16_a_prefetch_that_throws_refuses_the_read_as_provider_failed()
    {
        // RBE16 item 1: a throwing IRulePrefetch is kernel.rule-provider-failed. The bound provider has a prefetch, so
        // the session needs a discovery pass, where the prefetch runs.
        var (kernel, spy) = GToy(s => new PrefetchThrowsToyModule(s));
        GivenBound(kernel, PrefetchThrowsToyModule.Provider);
        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);
        Assert.True(session.NeedsDiscovery, "A bound provider with a prefetch needs a discovery pass (§3).");

        var refused = await Assert.ThrowsAsync<RuleRefusedException>(
            () => ComputeAsync(session, s => s.Provide(RuleToys.Discount, new DiscountRequest(RuleToys.A, "C1")).Percent));

        Assert.Equal(KernelErrorCodes.RuleProviderFailed, refused.Error.Code);
        Assert.Equal("provider-total", refused.Error.Rule);
        Assert.Equal((RuleToys.DiscountSlot, PrefetchThrowsToyModule.Provider), (refused.Error.Args?["slot"], refused.Error.Args?["provider"]));
        Assert.DoesNotContain(PrefetchThrowsToyModule.Secret, KernelJson.Canonical(refused.Error), StringComparison.Ordinal);
    }

    [Fact]
    public void RBE16_a_prefetch_that_throws_never_crashes_a_command()
    {
        // RBE16 item 1 on the command side. The spec does not say whether the command side calls Prefetch, so either
        // outcome is accepted: the provider answers (5, the prefetch unused), or kernel.rule-provider-failed. Never an
        // exception out of Simulate or Execute, never another code, never the exception's text.
        var (kernel, spy) = GToy(s => new PrefetchThrowsToyModule(s));
        GivenBound(kernel, PrefetchThrowsToyModule.Provider);

        var result = Run(kernel, spy, P, Quote());

        if (result.Committed)
        {
            Assert.Equal(PrefetchThrowsToyModule.Answer, Percent(result));
        }
        else
        {
            var error = Refusal(result, KernelErrorCodes.RuleProviderFailed);
            Assert.Equal(PrefetchThrowsToyModule.Provider, Arg(error, "provider"));
            Assert.DoesNotContain(PrefetchThrowsToyModule.Secret, KernelJson.Canonical(error), StringComparison.Ordinal);
        }
    }

    // ---- 4. No tenant-wide binding ---------------------------------------------------------------------------------

    [Theory]
    [InlineData("toy.flat-five")]
    [InlineData("built-in")]
    public void RBE16_rule_binding_set_in_a_tenant_wide_context_is_refused_and_writes_nothing(string provider)
    {
        // RBE16 item 3: rule-binding.set without a company is a typed refusal and nothing is written. The code is not
        // named by the spec; it is a rule-binding.* or kernel.* code, or the existing AccessErrorCodes.CompanyRequired.
        // The field names the company (or the context).
        var (kernel, spy) = GToy();
        var log = kernel.Log.Count;
        var versions = kernel.RecordVersions.Count;

        var result = Run(kernel, spy, TenantWide, Bind(provider));

        Assert.False(result.Succeeded);
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal(AccessErrorCodes.CompanyRequired, error.Code); // RBE16 ruling: the existing company-required refusal
        Assert.Equal("companyId", error.Field);
        Assert.Empty(result.Events);
        Assert.Empty(result.Records);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(versions, kernel.RecordVersions.Count);
        Assert.DoesNotContain(kernel.RecordVersions, v => v.Record.ToString().StartsWith(RuleBindings.Category + "/", StringComparison.Ordinal));
        Assert.Null(kernel.State<RuleBindingState>(RuleBindings.RecordOf(new CompanyId(Guid.Empty), RuleToys.DiscountSlot)));

        // Company A is unaffected: it still quotes the built-in 0.
        Assert.Equal(0m, Percent(Run(kernel, spy, P, Quote())));
    }
}

// ---- Fixtures (RBE16) --------------------------------------------------------------------------------------------------

/// <summary><c>toy.nullish</c>: rule provider <c>toy.null</c>, which returns null.</summary>
public sealed class NullToyModule(RuleSpy spy) : IModule
{
    public const string Provider = "toy.null";

    public string Name => "toy.nullish";

    public void Register(IModuleBuilder builder) => builder.Rule(
        RuleToys.Discount,
        new RuleProviderDefinition(Provider, RuleToys.T("Null", "Null"), RuleToys.T("Returns nothing.", "Ei tagasta midagi.")),
        new NullStep(spy, Provider));
}

/// <summary><c>toy.null-refinement</c>: an unnamed ordinary refinement of <c>toy.discount</c> that returns null.</summary>
public sealed class NullRefinementToyModule(RuleSpy spy) : IModule
{
    public const string ModuleName = "toy.null-refinement";

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder) => builder.Provide(RuleToys.Discount, new NullStep(spy, ModuleName));
}

internal sealed class NullStep(RuleSpy spy, string name) : IChainedProvider<DiscountRequest, DiscountResult>
{
    public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
    {
        spy.Hit(name);
        return null!;
    }
}

/// <summary>
/// <c>toy.prefetch-bad</c>: rule provider <c>toy.prefetch-throws</c>, which answers 5 but whose prefetch throws
/// <see cref="InvalidOperationException"/> with <see cref="Secret"/>.
/// </summary>
public sealed class PrefetchThrowsToyModule(RuleSpy spy) : IModule
{
    public const string Provider = "toy.prefetch-throws";
    public const string Secret = "secret prefetch detail 91c4";
    public const decimal Answer = 5m;

    public string Name => "toy.prefetch-bad";

    public void Register(IModuleBuilder builder) => builder.Rule(
        RuleToys.Discount,
        new RuleProviderDefinition(Provider, RuleToys.T("Prefetch throws", "Eellaadimine viskab"), RuleToys.T("Its prefetch throws.", "Selle eellaadimine viskab.")),
        new Step(spy));

    private sealed class Step(RuleSpy spy) : IChainedProvider<DiscountRequest, DiscountResult>, IRulePrefetch<DiscountRequest>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
        {
            spy.Hit(Provider);
            return new DiscountResult(Answer);
        }

        public IReadOnlyList<StreamId> Prefetch(DiscountRequest request) => throw new InvalidOperationException(Secret);
    }
}

[ContractName("toy.fragile-request")]
public sealed record FragileRequest(CompanyId Company, string Customer) : IRuleRequest;

[ContractName("toy.fragile-result")]
public sealed record FragileResult(decimal Percent, string? Note);

/// <summary><c>toy.quote-fragile(customer)</c>: asks <c>toy.fragile</c> and emits <c>toy.fragile-quoted(percent)</c>.</summary>
[ContractName("toy.quote-fragile")]
public sealed record QuoteFragile(Guid CommandId, string Customer) : Command(CommandId);

[ContractName("toy.fragile-quoted")]
public sealed record FragileQuoted(decimal Percent) : Event;

/// <summary>
/// <c>toy.fragile</c>: declares the decision rule <c>toy.fragile</c>, whose check dereferences the result's
/// <see cref="FragileResult.Note"/>: a result without a note makes the check throw <see cref="NullReferenceException"/>.
/// </summary>
public sealed class FragileToyModule(RuleSpy spy) : IModule
{
    public const string Slot = "toy.fragile";

    public static readonly ProviderSlot<FragileRequest, FragileResult> Fragile = ProviderSlot.Chained<FragileRequest, FragileResult>(
        Slot,
        _ => new(0m, string.Empty),
        (_, r) => r.Note!.Length > 100 ? "A note is at most 100 characters." : null);

    public RuleSpy Spy { get; } = spy;

    public string Name => "toy.fragile";

    public void Register(IModuleBuilder builder) => builder
        .DecisionRule(Fragile, RuleToys.T("Fragile discount", "Habras allahindlus"), RuleToys.T("A rule whose check can throw.", "Reegel, mille kontroll võib visata."))
        .Event<FragileQuoted>()
        .Projection<FragileQuoted>("toy-fragile-quote", (_, e) => e as FragileQuoted)
        .Handle<QuoteFragile>((c, reads) =>
        {
            var result = reads.Provide(Fragile, new FragileRequest(reads.Context.Company, c.Customer));
            return Decision.Emit(StreamId.For("toy-fragile-quote", c.CommandId), new FragileQuoted(result.Percent));
        });
}

/// <summary>
/// <c>toy.fragile-providers</c>: rule providers on <c>toy.fragile</c>: <c>toy.noteless</c> (3, no note: the check throws)
/// and <c>toy.noted</c> (4, a note: the check passes).
/// </summary>
public sealed class FragileProvidersToyModule(RuleSpy spy) : IModule
{
    public const string Noteless = "toy.noteless";
    public const string Noted = "toy.noted";

    public string Name => "toy.fragile-providers";

    public void Register(IModuleBuilder builder) => builder
        .Rule(FragileToyModule.Fragile, new RuleProviderDefinition(Noteless, RuleToys.T("No note", "Märkuseta"), RuleToys.T("Answers 3 without a note.", "Vastab 3 ilma märkuseta.")), new Step(spy, Noteless, new FragileResult(3m, null)))
        .Rule(FragileToyModule.Fragile, new RuleProviderDefinition(Noted, RuleToys.T("With a note", "Märkusega"), RuleToys.T("Answers 4 with a note.", "Vastab 4 märkusega.")), new Step(spy, Noted, new FragileResult(4m, "ok")));

    private sealed class Step(RuleSpy spy, string name, FragileResult answer) : IChainedProvider<FragileRequest, FragileResult>
    {
        public FragileResult Provide(FragileRequest request, FragileResult previous, IReadContext reads)
        {
            spy.Hit(name);
            return answer;
        }
    }
}
