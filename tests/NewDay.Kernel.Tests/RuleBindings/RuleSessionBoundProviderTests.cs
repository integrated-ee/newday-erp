using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// <see cref="IRuleSession.BoundProvider"/>: the provider the company's binding of a slot names, as loaded when the
/// session opened; null for no binding, <c>built-in</c>, a slot not opened and a tenant-wide session (#549 review).
/// </summary>
public sealed class RuleSessionBoundProviderTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IRuleSession> OpenAsync(InMemoryKernel kernel, IReadOnlyList<string> slots, CommandContext? context = null) =>
        ReadSideRules.For(kernel.Catalog, kernel, context ?? P).OpenAsync(slots, 0, Ct);

    [Fact]
    public async Task Names_the_bound_provider_of_an_opened_slot()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);

        Assert.Equal("toy.flat-five", session.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Names_the_latest_binding_not_the_first()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        GivenBound(kernel, "toy.plus-five");

        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);

        Assert.Equal("toy.plus-five", session.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Is_as_loaded_at_open_a_later_binding_does_not_change_it()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);

        GivenBound(kernel, "toy.plus-five");

        Assert.Equal("toy.flat-five", session.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Is_null_without_a_binding()
    {
        var (kernel, _) = GToy();

        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);

        Assert.Null(session.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Is_null_when_only_another_company_binds_the_slot()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five", PInB);

        var inA = await OpenAsync(kernel, [RuleToys.DiscountSlot]);
        var inB = await OpenAsync(kernel, [RuleToys.DiscountSlot], PInB);

        Assert.Null(inA.BoundProvider(RuleToys.DiscountSlot));
        Assert.Equal("toy.flat-five", inB.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Is_null_when_the_binding_is_built_in()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        GivenBound(kernel, RuleBindings.BuiltIn);

        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);

        Assert.Null(session.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Is_null_for_a_slot_not_opened_even_when_it_is_bound()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, ["toy.region"]);

        Assert.Null(session.BoundProvider(RuleToys.DiscountSlot));
        Assert.Null(session.BoundProvider("toy.region"));
        Assert.Null(session.BoundProvider("toy.nothing"));
    }

    [Fact]
    public async Task Is_null_for_a_tenant_wide_session_even_when_a_company_binds_the_slot()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");

        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot], TenantWide);

        Assert.Null(session.BoundProvider(RuleToys.DiscountSlot));
    }

    [Fact]
    public async Task Reads_nothing()
    {
        var (kernel, _) = GToy();
        GivenBound(kernel, "toy.flat-five");
        var session = await OpenAsync(kernel, [RuleToys.DiscountSlot]);
        var before = session.Reads.ToArray();

        _ = session.BoundProvider(RuleToys.DiscountSlot);
        _ = session.BoundProvider("toy.region");

        Assert.Equal(before, session.Reads);
    }
}
