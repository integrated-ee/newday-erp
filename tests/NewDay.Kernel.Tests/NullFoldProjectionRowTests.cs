using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/kernel-ids-audit.md section 3a (#627) on the in-memory kernel: a synchronous projection writes no row for
/// nothing. A row that does not exist and folds to null stays absent (no version, no list entry, no kept version); the
/// next fold with a state creates it at version 1; an existing row's null fold is a version as before. Every scenario
/// runs for each registration form of <c>toy.tally</c> (SyncProjection, SyncProjectionByKeys, keepVersions).
/// </summary>
public sealed class NullFoldProjectionRowTests
{
    private const string T = "T";

    private static readonly StreamId Row = NullFoldTallyModule.Row(T);

    public static TheoryData<TallyForm> Forms => [TallyForm.SingleKey, TallyForm.ByKeys, TallyForm.KeepVersions];

    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel NewKernel(TallyForm form) => new(NullFoldTallyModule.With(form));

    private static ExecutionResult Commit(InMemoryKernel kernel, params Command[] plan)
    {
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(plan));
        Assert.True(result.Committed && result.Succeeded, "The plan must commit: " + KernelJson.Canonical(result.Errors));
        return result;
    }

    /// <summary>What a plan decided, the version reads with their observed version and plan step included.</summary>
    private static string Decided(ExecutionResult result) => KernelJson.Canonical(result.Steps.Select(s => new
    {
        s.Command,
        s.Events,
        s.Errors,
        Reads = s.Reads.OfType<VersionRead>().Select(r => new { Stream = r.Stream.ToString(), r.Version, r.ObservedVersion, r.PlanStep }).ToArray(),
    }).ToArray());

    private static async Task<IReadOnlyList<ListIndexRow>> ListedAsync(InMemoryKernel kernel) =>
        await kernel.ListIndexAsync(TestContexts.Default.Tenant, new ListIndexRead(NullFoldTallyModule.ByTotal, "all", 100), TestContext.Current.CancellationToken);

    private static async Task<IReadOnlyList<StateRow>> StatesAsync(InMemoryKernel kernel) =>
        await kernel.ListStatesAsync(TestContexts.Default.Tenant, NullFoldTallyModule.Category, "", null, 100, TestContext.Current.CancellationToken);

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN1_a_tally_without_a_count_on_nothing_writes_no_row_and_simulate_answers_the_same(TallyForm form)
    {
        // [SCENARIO] KN1
        var tally = new TallyTag(Id(), T, Count: null);
        var simulator = NewKernel(form);
        var simulated = simulator.Simulate(TestContexts.Default, CommandPlan.Of(tally));
        var kernel = NewKernel(form);

        var executed = Commit(kernel, tally);

        // The event is committed; only the row it keyed stays absent.
        Assert.Equal(new ToyTallied(T, null, false), Assert.Single(TallyModel.Tallies(kernel.Log)));
        Assert.Equal(StreamSnapshot.Empty, kernel.Load(Row));
        Assert.False(kernel.Streams().ContainsKey(Row), "No toy.tally/T row may exist: " + TallyModel.Text(TallyModel.Only(kernel.Streams())));
        Assert.Empty(await StatesAsync(kernel));
        Assert.Empty(await ListedAsync(kernel));
        Assert.Equal(StreamSnapshot.Empty, kernel.LoadVersion(Row, 1));
        Assert.Equal(Decided(executed), Decided(simulated));
        Assert.Equal(StreamSnapshot.Empty, simulator.Load(Row));
        Assert.Equal(KernelJson.Canonical(kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)), KernelJson.Canonical(kernel.Replay().Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN2_the_first_tally_with_a_count_after_nothing_creates_the_row_at_version_1(TallyForm form)
    {
        // [SCENARIO] KN2
        var kernel = NewKernel(form);
        Commit(kernel, new TallyTag(Id(), T, null));

        Commit(kernel, new TallyTag(Id(), T, 3));

        Assert.Equal(new StreamSnapshot(new Tally(3), 1), kernel.Load(Row));
        Assert.Equal([("00000003", T)], (await ListedAsync(kernel)).Select(r => (r.SortKey, r.Row.Stream.Key)).ToArray());
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN3_clearing_an_existing_row_is_a_version_with_a_null_state_and_the_row_keeps_versioning(TallyForm form)
    {
        // [SCENARIO] KN3
        var kernel = NewKernel(form);
        Commit(kernel, new TallyTag(Id(), T, 3));

        Commit(kernel, new TallyTag(Id(), T, null, Clear: true));

        Assert.Equal(new StreamSnapshot(null, 2), kernel.Load(Row));
        Assert.True(kernel.Streams().ContainsKey(Row), "The cleared row exists at version 2 with a null state.");
        Assert.Empty(await ListedAsync(kernel));

        // The row exists (version 2), so its next null fold is a version too, and a later count starts from null.
        Commit(kernel, new TallyTag(Id(), T, null));
        Assert.Equal(new StreamSnapshot(null, 3), kernel.Load(Row));
        Commit(kernel, new TallyTag(Id(), T, 2));
        Assert.Equal(new StreamSnapshot(new Tally(2), 4), kernel.Load(Row));
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public void KN4_in_one_plan_nothing_then_a_count_gives_version_1_and_the_second_step_reads_version_0_unmarked(TallyForm form)
    {
        // [SCENARIO] KN4
        var plan = new Command[] { new TallyTag(Id(), T, null), new TallyTag(Id(), T, 3, Read: true) };
        var simulator = NewKernel(form);
        var simulated = simulator.Simulate(TestContexts.Default, CommandPlan.Of(plan));
        var kernel = NewKernel(form);

        var executed = Commit(kernel, plan);

        Assert.Equal(new StreamSnapshot(new Tally(3), 1), kernel.Load(Row));
        foreach (var result in new[] { simulated, executed })
        {
            var read = Assert.Single(result.Steps[1].Reads.OfType<VersionRead>(), r => r.Stream == Row);
            Assert.Equal((0L, 0L, (int?)null), (read.Version, read.ObservedVersion, read.PlanStep));
        }

        Assert.Equal(Decided(executed), Decided(simulated));
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    [Fact]
    public void KN5_a_keep_versions_row_has_no_version_for_nothing_and_its_first_state_is_version_1()
    {
        // [SCENARIO] KN5
        var kernel = NewKernel(TallyForm.KeepVersions);
        Commit(kernel, new TallyTag(Id(), T, null));

        Assert.Equal(StreamSnapshot.Empty, kernel.LoadVersion(Row, 1));
        Assert.Equal(StreamSnapshot.Empty, kernel.Load(Row));

        Commit(kernel, new TallyTag(Id(), T, 3));

        Assert.Equal(new StreamSnapshot(new Tally(3), 1), kernel.LoadVersion(Row, 1));
        Assert.Equal(StreamSnapshot.Empty, kernel.LoadVersion(Row, 2));
        Assert.Equal(new StreamSnapshot(new Tally(3), 1), kernel.Load(Row));
    }

    [Fact]
    public void KN5_a_kept_null_version_of_an_existing_row_is_still_kept()
    {
        // [SCENARIO] KN5 with KN3: the rule skips only "nothing to null"; Clear of an existing row keeps a null version.
        var kernel = NewKernel(TallyForm.KeepVersions);
        Commit(kernel, new TallyTag(Id(), T, null), new TallyTag(Id(), T, 3));
        Commit(kernel, new TallyTag(Id(), T, null, Clear: true));
        Commit(kernel, new TallyTag(Id(), T, 4));

        Assert.Equal(
            [new StreamSnapshot(new Tally(3), 1), new StreamSnapshot(null, 2), new StreamSnapshot(new Tally(4), 3), StreamSnapshot.Empty],
            new long[] { 1, 2, 3, 4 }.Select(v => kernel.LoadVersion(Row, v)).ToArray());
    }

    // ---- KN8: the property over random toy logs ------------------------------------------------------------------

    private static readonly string[] Tags = ["a", "b", "c"];

    /// <summary>Tallies over three tags: about a third without a count, a sixth Clear, some reading the row first.</summary>
    private static readonly Gen<Command> Tallies = Gen.Select(
        Gen.Guid,
        Gen.OneOf(Tags),
        Gen.Int[0, 5],
        Gen.Int[0, 5],
        Gen.Bool,
        (id, tag, count, kind, read) => (Command)new TallyTag(id, tag, kind < 2 ? null : count + 1, Clear: kind == 5, Read: read));

    [Theory]
    [MemberData(nameof(Forms))]
    public void KN8_random_logs_store_exactly_the_rules_rows_and_every_rebuild_agrees(TallyForm form) =>
        // [SCENARIO] KN8 (in-memory kernel): KernelProperties.Check runs each plan simulated then executed (simulate equals
        // execute) and checks Streams() equals Replay(). The invariant adds the rule's oracle and the catalog rebuilds.
        KernelProperties.Check(
            () => NewKernel(form),
            Tallies,
            invariant: kernel =>
            {
                var tallies = TallyModel.Tallies(kernel.Log).ToArray();
                var expected = TallyModel.Text(TallyModel.Rows(tallies));
                Assert.Equal(expected, TallyModel.Text(TallyModel.Only(kernel.Streams())));
                Assert.Equal(expected, TallyModel.Text(TallyModel.Only(kernel.Replay().Streams())));
                Assert.Equal(expected, TallyModel.Text(TallyModel.Only(KernelRebuild.Streams(kernel.Catalog, kernel.Log, []))));
                Assert.Equal(expected, TallyModel.Text(KernelRebuild.SyncProjectionRows(kernel.Catalog, kernel.Log, [NullFoldTallyModule.Category])));

                // No stored row has only null versions: every row a replay creates is non-null at version 1.
                foreach (var (tag, history) in TallyModel.Histories(tallies))
                {
                    Assert.NotNull(history[0]);
                    if (form == TallyForm.KeepVersions)
                    {
                        var row = NullFoldTallyModule.Row(tag);
                        Assert.Equal(
                            KernelJson.Canonical(history.Select((s, i) => new StreamSnapshot(s, i + 1))),
                            KernelJson.Canonical(Enumerable.Range(1, history.Count).Select(v => kernel.LoadVersion(row, v))));
                        Assert.Equal(StreamSnapshot.Empty, kernel.LoadVersion(row, history.Count + 1));
                    }
                }

                foreach (var absent in Tags.Where(t => !TallyModel.Histories(tallies).ContainsKey(t)))
                {
                    Assert.Equal(StreamSnapshot.Empty, kernel.Load(NullFoldTallyModule.Row(absent)));
                }
            },
            iterations: 150,
            maxLength: 12);
}
