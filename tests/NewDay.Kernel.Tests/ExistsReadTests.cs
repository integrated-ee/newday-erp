using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #407: <see cref="IReadContext.Exists"/> on the kernel's <see cref="RecordingReadContext"/>. The read is a predicate on
/// the stream ("it has state"), not its version: phase 2 (<see cref="ReadSet.FindChanged"/>) flags it only when the
/// answer changes. A stream an earlier step of the plan wrote is recorded at its committed version, as
/// <see cref="IReadContext.Use{TState, TValue}"/> does. A category no module stores state under is answered from the
/// catalog: false, no read, nothing counted toward the plan's footprint.
/// </summary>
public sealed class ExistsReadTests
{
    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel NewKernel() => new(new ToyModule(), new ExistsToyModule());

    private static CheckExists Check(StreamId stream) => new(Id(), stream.ToString());

    /// <summary>The one read <paramref name="step"/> recorded of <paramref name="stream"/>.</summary>
    private static RecordedRead ReadOf(StepResult step, StreamId stream) => Assert.Single(step.Reads, r => r.Stream == stream);

    [Fact]
    public void An_existing_stream_is_read_as_the_predicate_true_not_at_its_version()
    {
        // [SCENARIO] #407: account A has two events; the check reads it as "exists = true", a value read, and no
        // version read of the stream is recorded.
        var kernel = NewKernel().Seed(Account("A"), new AccountOpened("A", "Alice"), new Deposited("A", 10m));

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(Check(Account("A"))));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var read = Assert.IsType<ValueRead>(ReadOf(result.Steps[0], Account("A")));
        Assert.Equal(true, read.Value);
        Assert.Equal("toy.account/A=True", read.ToString());
    }

    [Fact]
    public void A_new_event_in_an_existing_stream_leaves_the_existence_read_valid()
    {
        // [SCENARIO] #407: decided on A existing; a deposit to A commits "between the phases". A version read would be
        // stale now; the predicate still holds, so phase 2 finds nothing changed.
        var kernel = NewKernel().Seed(Account("A"), new AccountOpened("A", "Alice"));
        var step = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Check(Account("A")))).Steps.Single();

        kernel.Seed(Account("A"), new Deposited("A", 5m));

        Assert.Empty(ReadSet.FindChanged(step.Reads, kernel));
    }

    [Fact]
    public void A_does_not_exist_read_is_flagged_by_phase_2_once_the_stream_appears()
    {
        // [SCENARIO] #407: decided on "no account Z" (the check is refused); then Z is opened "between the phases".
        // FindChanged flags exactly the existence read of Z, so the refusal would be decided again.
        var kernel = NewKernel();
        var result = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Check(Account("Z"))));
        Assert.Contains(result.Errors, e => e.Code == ExistsToyModule.Missing);
        var step = result.Steps.Single();
        var read = Assert.IsType<ValueRead>(ReadOf(step, Account("Z")));
        Assert.Equal(false, read.Value);
        Assert.Empty(ReadSet.FindChanged(step.Reads, kernel));

        kernel.Seed(Account("Z"), new AccountOpened("Z", "Zoe"));

        Assert.Same(read, Assert.Single(ReadSet.FindChanged(step.Reads, kernel)));
    }

    [Fact]
    public void A_stream_an_earlier_step_created_is_recorded_as_a_version_read_at_its_committed_version()
    {
        // [SCENARIO] #407: plan [open B, check B]. The check finds B through the plan's overlay; what it saw is not a
        // value of committed state, so it depends on B's committed version 0 (observed 1, written by step 0), as Use
        // does. A concurrent creation of B therefore still conflicts.
        var kernel = NewKernel();

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new OpenAccount(Id(), "B", "Bob"), Check(Account("B"))));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var read = Assert.IsType<VersionRead>(ReadOf(result.Steps[1], Account("B")));
        Assert.Equal((0L, 1L, (int?)0), (read.Version, read.ObservedVersion, read.PlanStep));
    }

    [Fact]
    public void An_existing_stream_an_earlier_step_appended_to_is_recorded_at_its_committed_version()
    {
        // [SCENARIO] #407: A at version 1; plan [deposit A, check A]: a version read at the committed version 1,
        // observed 2 from step 0, and no value read of A.
        var kernel = NewKernel().Seed(Account("A"), new AccountOpened("A", "Alice"));

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Deposit(Id(), "A", 10m), Check(Account("A"))));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var read = Assert.IsType<VersionRead>(ReadOf(result.Steps[1], Account("A")));
        Assert.Equal((1L, 2L, (int?)0), (read.Version, read.ObservedVersion, read.PlanStep));
    }

    [Fact]
    public void A_category_no_module_stores_state_under_answers_false_records_no_read_and_counts_nothing()
    {
        // [SCENARIO] #407: no module registers state for toy-exists.unknown, so no such stream can exist. The answer
        // comes from the catalog: false, nothing loaded, nothing recorded, nothing counted toward the plan footprint.
        // A category with state is loaded, recorded and counted (the contrast).
        var view = new EmptyView();
        var footprint = new PlanFootprint(10, TestContexts.Default.Company);
        var reads = new RecordingReadContext(TestContexts.Default, view, ModuleCatalog.Build([new ToyModule(), new ExistsToyModule()])) { Footprint = footprint };

        Assert.False(reads.Exists(ExistsToyModule.Unknown("x")));

        Assert.Empty(reads.Reads);
        Assert.Equal(0, footprint.Count);
        Assert.Equal(0, view.Loads);

        Assert.False(reads.Exists(Account("A")));

        var read = Assert.IsType<ValueRead>(Assert.Single(reads.Reads));
        Assert.Equal((Account("A"), (object?)false), (read.Stream, read.Value));
        Assert.Equal(1, footprint.Count);
        Assert.Equal(1, view.Loads);
    }

    [Fact]
    public void Through_the_kernel_a_check_of_an_unknown_category_is_refused_without_a_read_of_it()
    {
        // [SCENARIO] #407: the same through the pipeline, simulated and executed: refused, and the step's read set
        // holds no read of the unknown stream.
        var kernel = NewKernel();
        var plan = CommandPlan.Of(Check(ExistsToyModule.Unknown("x")));

        foreach (var result in new[] { kernel.Simulate(TestContexts.Default, plan), kernel.Execute(TestContexts.Default, plan) })
        {
            Assert.False(result.Committed);
            Assert.Contains(result.Errors, e => e.Code == ExistsToyModule.Missing);
            Assert.DoesNotContain(result.Steps.Single().Reads, r => r.Stream == ExistsToyModule.Unknown("x"));
        }
    }

    /// <summary>A view in which every stream is empty; counts the loads.</summary>
    private sealed class EmptyView : IStateView
    {
        public int Loads { get; private set; }

        public StreamSnapshot Load(StreamId stream)
        {
            Loads++;
            return StreamSnapshot.Empty;
        }

        public StreamSnapshot LoadVersion(StreamId record, long version)
        {
            Loads++;
            return StreamSnapshot.Empty;
        }
    }
}
