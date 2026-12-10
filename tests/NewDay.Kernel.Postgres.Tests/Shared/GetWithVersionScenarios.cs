using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #640: <see cref="IReadContext.GetWithVersion{TState}"/> (added in #610) on both kernels. It returns the stream's version
/// as the command sees it (events held, or saves made for a record; 0 and null state when there are none), it records the
/// read exactly as <see cref="IReadContext.Get{TState}"/> does (one <see cref="VersionRead"/> at the committed version), and
/// inside a plan it returns the overlay version (committed plus the plan's appends) while the recorded read keeps the
/// committed version. The toy <see cref="VersionToyModule"/> carries the version it saw in an event, so the version is
/// asserted on what the kernel commits, not on a test double.
/// </summary>
public abstract class GetWithVersionScenarios(IKernelFactory factory)
{
    protected static Guid Id() => Guid.NewGuid();

    protected Task<IKernelUnderTest> StartAsync() => factory.StartAsync(new ToyModule(), new VersionToyModule());

    /// <summary>The events one step emitted, as their records.</summary>
    protected static Event[] EventsOf(StepResult step) => [.. step.Events.Select(e => e.Event)];

    /// <summary>The single read a step recorded for <paramref name="stream"/>; fails when there is none or more than one.</summary>
    protected static VersionRead SingleVersionRead(StepResult step, StreamId stream)
    {
        var reads = step.Reads.Where(r => r.Stream == stream).ToArray();
        var read = Assert.Single(reads);
        return Assert.IsType<VersionRead>(read);
    }

    // ---- 1. the committed version ------------------------------------------------------------------

    [Fact]
    public async Task An_event_stream_reads_with_the_number_of_events_it_holds()
    {
        // [SCENARIO] #640 1: given account A opened and deposited twice (3 events), GetWithVersion returns the folded
        // state and version 3, the same version the kernel stores for the stream. A version off by one (counting from
        // 0, or the position of the last event) or the balance of another fold would show here.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 100m), new Deposit(Id(), "A", 25m));

        var result = await kernel.ExecuteAsync(new ReadAccountVersion(Id(), "A"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new AccountVersionSeen("A", 3, 125m)], result.Events.Select(e => e.Event));
        Assert.Equal(VersionToyModule.Seen("A"), Assert.Single(result.Events).Stream);
        Assert.Equal(3, (await kernel.LoadAsync(Account("A"))).Version);
    }

    [Fact]
    public async Task The_version_follows_every_later_event_of_the_stream()
    {
        // [SCENARIO] #640 1: the version is current, not cached: after open (1), the read sees 1; after a third event it
        // sees 3. A kernel that returned a version cached from an earlier read of the stream would repeat 1.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));

        var first = await kernel.ExecuteAsync(new ReadAccountVersion(Id(), "A"));
        await kernel.GivenAsync(new Deposit(Id(), "A", 10m), new Deposit(Id(), "A", 5m));
        var second = await kernel.ExecuteAsync(new ReadAccountVersion(Id(), "A"));

        Assert.Equal([new AccountVersionSeen("A", 1, 0m)], first.Events.Select(e => e.Event));
        Assert.Equal([new AccountVersionSeen("A", 3, 15m)], second.Events.Select(e => e.Event));
    }

    [Fact]
    public async Task A_stream_with_no_events_reads_as_null_state_and_version_0()
    {
        // [SCENARIO] #640 1: account Z was never opened: GetWithVersion returns (null, 0), not an empty state and not -1.
        // Another account existing must not leak its version into Z's.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m));

        var result = await kernel.ExecuteAsync(new ReadAccountVersion(Id(), "Z"));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new AccountVersionSeen("Z", 0, null)], result.Events.Select(e => e.Event));
    }

    [Fact]
    public async Task A_record_reads_with_the_number_of_saves()
    {
        // [SCENARIO] #640 1: for a versioned record the version is the number of saves: card K saved three times reads
        // (v3, 3); a card never saved reads (null, 0).
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new SaveVersionCard(Id(), "K", "v1"), new SaveVersionCard(Id(), "K", "v2"), new SaveVersionCard(Id(), "K", "v3"));

        var saved = await kernel.ExecuteAsync(new ReadCardVersion(Id(), "K"));
        var missing = await kernel.ExecuteAsync(new ReadCardVersion(Id(), "none"));

        Assert.Equal([new CardVersionSeen("K", 3, "v3")], saved.Events.Select(e => e.Event));
        Assert.Equal([new CardVersionSeen("none", 0, null)], missing.Events.Select(e => e.Event));
    }

    [Fact]
    public async Task A_matching_expected_version_commits_and_a_stale_one_is_refused_with_a_typed_error()
    {
        // [SCENARIO] #640 1 (the #610 use): a command that checks an earlier read is still current. Account A is at
        // version 2: expected 2 commits; expected 1 (a read from before the deposit) is refused toy-version.stale on
        // field expectedVersion, rule version-current, and writes nothing.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 10m));

        var stale = await kernel.ExecuteAsync(new ReadAccountVersion(Id(), "A", ExpectedVersion: 1));
        Assert.False(stale.Committed);
        var error = Assert.Single(stale.Errors);
        Assert.Equal((VersionToyModule.Stale, "expectedVersion", "version-current"), (error.Code, error.Field, error.Rule));
        Assert.Equal(0, (await kernel.LoadAsync(VersionToyModule.Seen("A"))).Version);

        var current = await kernel.ExecuteAsync(new ReadAccountVersion(Id(), "A", ExpectedVersion: 2));
        Assert.True(current.Committed, Canon.Json(current.Errors));
        Assert.Equal([new AccountVersionSeen("A", 2, 10m)], current.Events.Select(e => e.Event));
    }

    [Fact]
    public async Task Simulate_returns_the_same_version_and_events_as_execute_and_writes_nothing()
    {
        // [SCENARIO] #640, design rule 3: simulate and commit run the same code path, so the simulated event carries
        // the same version as the committed one, and the simulation leaves no trace.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 7m));
        var command = new ReadAccountVersion(Id(), "A");

        var simulated = await kernel.SimulateAsync(command);
        Assert.Equal(0, (await kernel.LoadAsync(VersionToyModule.Seen("A"))).Version);
        var executed = await kernel.ExecuteAsync(command);

        Assert.False(simulated.Committed);
        Assert.Equal([new AccountVersionSeen("A", 2, 7m)], simulated.Events.Select(e => e.Event));
        Assert.Equal(simulated.Events, executed.Events);
        Assert.Equal(1, (await kernel.LoadAsync(VersionToyModule.Seen("A"))).Version);
    }

    [Fact]
    public async Task A_wrong_state_type_is_refused_as_a_handler_bug()
    {
        // [SCENARIO] #640 (Reads.cs contract): reading a stream with a state type other than its category's is an
        // InvalidOperationException, as with Get, never a (null, version) answer that lets the decision go on.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));

        var failure = await Record.ExceptionAsync(() => kernel.ExecuteAsync(new ReadAccountAsCard(Id(), "A")));

        Assert.NotNull(failure);
        Assert.True(Chain(failure).Any(e => e is InvalidOperationException), "Expected an InvalidOperationException, got " + failure);
        Assert.Equal(0, (await kernel.LoadAsync(VersionToyModule.Seen("A"))).Version);
    }

    private static IEnumerable<Exception> Chain(Exception? e)
    {
        for (; e is not null; e = e.InnerException)
        {
            yield return e;
        }
    }

    // ---- 2. the recorded read ----------------------------------------------------------------------

    [Fact]
    public async Task The_read_is_recorded_like_Get_one_version_read_at_the_committed_version()
    {
        // [SCENARIO] #640 2: GetWithVersion records exactly one VersionRead of the stream at the committed version (2),
        // with no plan step, the same read toy.deposit records with Get. A value read (Use) or no read at all would let
        // a concurrent commit go unnoticed; two reads would be harmless but are not "the same way Get does".
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 3m));

        var withVersion = Assert.Single((await kernel.SimulateAsync(new ReadAccountVersion(Id(), "A"))).Steps);
        var withGet = Assert.Single((await kernel.SimulateAsync(new Deposit(Id(), "A", 1m))).Steps);

        var read = SingleVersionRead(withVersion, Account("A"));
        Assert.Equal((2L, 2L, (int?)null), (read.Version, read.ObservedVersion, read.PlanStep));
        Assert.Equal(SingleVersionRead(withGet, Account("A")).ToString(), read.ToString());
    }

    [Fact]
    public async Task Get_and_GetWithVersion_of_one_stream_in_one_step_record_one_version_read()
    {
        // [SCENARIO] #640 2: a handler that reads A with Get and then with GetWithVersion records one VersionRead of A
        // (version 2), not two: both reads share the step's read set, as two Gets of one stream do.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 3m));

        var step = Assert.Single((await kernel.SimulateAsync(new ReadAccountBothWays(Id(), "A"))).Steps);

        var read = SingleVersionRead(step, Account("A"));
        Assert.Equal((2L, 2L, (int?)null), (read.Version, read.ObservedVersion, read.PlanStep));
        Assert.Single(step.Reads.OfType<VersionRead>(), r => r.Stream == Account("A"));
        Assert.Equal([new AccountVersionSeen("A", 2, 3m)], EventsOf(step));
    }

    [Fact]
    public async Task Reading_a_missing_stream_records_its_absence_at_version_0()
    {
        // [SCENARIO] #640 2: like Get, the absence is recorded (VersionRead at 0), so a concurrent creation of the
        // stream invalidates the decision.
        await using var kernel = await StartAsync();

        var step = Assert.Single((await kernel.SimulateAsync(new ReadAccountVersion(Id(), "Z"))).Steps);

        var read = SingleVersionRead(step, Account("Z"));
        Assert.Equal((0L, 0L, (int?)null), (read.Version, read.ObservedVersion, read.PlanStep));
    }

    [Fact]
    public async Task A_record_read_is_recorded_at_its_committed_save_count()
    {
        // [SCENARIO] #640 2: for a record the recorded version is the save count (2 saves: version 2).
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new SaveVersionCard(Id(), "K", "v1"), new SaveVersionCard(Id(), "K", "v2"));

        var step = Assert.Single((await kernel.SimulateAsync(new ReadCardVersion(Id(), "K"))).Steps);

        var read = SingleVersionRead(step, VersionToyModule.Card("K"));
        Assert.Equal((2L, 2L, (int?)null), (read.Version, read.ObservedVersion, read.PlanStep));
    }

    // ---- 3. inside a plan overlay ------------------------------------------------------------------

    [Fact]
    public async Task Inside_a_plan_the_version_includes_earlier_steps_appends_and_the_read_keeps_the_committed_version()
    {
        // [SCENARIO] #640 3: account A is committed at version 1 (opened). Plan [deposit 5 into A, read A]: the read step
        // sees version 2 and balance 5 (the overlay), while its recorded read says committed version 1, observed 2,
        // written by plan step 0. Phase 2 checks the committed version, so recording 2 would make every such plan
        // conflict with itself; returning 1 would hand the handler a version that is already stale inside its own plan.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        var plan = CommandPlan.Of(new Deposit(Id(), "A", 5m), new ReadAccountVersion(Id(), "A"));

        var simulated = await kernel.SimulateAsync(plan);

        Assert.Equal(2, simulated.Steps.Count);
        Assert.Equal([new AccountVersionSeen("A", 2, 5m)], EventsOf(simulated.Steps[1]));
        var read = SingleVersionRead(simulated.Steps[1], Account("A"));
        Assert.Equal((1L, 2L, (int?)0), (read.Version, read.ObservedVersion, read.PlanStep));

        var executed = await kernel.ExecuteAsync(plan);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal([new AccountVersionSeen("A", 2, 5m)], EventsOf(executed.Steps[1]));
        Assert.Equal(2, (await kernel.LoadAsync(Account("A"))).Version);
        Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));
    }

    [Fact]
    public async Task A_stream_created_by_the_plan_reads_with_the_plans_events_and_records_committed_version_0()
    {
        // [SCENARIO] #640 3: plan [open A, deposit 4 into A, read A] on an empty kernel: the read sees version 2 (both
        // earlier steps appended); the recorded read is committed 0, observed 2, last written by step 1 (not step 0).
        await using var kernel = await StartAsync();
        var plan = CommandPlan.Of(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 4m), new ReadAccountVersion(Id(), "A"));

        var simulated = await kernel.SimulateAsync(plan);

        Assert.Equal([new AccountVersionSeen("A", 2, 4m)], EventsOf(simulated.Steps[2]));
        var read = SingleVersionRead(simulated.Steps[2], Account("A"));
        Assert.Equal((0L, 2L, (int?)1), (read.Version, read.ObservedVersion, read.PlanStep));

        var executed = await kernel.ExecuteAsync(plan);
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal([new AccountVersionSeen("A", 2, 4m)], EventsOf(executed.Steps[2]));
    }

    [Fact]
    public async Task Inside_a_plan_a_record_reads_with_the_plans_saves()
    {
        // [SCENARIO] #640 3, record: card K committed with one save; plan [save v2, save v3, read K] sees (v3, 3); the
        // recorded read is committed 1, observed 3, last saved by step 1.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new SaveVersionCard(Id(), "K", "v1"));
        var plan = CommandPlan.Of(new SaveVersionCard(Id(), "K", "v2"), new SaveVersionCard(Id(), "K", "v3"), new ReadCardVersion(Id(), "K"));

        var simulated = await kernel.SimulateAsync(plan);

        Assert.Equal([new CardVersionSeen("K", 3, "v3")], EventsOf(simulated.Steps[2]));
        var read = SingleVersionRead(simulated.Steps[2], VersionToyModule.Card("K"));
        Assert.Equal((1L, 3L, (int?)1), (read.Version, read.ObservedVersion, read.PlanStep));

        var executed = await kernel.ExecuteAsync(plan);
        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal([new CardVersionSeen("K", 3, "v3")], EventsOf(executed.Steps[2]));
        Assert.Equal(3, (await kernel.LoadAsync(VersionToyModule.Card("K"))).Version);
    }

    [Fact]
    public async Task Inside_a_plan_an_expected_version_is_checked_against_the_overlay_version()
    {
        // [SCENARIO] #640 3: A is committed at 1. In plan [deposit, read expecting 1] the read sees 2, so it is refused
        // stale and the whole plan rolls back (A stays at 1, balance 0); expecting 2 commits.
        await using var kernel = await StartAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));

        var refused = await kernel.ExecuteAsync(new Deposit(Id(), "A", 5m), new ReadAccountVersion(Id(), "A", ExpectedVersion: 1));

        Assert.False(refused.Committed);
        Assert.Equal(VersionToyModule.Stale, Assert.Single(refused.Errors).Code);
        Assert.Equal(1, (await kernel.LoadAsync(Account("A"))).Version);
        Assert.Equal(0m, (await kernel.StateAsync<ToyAccount>(Account("A")))!.Balance);

        var accepted = await kernel.ExecuteAsync(new Deposit(Id(), "A", 5m), new ReadAccountVersion(Id(), "A", ExpectedVersion: 2));

        Assert.True(accepted.Committed, Canon.Json(accepted.Errors));
        Assert.Equal([new AccountVersionSeen("A", 2, 5m)], EventsOf(accepted.Steps[1]));
    }
}

/// <summary>#640 on the in-memory kernel, with its phase 2 checked through <see cref="ReadSet.FindChanged"/> (PhaseTwoTests' pattern).</summary>
public sealed class InMemoryGetWithVersionScenarios() : GetWithVersionScenarios(new InMemoryKernelFactory())
{
    private static readonly CommandContext Context = TestContexts.Default;

    private static RecordedRead[] Reads(ExecutionResult result) => [.. result.Steps.SelectMany(s => s.Reads)];

    [Fact]
    public void A_concurrent_commit_to_the_stream_invalidates_the_read()
    {
        // [SCENARIO] #640 2, in memory: the decision read A at 1; while nothing changed, phase 2 finds nothing; after a
        // concurrent deposit into A it finds the read of A. A deposit into another account must not invalidate it.
        var kernel = new InMemoryKernel(new ToyModule(), new VersionToyModule())
            .Seed(Account("A"), new AccountOpened("A", "Alice"))
            .Seed(Account("B"), new AccountOpened("B", "Bob"));
        var result = kernel.Simulate(Context, CommandPlan.Of(new ReadAccountVersion(Id(), "A")));

        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel));
        kernel.Execute(Context, CommandPlan.Of(new Deposit(Id(), "B", 1m)));
        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel));

        kernel.Execute(Context, CommandPlan.Of(new Deposit(Id(), "A", 1m)));
        Assert.Equal([Account("A")], ReadSet.FindChanged(Reads(result), kernel).Select(r => r.Stream));
    }

    [Fact]
    public void A_concurrent_creation_invalidates_a_read_of_absence()
    {
        // [SCENARIO] #640 2, in memory: the decision saw Z absent (version 0); a concurrent open of Z invalidates it.
        var kernel = new InMemoryKernel(new ToyModule(), new VersionToyModule());
        var result = kernel.Simulate(Context, CommandPlan.Of(new ReadAccountVersion(Id(), "Z")));

        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel));
        kernel.Execute(Context, CommandPlan.Of(new OpenAccount(Id(), "Z", "Zed")));
        Assert.Contains(ReadSet.FindChanged(Reads(result), kernel), r => r.Stream == Account("Z"));
    }

    [Fact]
    public void An_overlay_read_is_valid_against_committed_state_and_invalidated_by_a_concurrent_commit()
    {
        // [SCENARIO] #640 3 with 2, in memory: plan [deposit into A, read A] records A at committed version 1. Against
        // unchanged committed state phase 2 finds nothing (recording the overlay version 2 would fail here); a
        // concurrent deposit into A invalidates the read step's read too.
        var kernel = new InMemoryKernel(new ToyModule(), new VersionToyModule()).Seed(Account("A"), new AccountOpened("A", "Alice"));
        var result = kernel.Simulate(Context, CommandPlan.Of(new Deposit(Id(), "A", 5m), new ReadAccountVersion(Id(), "A")));
        var readStep = result.Steps[1].Reads.ToArray();

        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel));
        kernel.Execute(Context, CommandPlan.Of(new Deposit(Id(), "A", 1m)));
        Assert.Contains(ReadSet.FindChanged(readStep, kernel), r => r.Stream == Account("A"));
    }
}

/// <summary>
/// #640 on PostgreSQL, with a real concurrent commit between phase 1 and phase 2 from another kernel instance on the same
/// database (<see cref="Interference"/>, as in TwoPhaseTests). The plan must never commit the version it saw before the
/// concurrent commit: it reruns and commits with the new version, or is refused.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresGetWithVersionScenarios(PostgresServer server) : GetWithVersionScenarios(new PostgresKernelFactory(server)), IAsyncDisposable
{
    private readonly Interference _interference = new();
    private readonly List<PostgresKernel> _kernels = [];

    /// <summary>The kernel under test (with the hook) and another kernel on the same database, both with A opened.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartPairAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        IModule[] Modules() => [new ToyModule(), new VersionToyModule()];
        var other = await PostgresKernel.CreateAsync(connectionString, Modules(), null, Ct);
        _kernels.Add(other);
        var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), new PostgresKernelOptions { Hooks = _interference.Hooks }, Ct);
        _kernels.Add(kernel);
        return (kernel, other);
    }

    private Task<ExecutionResult> ExecuteInterferedAsync(PostgresKernel kernel, CommandPlan plan, Func<CancellationToken, Task> between)
    {
        _interference.Target = plan.PlanId;
        _interference.Action = between;
        return kernel.ExecuteAsync(Ctx, plan, Ct);
    }

    private static async Task CommitAsync(PostgresKernel kernel, Command command, CancellationToken ct)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), ct);
        Assert.True(result.Committed && result.Succeeded, "The concurrent commit must commit: " + Canon.Json(result.Errors));
    }

    [Fact]
    public async Task A_concurrent_commit_to_the_stream_reruns_the_plan_and_it_commits_the_new_version()
    {
        // [SCENARIO] #640 2, PostgreSQL: the read decides on A at version 1; another server deposits 7 into A before
        // phase 2. Phase 2 must see the recorded read is stale and rerun: the committed event says version 2 and
        // balance 7, never version 1. Without the recorded read the plan would commit "A was at 1" next to A at 2.
        var (kernel, other) = await StartPairAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, CommandPlan.Of(new ReadAccountVersion(Id(), "A")), ct => CommitAsync(other, new Deposit(Id(), "A", 7m), ct));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "The stale read must have made the kernel rerun the plan.");
        Assert.Equal([new AccountVersionSeen("A", 2, 7m)], result.Events.Select(e => e.Event));
        Assert.Equal(new VersionSeenLog(2, 1), await kernel.StateAsync<VersionSeenLog>(VersionToyModule.Seen("A"), Ct));
        Assert.Equal(2, (await kernel.LoadAsync(Account("A"), Ct)).Version);
    }

    [Fact]
    public async Task A_concurrent_commit_makes_an_expected_version_stale_and_the_plan_is_refused()
    {
        // [SCENARIO] #640 2, PostgreSQL: the caller expects A at 1 and phase 1 agrees; a concurrent deposit moves A to 2
        // before phase 2. The rerun sees 2 and refuses toy-version.stale; nothing of the plan is written. A kernel that
        // did not record the read would commit "A seen at 1".
        var (kernel, other) = await StartPairAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));

        var result = await ExecuteInterferedAsync(kernel, CommandPlan.Of(new ReadAccountVersion(Id(), "A", ExpectedVersion: 1)), ct => CommitAsync(other, new Deposit(Id(), "A", 7m), ct));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((VersionToyModule.Stale, "expectedVersion", "version-current"), (error.Code, error.Field, error.Rule));
        Assert.Equal(0, (await kernel.LoadAsync(VersionToyModule.Seen("A"), Ct)).Version);
    }

    [Fact]
    public async Task A_concurrent_creation_of_a_stream_read_as_absent_reruns_the_plan()
    {
        // [SCENARIO] #640 2, PostgreSQL: the read decides Z is absent (version 0); another server opens Z before
        // phase 2. The plan reruns and commits Z at version 1, never "Z seen at 0".
        var (kernel, other) = await StartPairAsync();

        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, CommandPlan.Of(new ReadAccountVersion(Id(), "Z")), ct => CommitAsync(other, new OpenAccount(Id(), "Z", "Zed"), ct));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "The read of Z's absence must have made the kernel rerun the plan.");
        Assert.Equal([new AccountVersionSeen("Z", 1, 0m)], result.Events.Select(e => e.Event));
    }

    [Fact]
    public async Task A_concurrent_commit_to_a_stream_only_a_later_plan_step_reads_reruns_the_plan()
    {
        // [SCENARIO] #640 2 in a plan, PostgreSQL: plan [deposit 5 into B, read A]. Only step 1's GetWithVersion reads A
        // (step 0 reads and writes B alone), so that read alone must catch another server's deposit of 7 into A before
        // phase 2. The rerun commits "A seen at 2, balance 7"; committing the first decision would write "A seen at 1"
        // while A is at 2. (The overlay version itself is scenario 3's shared tests.)
        var (kernel, other) = await StartPairAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new OpenAccount(Id(), "B", "Bob"));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(
            kernel,
            CommandPlan.Of(new Deposit(Id(), "B", 5m), new ReadAccountVersion(Id(), "A")),
            ct => CommitAsync(other, new Deposit(Id(), "A", 7m), ct));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.DoesNotContain(result.Steps[0].Reads, r => r.Stream == Account("A"));
        Assert.True(kernel.Reruns > reruns, "Step 1's read of A must have made the kernel rerun the plan.");
        Assert.Equal([new AccountVersionSeen("A", 2, 7m)], EventsOf(result.Steps[1]));
        Assert.Equal(2, (await kernel.LoadAsync(Account("A"), Ct)).Version);
    }

    [Fact]
    public async Task A_concurrent_commit_to_another_stream_does_not_rerun_the_plan()
    {
        // [SCENARIO] #640 2, PostgreSQL: the read records only A; a concurrent deposit into B is no conflict, so the
        // plan commits on its first attempt with A's version 1. Guards against recording every stream or the whole
        // category, which would rerun every reader on any write.
        var (kernel, other) = await StartPairAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new OpenAccount(Id(), "B", "Bob"));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, CommandPlan.Of(new ReadAccountVersion(Id(), "A")), ct => CommitAsync(other, new Deposit(Id(), "B", 7m), ct));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([0], _interference.Attempts);
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Equal([new AccountVersionSeen("A", 1, 0m)], result.Events.Select(e => e.Event));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }

        GC.SuppressFinalize(this);
    }
}
