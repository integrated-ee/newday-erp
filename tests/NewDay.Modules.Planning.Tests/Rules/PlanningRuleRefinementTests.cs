using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Rules.RulesKit;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>
/// Unnamed (ordinary) refinements of <c>planning.sourcing-choice</c>, with no bound provider (#549 review): the
/// <c>planning.sourcing-declined</c> warning names no internal word, and a refinement that throws
/// <see cref="StreamNotLoadedException"/> for a stream the session cannot load ends the read instead of looping.
/// MRP23's given (COIL-1000 safety stock 40, SO-3 C1 COIL-1000 80 on 20 Dec), whose plan has one purchase proposal.
/// </summary>
public sealed class PlanningRuleRefinementTests
{
    /// <summary>A module adding one ordinary refinement to the sourcing slot; counts its calls.</summary>
    private sealed class RefinementModule(string name, Func<SourcingChoiceRequest, SourcingChoice, SourcingChoice> answer) : IModule
    {
        private int calls;

        private SourcingChoice Answer(SourcingChoiceRequest request, SourcingChoice previous)
        {
            Interlocked.Increment(ref calls);
            return answer(request, previous);
        }

        public int Calls => Volatile.Read(ref calls);

        public string Name => name;

        public void Register(IModuleBuilder builder)
        {
            ArgumentNullException.ThrowIfNull(builder);
            builder.Provide(PlanningRules.Sourcing, new Step(this), Refinement.Ordinary);
        }

        private sealed class Step(RefinementModule owner) : IChainedProvider<SourcingChoiceRequest, SourcingChoice>
        {
            public SourcingChoice Provide(SourcingChoiceRequest request, SourcingChoice previous, IReadContext reads)
            {
                return owner.Answer(request, previous);
            }
        }
    }

    private static InMemoryKernel Mrp23With(RefinementModule module)
    {
        var (k, _) = GPlan(new GPlanOptions { ExtraModules = [module] }, GPlanParameter(Coil1000, p => p with { SafetyStock = 40m }));
        ReleasedSale(k, Coil1000, 80m, Dec(20));
        return k;
    }

    [Fact]
    public async Task An_ordinary_refinement_declining_with_no_bound_provider_warns_without_the_word_refinements()
    {
        // Decision 12 with only a refinement declining: the warning still appears (the proposal has no vendor), and its
        // message, which a person reads, names no internal word.
        var module = new RefinementModule("toy.decline-refinement", (_, _) => new SourcingChoice(null));
        var k = Mrp23With(module);

        var result = await PlanningReads.PlanAsync(RuleScope(k), Request(Coil1000), PlanningKit.Ct);

        Assert.True(module.Calls > 0, "The refinement must be asked.");
        var warning = Assert.Single(result.Header.Warnings, w => w.Code == PlanningErrors.SourcingDeclined);
        Assert.DoesNotContain("refinements", warning.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task A_StreamNotLoadedException_from_outside_the_session_ends_the_read_after_a_few_passes()
    {
        // The refinement throws for a stream it never read through the session, so the session has nothing pending to
        // load: another pass cannot help. The read must end (a result or an exception) instead of passing forever.
        var outside = StreamId.For("toy-nowhere", "x");
        var module = new RefinementModule("toy.outside-stream", (_, _) => throw new StreamNotLoadedException(outside));
        var k = Mrp23With(module);

        var read = Task.Run(() => PlanningReads.PlanAsync(RuleScope(k), Request(Coil1000), PlanningKit.Ct), PlanningKit.Ct);
        var finished = await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(30), PlanningKit.Ct));

        Assert.True(finished == read, $"The read must end; it was still running after 30 s and {module.Calls} refinement calls.");
        Assert.True(module.Calls <= 10, $"The read must end after a few passes, not {module.Calls} refinement calls.");
        Assert.Equal(TaskStatus.Faulted, read.Status);
        Assert.IsNotType<OperationCanceledException>(read.Exception!.GetBaseException());
    }
}
