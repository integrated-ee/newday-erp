using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.FeatureToys;

namespace NewDay.Kernel.Tests;

/// <summary>
/// #523 review finding M3: <see cref="Contribution.Records"/>. A contributor may save versions of its own module's
/// records after the handler's decision; the kernel checks them as it checks a handler's saves (only into registered
/// record categories, never into a record the kernel owns), and simulate previews the same versions execute commits.
/// The PostgreSQL concurrency case is in NewDay.Kernel.Postgres.Tests (ContributedRecordConcurrencyTests).
/// </summary>
public sealed class ContributedRecordTests
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel WithAccount(params IModule[] extra)
    {
        var kernel = new InMemoryKernel([new ToyModule(), .. extra]);
        Assert.True(kernel.Execute(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A1", "Alice"))).Succeeded);
        return kernel;
    }

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static string Errors(ExecutionResult result) => string.Join("; ", result.Errors.Select(e => $"{e.Code} ({e.Field}): {e.Message}"));

    /// <summary>Everything the kernel committed: log, journal, streams, record versions. Equal before and after means nothing was written.</summary>
    private static string StateOf(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Select(e => new { Stream = e.Stream.ToString(), e.Version, e.Event }).ToArray(),
        Journal = kernel.Journal.Count,
        Streams = kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray(),
        Records = kernel.RecordVersions.Select(v => new { Record = v.Record.ToString(), v.Version, v.State }).ToArray(),
    });

    /// <summary>What each step decided, with the records it saved.</summary>
    private static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Records, s.Errors }).ToArray());

    private static int VersionsOf(InMemoryKernel kernel, StreamId record) => kernel.RecordVersions.Count(v => v.Record == record);

    // ---- a contributor's own record ------------------------------------------------------------------------------

    [Fact]
    public void A_contributed_record_is_saved_with_the_next_version_and_the_commands_id()
    {
        // [SCENARIO] M3: the tally record belongs to the contributing module; each deposit saves its next version,
        // read from the previous one. The result lists it, the change log keeps both versions with the command that
        // saved each, and the deposit itself still commits.
        var kernel = WithAccount(new ToyTallyModule());
        var first = new Deposit(Id(), "A1", 100m);
        var second = new Deposit(Id(), "A1", 50m);

        var one = kernel.Execute(Ctx, CommandPlan.Of(first));
        var two = kernel.Execute(Ctx, CommandPlan.Of(second));

        Assert.True(one.Committed && two.Committed, Errors(one) + Errors(two));
        Assert.Equal([new SavedRecord(ToyTallyModule.Tally, 1, new ToyTally(1, 100m))], one.Records);
        Assert.Equal([new SavedRecord(ToyTallyModule.Tally, 2, new ToyTally(2, 150m))], two.Records);
        Assert.Equal(new ToyTally(2, 150m), kernel.State<ToyTally>(ToyTallyModule.Tally));
        var versions = kernel.RecordVersions.Where(v => v.Record == ToyTallyModule.Tally).ToList();
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal([first.CommandId, second.CommandId], versions.Select(v => v.CommandId));
        Assert.Equal(150m, kernel.State<ToyAccount>(ToyModule.Account("A1"))!.Balance);
    }

    [Fact]
    public void Two_steps_of_one_plan_each_contribute_a_version_and_the_second_reads_the_first()
    {
        // [SCENARIO] M3: within one plan a later step reads the version an earlier step's contributor saved (the
        // plan's own pending write), so the plan saves versions 1 and 2, not version 1 twice.
        var kernel = WithAccount(new ToyTallyModule());

        var result = kernel.Execute(Ctx, CommandPlan.Of(new Deposit(Id(), "A1", 10m), new Deposit(Id(), "A1", 20m)));

        Assert.True(result.Committed, Errors(result));
        Assert.Equal(
            [new SavedRecord(ToyTallyModule.Tally, 1, new ToyTally(1, 10m)), new SavedRecord(ToyTallyModule.Tally, 2, new ToyTally(2, 30m))],
            result.Records);
        Assert.Equal(2, VersionsOf(kernel, ToyTallyModule.Tally));
    }

    [Fact]
    public void Simulate_returns_the_contributed_records_with_the_versions_execute_commits()
    {
        // [INVARIANT] simulate equals commit: on a tally at version 1, simulating a two-deposit plan previews
        // versions 2 and 3 with their states and saves nothing; executing the same plan returns the same records.
        var kernel = WithAccount(new ToyTallyModule());
        Assert.True(kernel.Execute(Ctx, CommandPlan.Of(new Deposit(Id(), "A1", 5m))).Committed);
        var plan = CommandPlan.Of(new Deposit(Id(), "A1", 10m), new Deposit(Id(), "A1", 20m));
        var before = StateOf(kernel);

        var simulated = kernel.Simulate(Ctx, plan);

        Assert.True(simulated.Succeeded, Errors(simulated));
        Assert.False(simulated.Committed);
        Assert.Equal(
            [new SavedRecord(ToyTallyModule.Tally, 2, new ToyTally(2, 15m)), new SavedRecord(ToyTallyModule.Tally, 3, new ToyTally(3, 35m))],
            simulated.Records);
        Assert.Equal(before, StateOf(kernel));
        Assert.Equal(1, VersionsOf(kernel, ToyTallyModule.Tally));

        var executed = kernel.Execute(Ctx, plan);

        Assert.True(executed.Committed, Errors(executed));
        Assert.Equal(Json(simulated.Records), Json(executed.Records));
        Assert.Equal(Describe(simulated), Describe(executed));
        Assert.Equal(new ToyTally(3, 35m), kernel.State<ToyTally>(ToyTallyModule.Tally));
    }

    [Fact]
    public void A_refused_deposit_saves_no_contributed_record()
    {
        // [SCENARIO] M3: the contribution belongs to the command; when the command is refused (no such account) the
        // tally is not saved, in simulate or execute.
        var result = Scenario.For(new ToyModule(), new ToyTallyModule()).When(new Deposit(Id(), "NOPE", 10m));

        Assert.False(result.Executed.Succeeded);
        Assert.Empty(result.Executed.Records);
        Assert.Empty(result.Simulated.Records);
        Assert.Null(result.Kernel.State<ToyTally>(ToyTallyModule.Tally));
        Assert.Equal(0, VersionsOf(result.Kernel, ToyTallyModule.Tally));
    }

    // ---- misuse ---------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(RecordTrespass.UnregisteredCategory)]
    [InlineData(RecordTrespass.EventStream)]
    public void A_contributed_record_in_a_category_that_is_not_a_record_category_is_refused(RecordTrespass where)
    {
        // [SCENARIO] M3: a contributor may only save into a registered record category. A category nobody
        // registered, or an event stream (the toy account), is refused kernel.wrong-stream-kind; nothing of the
        // command commits (no deposit, no balance change, no journal entry), and simulate refuses the same way.
        var kernel = WithAccount(new ToyRecordTrespassModule(where));
        var before = StateOf(kernel);
        var deposit = new Deposit(Id(), "A1", 100m);

        var simulated = kernel.Simulate(Ctx, CommandPlan.Of(deposit));
        var result = kernel.Execute(Ctx, CommandPlan.Of(deposit));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.WrongStreamKind, Assert.Single(result.Errors).Code);
        Assert.Equal(KernelErrorCodes.WrongStreamKind, Assert.Single(simulated.Errors).Code);
        Assert.Equal(before, StateOf(kernel));
        Assert.Equal(0m, kernel.State<ToyAccount>(ToyModule.Account("A1"))!.Balance);
        Assert.Empty(kernel.RecordVersions);
    }

    [Theory]
    [InlineData(RecordTrespass.KernelFeatureSet)]
    [InlineData(RecordTrespass.KernelReleaseRing)]
    public void A_contributed_kernel_owned_record_on_a_kernel_command_is_refused(RecordTrespass where)
    {
        // [SCENARIO] M3: feature.enable is the kernel's own command and writes the feature set record. A contributor
        // on it must still not save a record the kernel owns (the feature set itself, or the release ring), or a
        // module could switch features or rings past the person-only rule. Refused kernel.reserved-stream; the
        // feature is not enabled and neither record gets a version.
        var kernel = new InMemoryKernel(new PreviewToyModule(), new ToyRecordTrespassModule(where));
        var before = StateOf(kernel);
        var enable = new EnableFeature(Id(), Preview);

        var simulated = kernel.Simulate(Ctx, CommandPlan.Of(enable));
        var result = kernel.Execute(Ctx, CommandPlan.Of(enable));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(result.Errors).Code);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(simulated.Errors).Code);
        Assert.Equal(before, StateOf(kernel));
        Assert.Null(kernel.State<FeatureSetState>(FeatureFlags.RecordOf(Ctx.Tenant)));
        Assert.Null(kernel.State<ReleaseRingState>(FeatureFlags.RingRecordOf(Ctx.Tenant)));
        Assert.Empty(kernel.RecordVersions);
    }

    [Theory]
    [InlineData(RecordTrespass.KernelFeatureSet)]
    [InlineData(RecordTrespass.KernelReleaseRing)]
    public void A_contributed_kernel_owned_record_on_a_module_command_is_refused(RecordTrespass where)
    {
        // [SCENARIO] M3: the same rule on a module's command (a deposit): a kernel-owned record is reserved whoever
        // runs the command. Nothing of the deposit commits.
        var kernel = WithAccount(new ToyRecordTrespassModule(where));
        var before = StateOf(kernel);

        var result = kernel.Execute(Ctx, CommandPlan.Of(new Deposit(Id(), "A1", 100m)));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(result.Errors).Code);
        Assert.Equal(before, StateOf(kernel));
        Assert.Empty(kernel.RecordVersions);
    }
}
