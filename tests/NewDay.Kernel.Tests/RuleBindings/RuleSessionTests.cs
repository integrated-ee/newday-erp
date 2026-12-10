using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md §3 read-side rule sessions over committed state (RB60–RB70) and decisions 10–13 on the
/// read side: bindings loaded at open, <c>Reads</c> as the basis (existing bindings of every opened slot, every
/// provider read with absent streams at @0), the discovery / load / real passes, the cap <c>64 + 2 × n</c> without
/// bindings, and the typed refusals as <see cref="RuleRefusedException"/>. In memory (the kernel is the state store).
/// </summary>
public sealed class RuleSessionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string[] Slots => [RuleToys.DiscountSlot];

    private static Task<IRuleSession> OpenAsync(InMemoryKernel kernel, IReadOnlyList<string> slots, int scaleItems = 0, CommandContext? context = null, ModuleCatalog? catalog = null) =>
        ReadSideRules.For(catalog ?? kernel.Catalog, kernel, context ?? P).OpenAsync(slots, scaleItems, Ct);

    private static DiscountRequest Ask(string customer, CompanyId? company = null) => new(company ?? RuleToys.A, customer);

    /// <summary>How a computation ran (§3's loop).</summary>
    private sealed record Passes(int Discovery, int Loads, int Real);

    /// <summary>Runs a computation as §3 says a caller does, counting the passes and loads.</summary>
    private static async Task<(T Value, Passes Passes)> ComputeAsync<T>(IRuleSession session, Func<IRuleSession, T> compute)
    {
        int discovery = 0, loads = 0, real = 0;
        if (session.NeedsDiscovery)
        {
            session.BeginPass(discovery: true);
            discovery++;
            _ = compute(session);
            await session.LoadPendingAsync(Ct);
            loads++;
        }

        while (true)
        {
            session.BeginPass(discovery: false);
            real++;
            try
            {
                return (compute(session), new Passes(discovery, loads, real));
            }
            catch (StreamNotLoadedException)
            {
                Assert.True(real < 1000, "A real pass must converge.");
                await session.LoadPendingAsync(Ct);
                loads++;
            }
        }
    }

    private static async Task<decimal> AnswerAsync(IRuleSession session, DiscountRequest request) =>
        (await ComputeAsync(session, s => s.Provide(RuleToys.Discount, request).Percent)).Value;

    // ---- RB60–RB63: bindings at open ------------------------------------------------------------------------------

    [Fact]
    public async Task RB60_unbound_the_session_is_built_in_answers_zero_and_reads_nothing()
    {
        // [SCENARIO] RB60
        var (kernel, spy) = GToy();

        var session = await OpenAsync(kernel, Slots);

        Assert.True(session.IsBuiltIn(RuleToys.DiscountSlot));
        Assert.False(session.NeedsDiscovery);
        Assert.Equal(0m, await AnswerAsync(session, Ask("C1")));
        Assert.Empty(session.Reads);
        Assert.Equal(0, spy.NamedCalls);
    }

    [Fact]
    public async Task RB61_bound_the_session_answers_with_the_provider_and_its_reads_are_the_binding()
    {
        // [SCENARIO] RB61
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, Slots);

        Assert.False(session.IsBuiltIn(RuleToys.DiscountSlot));
        Assert.Equal(5m, await AnswerAsync(session, Ask("C1")));
        Assert.Equal([BindingOfA + "@1"], session.Reads);
        Assert.Equal(1, spy["toy.flat-five"]);
    }

    [Fact]
    public async Task RB62_bound_back_to_built_in_the_session_is_built_in_but_its_reads_keep_the_binding_version()
    {
        // [SCENARIO] RB62
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        GivenBound(kernel, RuleBindings.BuiltIn);

        var session = await OpenAsync(kernel, Slots);

        Assert.True(session.IsBuiltIn(RuleToys.DiscountSlot));
        Assert.Equal([BindingOfA + "@2"], session.Reads);
        Assert.Equal(0m, await AnswerAsync(session, Ask("C1")));
    }

    [Fact]
    public async Task RB63_reads_hold_the_existing_binding_of_every_opened_slot_even_when_nothing_is_asked()
    {
        // [SCENARIO] RB63; unknown slot names are ignored.
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot, "toy.region", "toy.nothing"]);

        Assert.Equal([BindingOfA + "@1"], session.Reads);
    }

    [Fact]
    public async Task RB63_the_bindings_are_read_once_at_open_not_per_ask()
    {
        // ADR 0041 consequences: "a rule session loads each binding once when it opens".
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        var counting = new CountingStateStore(kernel);
        var session = await ReadSideRules.For(kernel.Catalog, counting, P).OpenAsync(Slots, 10, Ct);
        var atOpen = counting.GetCalls;

        var (answers, passes) = await ComputeAsync(session, s => Enumerable.Range(1, 10).Select(i => s.Provide(RuleToys.Discount, Ask("C" + i)).Percent).ToArray());

        Assert.Equal(Enumerable.Repeat(5m, 10), answers);
        Assert.Equal(1, passes.Real);
        Assert.Equal(atOpen, counting.GetCalls);
    }

    [Fact]
    public async Task A_session_of_another_company_never_sees_As_binding()
    {
        // Decision 13 / RB102 on the read side.
        var (kernel, spy) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, Slots, context: PInB);

        Assert.True(session.IsBuiltIn(RuleToys.DiscountSlot));
        Assert.Equal(0m, await AnswerAsync(session, Ask("C1", RuleToys.B)));
        Assert.Empty(session.Reads);
        Assert.Equal(0, spy.NamedCalls);
    }

    [Fact]
    public async Task A_session_asked_for_another_company_refuses_with_a_company_mismatch()
    {
        var (kernel, _) = GToy();
        var session = await OpenAsync(kernel, Slots);
        session.BeginPass(discovery: false);

        var refused = Assert.Throws<RuleRefusedException>(() => session.Provide(RuleToys.Discount, Ask("C1", RuleToys.B)));

        Assert.Equal(KernelErrorCodes.RuleCompanyMismatch, refused.Error.Code);
        Assert.Equal(RuleToys.B.Value.ToString("D"), refused.Error.Args?["company"]);
    }

    [Fact]
    public async Task A_tenant_wide_session_answers_built_in_plus_refinements_and_reads_no_binding()
    {
        // Decision 13: "In a tenant-wide context ... built-in plus refinements, with no binding read."
        var (kernel, spy) = GToy(s => new RoundToyModule(s));
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, Slots, context: TenantWide);

        Assert.Equal(1m, await AnswerAsync(session, Ask("C1", TenantWide.Company)));
        Assert.Empty(session.Reads);
        Assert.Equal(0, spy.NamedCalls);
    }

    // ---- RB64–RB66: loading on demand ------------------------------------------------------------------------------

    [Fact]
    public async Task RB64_a_provider_without_prefetch_stops_the_real_pass_and_answers_after_the_load()
    {
        // [SCENARIO] RB64
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));
        var session = await OpenAsync(kernel, Slots);
        Assert.False(session.NeedsDiscovery);

        session.BeginPass(discovery: false);
        var missing = Assert.Throws<StreamNotLoadedException>(() => session.Provide(RuleToys.Discount, Ask("C1")));
        Assert.Equal(RuleToys.Loyalty(RuleToys.A, "C1"), missing.Stream);

        await session.LoadPendingAsync(Ct);
        session.BeginPass(discovery: false);
        Assert.Equal(12m, session.Provide(RuleToys.Discount, Ask("C1")).Percent);
        Assert.Equal([BindingOfA + "@1", RuleToys.Loyalty(RuleToys.A, "C1") + "@1"], session.Reads);
    }

    [Fact]
    public async Task RB65_a_stream_that_does_not_exist_loads_as_absent_at_version_zero()
    {
        // [SCENARIO] RB65
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));
        var session = await OpenAsync(kernel, Slots);

        var (answer, passes) = await ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C2")).Percent);

        Assert.Equal(0m, answer);
        Assert.Equal(1, passes.Loads);
        Assert.Equal([BindingOfA + "@1", RuleToys.Loyalty(RuleToys.A, "C2") + "@0"], session.Reads);
    }

    [Fact]
    public async Task RB66_stream_not_loaded_passes_through_a_refinement_and_the_answer_then_includes_it()
    {
        // [SCENARIO] RB66
        var (kernel, _) = GToy(s => new RegionAdjustToyModule(s));
        Given(kernel, P, new SetRegion(Id(), RuleToys.RegionPercent));
        var session = await OpenAsync(kernel, Slots);
        Assert.False(session.IsBuiltIn(RuleToys.DiscountSlot)); // a refinement is installed

        session.BeginPass(discovery: false);
        var missing = Assert.Throws<StreamNotLoadedException>(() => session.Provide(RuleToys.Discount, Ask("C1")));
        Assert.Equal(RuleToys.RegionRecord(RuleToys.A), missing.Stream);

        await session.LoadPendingAsync(Ct);
        session.BeginPass(discovery: false);
        Assert.Equal(RuleToys.RegionPercent, session.Provide(RuleToys.Discount, Ask("C1")).Percent);
        Assert.Equal([RuleToys.RegionRecord(RuleToys.A) + "@1"], session.Reads);
    }

    [Fact]
    public async Task Reads_hold_only_the_last_real_pass_not_streams_of_earlier_passes()
    {
        // §3: "every stream a provider or refinement read during the last real pass".
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.loyalty");
        var session = await OpenAsync(kernel, Slots);

        _ = await ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent);
        var (answer, _) = await ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C2")).Percent);

        Assert.Equal(0m, answer);
        Assert.Equal([BindingOfA + "@1", RuleToys.Loyalty(RuleToys.A, "C2") + "@0"], session.Reads);
    }

    // ---- RB67–RB68: prefetch and the cap ---------------------------------------------------------------------------

    private static (InMemoryKernel Kernel, RuleSpy Spy) HundredCustomers(bool prefetch)
    {
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(new PricingToyModule(spy), new LoyaltyToyModule(spy, prefetch), new FlatToyModule(spy), new RegionToyModule(spy));
        GivenBound(kernel, "toy.loyalty");
        for (var i = 1; i <= 100; i += 2)
        {
            Given(kernel, P, new SetLoyalty(Id(), "C" + i, i % 50));
        }

        return (kernel, spy);
    }

    private static decimal[] Expected => [.. Enumerable.Range(1, 100).Select(i => i % 2 == 1 ? (decimal)(i % 50) : 0m)];

    private static decimal[] AllCustomers(IRuleSession session) =>
        [.. Enumerable.Range(1, 100).Select(i => session.Provide(RuleToys.Discount, Ask("C" + i)).Percent)];

    [Fact]
    public async Task RB67_with_a_prefetch_one_discovery_pass_one_load_and_one_real_pass_answer_100_customers()
    {
        // [SCENARIO] RB67
        var (kernel, spy) = HundredCustomers(prefetch: true);
        var session = await OpenAsync(kernel, Slots, scaleItems: 100);
        Assert.True(session.NeedsDiscovery);

        var (answers, passes) = await ComputeAsync(session, AllCustomers);

        Assert.Equal(Expected, answers);
        Assert.Equal(new Passes(1, 1, 1), passes);
        Assert.Equal(100, spy["toy.loyalty"]); // the discovery pass answers "before the provider" and never calls it
        Assert.Equal(101, session.Reads.Count);
        Assert.Equal(session.Reads.Order(StringComparer.Ordinal), session.Reads);
    }

    [Fact]
    public async Task RB67_a_discovery_pass_never_throws_stream_not_loaded()
    {
        var (kernel, spy) = HundredCustomers(prefetch: true);
        var session = await OpenAsync(kernel, Slots, scaleItems: 100);

        session.BeginPass(discovery: true);
        var answers = AllCustomers(session);

        Assert.Equal(Enumerable.Repeat(0m, 100), answers); // the result before the provider: built-in 0
        Assert.Equal(0, spy["toy.loyalty"]);
    }

    [Fact]
    public async Task RB67_the_same_computation_with_scale_zero_exceeds_the_cap_of_64()
    {
        var (kernel, _) = HundredCustomers(prefetch: true);
        var session = await OpenAsync(kernel, Slots, scaleItems: 0);

        var refused = await Assert.ThrowsAsync<RuleRefusedException>(() => ComputeAsync(session, AllCustomers));

        Assert.Equal(KernelErrorCodes.RuleReadsExceeded, refused.Error.Code);
        Assert.Equal("provider-reads-bounded", refused.Error.Rule);
        Assert.Equal("64", refused.Error.Args?["max"]);
        Assert.Equal("toy.discount", refused.Error.Args?["slot"]);
        Assert.Equal("rule-binding.set", refused.Error.Suggestion?.Command);
    }

    [Theory]
    [InlineData(64, true)]
    [InlineData(65, false)]
    public async Task RB68_a_provider_reading_more_than_64_streams_at_scale_zero_is_refused_and_bindings_do_not_count(int streams, bool fits)
    {
        // [SCENARIO] RB68: the binding exists (bound to toy.wide-reader) and is not counted, so 64 reads fit.
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(RuleToys.Modules(spy, new WideToyModule(spy, streams)));
        GivenBound(kernel, "toy.wide-reader");
        var session = await OpenAsync(kernel, Slots, scaleItems: 0);

        if (fits)
        {
            var (answer, _) = await ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent);
            Assert.Equal(0m, answer);
            Assert.Equal(65, session.Reads.Count); // 64 absent streams at @0 and the binding
            return;
        }

        var refused = await Assert.ThrowsAsync<RuleRefusedException>(() => ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent));
        Assert.Equal(KernelErrorCodes.RuleReadsExceeded, refused.Error.Code);
        Assert.Equal(("toy.discount", "toy.wide-reader", "64"), (refused.Error.Args?["slot"], refused.Error.Args?["provider"], refused.Error.Args?["max"]));
    }

    [Fact]
    public async Task RB68_the_cap_grows_by_two_per_scale_item()
    {
        var spy = new RuleSpy();
        var kernel = new InMemoryKernel(RuleToys.Modules(spy, new WideToyModule(spy, 70)));
        GivenBound(kernel, "toy.wide-reader");

        var three = await OpenAsync(kernel, Slots, scaleItems: 3); // 70 = 64 + 2 × 3
        var (answer, _) = await ComputeAsync(three, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent);
        Assert.Equal(0m, answer);

        var two = await OpenAsync(kernel, Slots, scaleItems: 2); // 68 < 70
        var refused = await Assert.ThrowsAsync<RuleRefusedException>(() => ComputeAsync(two, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent));
        Assert.Equal("68", refused.Error.Args?["max"]);
    }

    // ---- RB69–RB70 and the other refusals on the read side ---------------------------------------------------------

    [Fact]
    public async Task RB69_a_binding_to_an_uninstalled_provider_refuses_on_the_read_side()
    {
        // [SCENARIO] RB69
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        var spy = new RuleSpy();
        var withoutFlat = ModuleCatalog.Build([new PricingToyModule(spy), new LoyaltyToyModule(spy), new RegionToyModule(spy)]);
        var session = await OpenAsync(kernel, Slots, catalog: withoutFlat);

        var refused = await Assert.ThrowsAsync<RuleRefusedException>(() => ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent));

        Assert.Equal(KernelErrorCodes.RuleProviderMissing, refused.Error.Code);
        Assert.Equal("toy.flat-five", refused.Error.Args?["provider"]);
    }

    [Fact]
    public async Task RB69_invalid_results_and_throwing_providers_refuse_on_the_read_side_too()
    {
        foreach (var (provider, code) in new[] { ("toy.over", KernelErrorCodes.RuleResultInvalid), ("toy.throws", KernelErrorCodes.RuleProviderFailed) })
        {
            var (kernel, _) = GToy(s => new BadToyModule(s));
            GivenBound(kernel, provider);
            var session = await OpenAsync(kernel, Slots);

            var refused = await Assert.ThrowsAsync<RuleRefusedException>(() => ComputeAsync(session, s => s.Provide(RuleToys.Discount, Ask("C1")).Percent));

            Assert.Equal((code, provider), (refused.Error.Code, refused.Error.Args?["provider"]));
            Assert.DoesNotContain(BadToyModule.Secret, KernelJson.Canonical(refused.Error), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task D11_operation_canceled_passes_through_a_provider_step()
    {
        var (kernel, _) = GToy(s => new BadToyModule(s));
        GivenBound(kernel, "toy.cancels");
        var session = await OpenAsync(kernel, Slots);
        session.BeginPass(discovery: false);

        Assert.ThrowsAny<OperationCanceledException>(() => session.Provide(RuleToys.Discount, Ask("C1")));
    }

    [Fact]
    public async Task RB70_read_side_providers_follow_the_binding()
    {
        // [SCENARIO] RB70
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var inA = await kernel.Catalog.ProvideAsync(RuleToys.Discount, Ask("C1"), P, kernel, Ct);
        var inB = await kernel.Catalog.ProvideAsync(RuleToys.Discount, Ask("C1", RuleToys.B), PInB, kernel, Ct);

        Assert.Equal(5m, inA.Percent);
        Assert.Equal(0m, inB.Percent);
    }

    [Fact]
    public async Task RB70_read_side_providers_load_a_bound_providers_streams()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.loyalty");
        Given(kernel, P, new SetLoyalty(Id(), "C1", 12m));

        var answer = await kernel.Catalog.ProvideAsync(RuleToys.Discount, Ask("C1"), P, kernel, Ct);

        Assert.Equal(12m, answer.Percent);
    }
}
