using System.Data.Common;
using System.Text.RegularExpressions;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Rules.RuleHarness;

namespace NewDay.Kernel.Tests.Rules;

/// <summary>
/// docs/specs/rule-bindings.md RB46 and RB47 (#1044): a fault of the platform that a decision rule meets leaves the kernel as
/// the same fault in a handler does; what is the provider's own failure stays <c>kernel.rule-provider-failed</c>.
/// </summary>
public sealed class RulePlatformFaultTests
{
    private Exception? _fault;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private InMemoryKernel Start(FaultPlace place)
    {
        var kernel = new InMemoryKernel(RuleToys.Modules(new RuleSpy(), new FaultToyModule(place, () => _fault)));
        GivenBound(kernel, FaultToyModule.Provider);
        return kernel;
    }

    private static Exception Fault(string kind) => kind switch
    {
        "database" => new DatabaseGoneException(),
        "timeout" => new TimeoutException("the database did not answer in time"),
        _ => new PersonalDataKeyMissingException("the key is gone"),
    };

    public static TheoryData<FaultPlace, string> PlacesAndFaults()
    {
        var data = new TheoryData<FaultPlace, string>();
        foreach (var place in Enum.GetValues<FaultPlace>())
        {
            foreach (var fault in new[] { "database", "timeout", "lost key" })
            {
                data.Add(place, fault);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(PlacesAndFaults))]
    public void RB46_a_fault_of_the_platform_leaves_the_kernel_the_same_from_a_rule_as_from_a_handler(FaultPlace place, string kind)
    {
        // [SCENARIO] RB46; the handler rows are what the rule rows are compared with.
        var kernel = Start(place);
        var plan = CommandPlan.Of(new QuoteWithFault(Id()));
        var before = State(kernel);

        _fault = Fault(kind);
        Assert.Same(_fault, Assert.ThrowsAny<Exception>(() => kernel.Simulate(P, plan)));
        Assert.Same(_fault, Assert.ThrowsAny<Exception>(() => kernel.Execute(P, plan)));
        Assert.Equal(before, State(kernel));

        // The caller sends the same plan again when the fault is gone.
        _fault = null;
        var again = kernel.Execute(P, plan);
        Assert.True(again.Committed, Errors(again));
        Assert.False(again.Duplicate);
    }

    [Theory]
    [InlineData(FaultPlace.BoundProvider, "database")]
    [InlineData(FaultPlace.BoundProvider, "timeout")]
    [InlineData(FaultPlace.BoundProvider, "lost key")]
    [InlineData(FaultPlace.Refinement, "database")]
    public async Task RB46_the_read_side_lets_it_through_too(FaultPlace place, string kind)
    {
        // [SCENARIO] RB46, a read-side session: in a discovery pass and in a real one.
        var kernel = Start(place);
        var session = await ReadSideRules.For(kernel.Catalog, kernel, P).OpenAsync([RuleToys.DiscountSlot], 0, Ct);
        _fault = Fault(kind);

        foreach (var discovery in new[] { true, false })
        {
            session.BeginPass(discovery);
            Assert.Same(_fault, Assert.ThrowsAny<Exception>(() => session.Provide(RuleToys.Discount, new DiscountRequest(RuleToys.A, "C1"))));
        }
    }

    [Theory]
    [InlineData("database")]
    [InlineData("timeout")]
    [InlineData("lost key")]
    public async Task RB46_a_fault_in_a_providers_prefetch_comes_out_of_the_discovery_pass(string kind)
    {
        // [SCENARIO] RB46: only a discovery pass of the read side runs a prefetch.
        var kernel = new InMemoryKernel(RuleToys.Modules(new RuleSpy(), new PrefetchFaultModule(() => _fault)));
        GivenBound(kernel, PrefetchFaultModule.Provider);
        var session = await ReadSideRules.For(kernel.Catalog, kernel, P).OpenAsync([RuleToys.DiscountSlot], 0, Ct);
        Assert.True(session.NeedsDiscovery);
        _fault = Fault(kind);

        session.BeginPass(discovery: true);

        Assert.Same(_fault, Assert.ThrowsAny<Exception>(() => session.Provide(RuleToys.Discount, new DiscountRequest(RuleToys.A, "C1"))));
    }

    [Theory]
    [InlineData(FaultPlace.BoundProvider, FaultToyModule.Provider)]
    [InlineData(FaultPlace.Refinement, "toy.fault")]
    public void RB47_a_pattern_that_takes_too_long_stays_the_providers_failure(FaultPlace place, string named)
    {
        // [SCENARIO] RB47: RegexMatchTimeoutException is a TimeoutException, but it speaks of a text and its pattern.
        var kernel = Start(place);
        _fault = new RegexMatchTimeoutException();

        var error = Refusal(kernel.Execute(P, CommandPlan.Of(new QuoteWithFault(Id()))), KernelErrorCodes.RuleProviderFailed);

        Assert.Equal(named, Arg(error, "provider"));
    }

    /// <summary>A named provider whose prefetch meets what <paramref name="meets"/> gives.</summary>
    private sealed class PrefetchFaultModule(Func<Exception?> meets) : IModule, IChainedProvider<DiscountRequest, DiscountResult>, IRulePrefetch<DiscountRequest>
    {
        public const string Provider = "toy.prefetch-faulty";

        public string Name => "toy.prefetch-fault";

        public void Register(IModuleBuilder builder) =>
            builder.Rule(RuleToys.Discount, new RuleProviderDefinition(Provider, RuleToys.T(Provider, Provider), RuleToys.T(Provider, Provider)), this);

        public IReadOnlyList<StreamId> Prefetch(DiscountRequest request) => meets() is { } fault ? throw fault : [];

        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads) => previous;
    }

    private sealed class DatabaseGoneException() : DbException("the connection is gone");
}
