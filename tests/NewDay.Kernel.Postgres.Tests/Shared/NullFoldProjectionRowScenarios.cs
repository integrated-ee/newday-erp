using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/kernel-ids-audit.md section 3a (#627) on both kernels: a synchronous projection writes no row for nothing.
/// KN1 to KN3 for each registration form of <c>toy.tally</c>; the PostgreSQL-only scenarios are in
/// <see cref="NullFoldProjectionRowPostgresTests"/>.
/// </summary>
public abstract class NullFoldProjectionRowScenarios(IKernelFactory factory)
{
    private const string T = "T";

    private static readonly StreamId Row = NullFoldTallyModule.Row(T);

    public static TheoryData<TallyForm> Forms => [TallyForm.SingleKey, TallyForm.ByKeys, TallyForm.KeepVersions];

    private static Guid Id() => Guid.NewGuid();

    private static IStateStore Store(IKernelUnderTest kernel) => (IStateStore)kernel.Kernel;

    private static async Task<IReadOnlyList<ListIndexRow>> ListedAsync(IKernelUnderTest kernel) =>
        await Store(kernel).ListIndexAsync(Ctx.Tenant, new ListIndexRead(NullFoldTallyModule.ByTotal, "all", 100), Ct);

    /// <summary>What a plan decided, with the version reads (observed version and plan step) Canon.Steps leaves out.</summary>
    private static string Decided(ExecutionResult result) => Canon.Json(result.Steps.Select(s => new
    {
        s.Command,
        s.Events,
        s.Errors,
        Reads = s.Reads.OfType<VersionRead>().Select(r => new { Stream = r.Stream.ToString(), r.Version, r.ObservedVersion, r.PlanStep }).ToArray(),
    }).ToArray());

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN1_a_tally_without_a_count_on_nothing_writes_no_row_and_simulate_answers_the_same(TallyForm form)
    {
        // [SCENARIO] KN1
        await using var kernel = await factory.StartAsync(NullFoldTallyModule.With(form));
        var tally = new TallyTag(Id(), T, null);
        var simulated = await kernel.SimulateAsync(tally);
        Assert.Equal(StreamSnapshot.Empty, await kernel.LoadAsync(Row));

        var executed = await kernel.ExecuteAsync(tally);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(new ToyTallied(T, null, false), Assert.Single(TallyModel.Tallies(await kernel.LogAsync())));
        Assert.Equal(StreamSnapshot.Empty, await kernel.LoadAsync(Row));
        var streams = await kernel.StreamsAsync();
        Assert.False(streams.ContainsKey(Row), "No toy.tally/T row may exist: " + TallyModel.Text(TallyModel.Only(streams)));
        Assert.Null(await Store(kernel).GetStateAsync(Ctx.Tenant, Row, Ct));
        Assert.Empty(await Store(kernel).ListStatesAsync(Ctx.Tenant, NullFoldTallyModule.Category, "", null, 100, Ct));
        Assert.Empty(await ListedAsync(kernel));
        Assert.Equal(Decided(executed), Decided(simulated));
        Assert.Equal(Canon.Streams(streams), Canon.Streams(await kernel.ReplayAsync()));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN2_the_first_tally_with_a_count_after_nothing_creates_the_row_at_version_1(TallyForm form)
    {
        // [SCENARIO] KN2
        await using var kernel = await factory.StartAsync(NullFoldTallyModule.With(form));
        await kernel.GivenAsync(new TallyTag(Id(), T, null));

        await kernel.GivenAsync(new TallyTag(Id(), T, 3));

        Assert.Equal(new StreamSnapshot(new Tally(3), 1), await kernel.LoadAsync(Row));
        Assert.Equal([("00000003", T)], (await ListedAsync(kernel)).Select(r => (r.SortKey, r.Row.Stream.Key)).ToArray());
        var streams = await kernel.StreamsAsync();
        Assert.Equal(Canon.Streams(streams), Canon.Streams(await kernel.ReplayAsync()));
        Assert.Equal(TallyModel.Text(TallyModel.Only(streams)), TallyModel.Text(TallyModel.Only(KernelRebuild.Streams(kernel.Catalog, await kernel.LogAsync(), []))));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN3_clearing_an_existing_row_is_a_version_with_a_null_state(TallyForm form)
    {
        // [SCENARIO] KN3
        await using var kernel = await factory.StartAsync(NullFoldTallyModule.With(form));
        await kernel.GivenAsync(new TallyTag(Id(), T, 3));

        await kernel.GivenAsync(new TallyTag(Id(), T, null, Clear: true));

        Assert.Equal(new StreamSnapshot(null, 2), await kernel.LoadAsync(Row));
        Assert.True((await kernel.StreamsAsync()).ContainsKey(Row));
        Assert.Empty(await ListedAsync(kernel));
        await kernel.GivenAsync(new TallyTag(Id(), T, null));
        Assert.Equal(new StreamSnapshot(null, 3), await kernel.LoadAsync(Row));
        Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));
    }

    [Theory]
    [MemberData(nameof(Forms))]
    public async Task KN4_in_one_plan_nothing_then_a_count_gives_version_1_and_the_second_step_reads_version_0_unmarked(TallyForm form)
    {
        // [SCENARIO] KN4
        await using var kernel = await factory.StartAsync(NullFoldTallyModule.With(form));
        Command[] plan = [new TallyTag(Id(), T, null), new TallyTag(Id(), T, 3, Read: true)];
        var simulated = await kernel.SimulateAsync(plan);

        var executed = await kernel.ExecuteAsync(plan);

        Assert.True(executed.Committed, Canon.Json(executed.Errors));
        Assert.Equal(new StreamSnapshot(new Tally(3), 1), await kernel.LoadAsync(Row));
        foreach (var result in new[] { simulated, executed })
        {
            var read = Assert.Single(result.Steps[1].Reads.OfType<VersionRead>(), r => r.Stream == Row);
            Assert.Equal((0L, 0L, (int?)null), (read.Version, read.ObservedVersion, read.PlanStep));
        }

        Assert.Equal(Decided(executed), Decided(simulated));
    }
}

public sealed class InMemoryNullFoldProjectionRowScenarios() : NullFoldProjectionRowScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresNullFoldProjectionRowScenarios(PostgresServer server) : NullFoldProjectionRowScenarios(new PostgresKernelFactory(server));
