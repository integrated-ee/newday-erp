using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.PrefetchToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #786, docs/adr/0047-prefetch-hint.md on PostgreSQL only: what a hint saves in round trips, that a named row is not opened
/// before it is read, and that a hinted stream another commit changes gives the outcome it gives without the hint. The
/// scenarios both kernels share are in <see cref="PrefetchScenarios"/>.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PrefetchPostgresTests(PostgresServer server) : IAsyncDisposable
{
    private readonly List<PostgresKernel> _kernels = [];

    private static Guid Id() => Guid.NewGuid();

    private static CommandContext TenantB { get; } = Ctx with { Tenant = new TenantId(new Guid("00000000-0000-0000-0000-0000000000b2")) };

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private async Task<PostgresKernel> KernelAsync(string connectionString, bool hints, PostgresKernelOptions? options = null)
    {
        var kernel = await PostgresKernel.CreateAsync(connectionString, [new PrefetchToyModule(hints)], options, Ct);
        _kernels.Add(kernel);
        return kernel;
    }

    private static string[] Cells(string prefix, int count) => [.. Enumerable.Range(0, count).Select(i => FormattableString.Invariant($"{prefix}{i}"))];

    private static async Task<int> ExecuteSqlAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    // ---- round trips --------------------------------------------------------------------------------------------------

    /// <summary>
    /// A case: the commands of one plan, and the round trips its hints save (reads of one stream each that did not happen,
    /// less the statements that loaded them).
    /// </summary>
    private static (CellOp[][] Steps, int Saved) Case(string name) => name switch
    {
        // "loads the rest in one statement".
        "twenty existing" => ([[Hint(Cells("e", 20)), Get(Cells("e", 20))]], 19),
        "two existing" => ([[Hint("e0", "e1"), Get("e0", "e1")]], 1),
        "every form of read" => ([[Hint("e0", "e1", "e2"), Use("e0"), Versioned("e1"), Get("e2")]], 2),
        // "A stream that does not exist is remembered as empty, so reading it later costs no round trip either".
        "twenty missing" => ([[Hint(Cells("m", 20)), Get(Cells("m", 20))]], 19),
        "duplicates and default ids" => ([[Hint("e0", DefaultKey, "e0", "e1", "e1", DefaultKey, "e2"), Get("e0", "e1", "e2")]], 2),
        // "With fewer than two streams left it does nothing".
        "one stream" => ([[Hint("e0"), Get("e0")]], 0),
        "nothing" => ([[Hint(), Get("e0")]], 0),
        "one stream named twice" => ([[Hint("e0", "e0", DefaultKey), Get("e0")]], 0),
        "one left after those read already" => ([[Get("e0"), Hint("e0", "e1"), Get("e1")]], 0),
        "two left after those read already" => ([[Get("e0"), Hint("e0", "e1", "e2"), Get("e1", "e2")]], 1),
        "named twice" => ([[Hint("e0", "e1", "e2"), Hint("e2", "e1", "e0"), Get("e0", "e1", "e2")]], 2),
        "page by page" => ([[Hint(Cells("e", 10)), Get(Cells("e", 10)), Hint([.. Cells("e", 20).Skip(10)]), Get([.. Cells("e", 20).Skip(10)])]], 18),
        // Named and never read: the one statement that fetched them is all it costs.
        "named in vain" => ([[Hint("e1", "e2", "e3"), Get("e0")]], -1),
        // "One call loads at most the first 1000 distinct streams of the list, in list order. The rest are read one by one".
        "over the bound" => ([[Hint(Cells("m", 1003)), Get(Cells("m", 1003))]], 999),
        "only the rest is read" => ([[Hint(Cells("m", 1003)), Get("m1000", "m1001", "m1002")]], -1),
        "the bound counts distinct streams" => ([[Hint([.. Enumerable.Repeat("m0", 999), .. Cells("m", 1000), .. Cells("m", 1000)]), Get(Cells("m", 1000))]], 999),
        // Default ids and repeats do not count; a stream read already, one changed already and those that do not exist do. So
        // b and the 997 are loaded together, and the two after them are read one by one.
        "what counts towards the bound" => (PrefetchScenarios.FullBound(), 997),
        // A later step of the plan: what the plan changed is not asked for again, what it loaded is kept.
        "all but one changed by an earlier step" => ([[Add(1m, "e0", "e1")], [Hint("e0", "e1", "e2"), Get("e0", "e1", "e2")]], 0),
        "loaded by an earlier step" => ([[Hint("e0", "e1", "e2")], [Hint("e0", "e1", "e2"), Get("e0", "e1", "e2")]], 2),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such case."),
    };

    public static TheoryData<string> CostCases =>
    [
        "twenty existing", "two existing", "every form of read", "twenty missing", "duplicates and default ids", "one stream", "nothing",
        "one stream named twice", "one left after those read already", "two left after those read already", "named twice", "page by page",
        "named in vain", "over the bound", "only the rest is read", "the bound counts distinct streams",
        "what counts towards the bound", "all but one changed by an earlier step", "loaded by an earlier step",
    ];

    [Theory]
    [MemberData(nameof(CostCases))]
    public async Task A_hint_saves_the_round_trips_of_the_streams_it_loads_together_and_no_others(string name)
    {
        // [SCENARIO] ADR 0047 "When it queries", "Bound" and "Input": the statements sent to the tenant database by the same
        // plan with and without its hints, simulated and executed, after both kernels are warm. The difference is exact.
        var (steps, saved) = Case(name);
        var counts = new Dictionary<(bool Hints, ExecutionMode Mode), int>();
        var outcomes = new Dictionary<(bool Hints, ExecutionMode Mode), string>();
        var plan = CommandPlan.Of([.. steps.Select(ops => new RunCells(Id(), ops))]);
        foreach (var hints in new[] { true, false })
        {
            var database = await server.CreateDatabaseAsync();
            var kernel = await KernelAsync(database, hints);
            await kernel.GivenAsync(new RunCells(Id(), [Add(1m, Cells("e", 20))]));
            Assert.True((await kernel.SimulateAsync(Ctx, CommandPlan.Of(new RunCells(Id(), [Hint("w0", "w1"), Get("w0", "w1")])), Ct)).Succeeded);
            using var counter = new DatabaseCommandCounter(database);
            foreach (var mode in new[] { ExecutionMode.Simulate, ExecutionMode.Execute })
            {
                counter.Reset();
                var result = mode == ExecutionMode.Simulate ? await kernel.SimulateAsync(Ctx, plan, Ct) : await kernel.ExecuteAsync(Ctx, plan, Ct);
                counts[(hints, mode)] = counter.Count;
                outcomes[(hints, mode)] = PrefetchOutcome.Of(result);
                Assert.True(result.Succeeded, Canon.Json(result.Errors));
            }
        }

        foreach (var mode in new[] { ExecutionMode.Simulate, ExecutionMode.Execute })
        {
            var (hinted, plain) = (counts[(true, mode)], counts[(false, mode)]);
            Assert.True(plain > 0, "The counter saw no statement of the plan.");
            Assert.True(plain - hinted == saved, $"{name}, {mode}: {plain} statements without and {hinted} with the hint; it should save {saved}.");
            Assert.Equal(outcomes[(false, mode)], outcomes[(true, mode)]);
        }
    }

    // ---- a named row is not opened before it is read -------------------------------------------------------------------

    [Fact]
    public async Task A_row_that_does_not_deserialize_fails_only_when_it_is_read_and_then_as_without_the_hint()
    {
        // [SCENARIO] ADR 0047 "a row that cannot be deserialized ... [does] not fail unless the stream is read".
        var failures = new List<string>();
        foreach (var hints in new[] { true, false })
        {
            var database = await server.CreateDatabaseAsync();
            var kernel = await KernelAsync(database, hints);
            await kernel.GivenAsync(new RunCells(Id(), [Add(1m, "good", "bad")]));
            Assert.Equal(1, await ExecuteSqlAsync(database, $"UPDATE stream SET state = '\"not a cell\"' WHERE category = '{CellCategory}' AND key = 'bad'"));

            var named = CommandPlan.Of(new RunCells(Id(), [Hint("bad", "good"), Get("good")]));
            Assert.True((await kernel.SimulateAsync(Ctx, named, Ct)).Succeeded);
            var committed = await kernel.ExecuteAsync(Ctx, named, Ct);
            Assert.True(committed.Committed, Canon.Json(committed.Errors));
            Assert.Equal([new CellReading("good", 1m, 1, null)], committed.Events.Select(e => e.Event).OfType<CellsRead>().Single().Readings);

            var read = CommandPlan.Of(new RunCells(Id(), [Hint("bad", "good"), Get("good", "bad")]));
            foreach (var run in new Func<Task<ExecutionResult>>[] { () => kernel.SimulateAsync(Ctx, read, Ct), () => kernel.ExecuteAsync(Ctx, read, Ct) })
            {
                var failure = await Record.ExceptionAsync(run);
                Assert.True(failure is not null, "A cell whose stored state is no cell must not read as one.");
                failures.Add(failure.GetType().FullName + ": " + failure.Message);
            }
        }

        Assert.Single(failures.Distinct());
    }

    // ---- concurrency --------------------------------------------------------------------------------------------------

    /// <summary>What another server's commit changes between the phases, and the command it interferes with.</summary>
    private static (CellOp[] Command, CellOp[] Interference, bool Reruns, bool Commits) Race(string name) => name switch
    {
        // a (10) is named and read when deciding, then 5 are taken from it.
        "read" => ([Hint("a", "b", "unread"), Require(5m, "a"), Get("a", "b"), Add(-5m, "a")], [Add(-5m, "a")], true, true),
        "read, now too little" => ([Hint("a", "b", "unread"), Require(8m, "a"), Add(-8m, "a")], [Add(-5m, "a")], true, false),
        "read with its version" => ([Hint("a", "b"), Versioned("a", "b")], [Add(1m, "b")], true, true),
        "absent, now created" => ([Hint("a", "new"), Get("new", "a")], [Add(2m, "new")], true, true),
        // Phase 2 validates the reads only: a stream that was named and not read is no reason to decide again.
        "only named" => ([Hint("a", "b", "unread"), Get("a")], [Add(1m, "b", "unread")], false, true),
        // A value read (Use) that still gives the same value holds.
        "used, same value" => ([Hint("a", "b"), Use("a", "b")], [Add(3m, "b"), Add(-3m, "b")], false, true),
        "used, other value" => ([Hint("a", "b"), Use("a", "b")], [Add(3m, "b")], true, true),
        _ => throw new ArgumentOutOfRangeException(nameof(name), name, "No such race."),
    };

    public static TheoryData<string, HotStreamMode> Races
    {
        get
        {
            var data = new TheoryData<string, HotStreamMode>();
            foreach (var name in new[] { "read", "read, now too little", "read with its version", "absent, now created", "only named", "used, same value", "used, other value" })
            {
                data.Add(name, HotStreamMode.Optimistic);
                data.Add(name, HotStreamMode.LockFirst);
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Races))]
    public async Task A_hinted_stream_another_commit_changes_between_the_phases_gives_the_outcome_of_the_unhinted_command(string name, HotStreamMode mode)
    {
        // [SCENARIO] ADR 0047 "cannot cause a conflict ... the same conflicts": decided, then another server commits, then the
        // plan locks. A changed read makes it decide again on the new state (not on the rows the hint loaded before); a
        // stream it only named does not. The same command runs a second time against the same interference: under LockFirst
        // the streams are hot by then, so it decides on the locked view.
        var (ops, interference, reruns, commits) = Race(name);
        Guid[] ids = [Id(), Id()];
        Guid[] otherIds = [Id(), Id(), Id(), Id()];
        var given = new RunCells(Id(), [Add(10m, "a", "b")]);
        var runs = new List<string>();
        foreach (var hints in new[] { true, false })
        {
            var database = await server.CreateDatabaseAsync();
            var between = new Interference();
            var other = await KernelAsync(database, hints: false);
            var kernel = await KernelAsync(database, hints, new PostgresKernelOptions { Hooks = between.Hooks, HotStreams = mode, HotStreamWindow = TimeSpan.FromMinutes(5) });
            await other.GivenAsync(given);

            var log = new List<string>();
            for (var round = 0; round < 2; round++)
            {
                var (rerunsBefore, lockFirstBefore) = (kernel.Reruns, kernel.LockFirstPlans);
                var interfering = new RunCells(otherIds[round], interference);
                between.Target = ids[round];
                between.Action = ct => other.GivenAsync(interfering);

                var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new RunCells(ids[round], ops)), Ct);

                var decidedAgain = kernel.Reruns > rerunsBefore;
                var lockedFirst = kernel.LockFirstPlans > lockFirstBefore;
                log.Add($"{PrefetchOutcome.Of(result)} again: {decidedAgain}, locked first: {lockedFirst}");
                if (round == 0)
                {
                    Assert.True(reruns == decidedAgain, $"{name}: decided again {decidedAgain}, expected {reruns} (hints {hints}).");
                    Assert.True(commits == result.Committed, $"{name}: {Canon.Json(result.Errors)}");
                    if (!commits)
                    {
                        Assert.Equal("prefetch-toy.too-little", Assert.Single(result.Errors).Code);
                    }
                }
                else if (mode == HotStreamMode.LockFirst && reruns)
                {
                    Assert.True(lockedFirst, $"{name}: the stream had a conflict just before, so the second plan must have locked first.");
                }

                await other.GivenAsync(new RunCells(otherIds[2 + round], [Add(10m, "a")]));
            }

            log.Add(Canon.Streams(await kernel.StreamsAsync(Ct)));
            Assert.Equal(Canon.Streams(await kernel.ReplayAsync(Ct)), Canon.Streams(await kernel.StreamsAsync(Ct)));
            runs.Add(string.Join("\n", log));
        }

        Assert.Equal(runs[1], runs[0]);
    }

    [Fact]
    public async Task Two_servers_whose_commands_hint_the_same_cells_lose_no_addition_and_never_take_too_much()
    {
        // [SCENARIO] ADR 0047 under real concurrency: 100 on a; 24 concurrent commands on two servers each need and take 5.
        // Exactly 20 can: nothing is lost or taken twice on rows a hint loaded before another commit.
        var database = await server.CreateDatabaseAsync();
        var one = await KernelAsync(database, hints: true);
        var two = await KernelAsync(database, hints: true);
        await one.GivenAsync(new RunCells(Id(), [Add(100m, "a"), Add(1m, "b")]));

        var results = await Task.WhenAll(Enumerable.Range(0, 24).Select(i => Task.Run(
            () => (i % 2 == 0 ? one : two).ExecuteAsync(Ctx, CommandPlan.Of(new RunCells(Id(), [Hint("a", "b", "c"), Get("b"), Require(5m, "a"), Add(-5m, "a")])), Ct), Ct)));

        Assert.Equal(20, results.Count(r => r.Committed));
        Assert.All(results.Where(r => !r.Committed), r => Assert.Equal("prefetch-toy.too-little", Assert.Single(r.Errors).Code));
        Assert.Equal(new ToyPrefetchCell(0m, 21), await one.StateAsync<ToyPrefetchCell>(Cell("a"), Ct));
    }

    [Fact]
    public async Task A_command_never_sees_what_an_earlier_command_of_the_same_kernel_loaded_ahead()
    {
        // [SCENARIO] ADR 0047 "When it queries": the rows belong to the plan's own view. Another server changes a and b
        // between two commands of one kernel; the second one names and reads the new values.
        var database = await server.CreateDatabaseAsync();
        var kernel = await KernelAsync(database, hints: true);
        var other = await KernelAsync(database, hints: true);
        await other.GivenAsync(new RunCells(Id(), [Add(1m, "a", "b")]));
        CellOp[] ops = [Hint("a", "b", "c"), Get("a", "b", "c")];
        await kernel.GivenAsync(new RunCells(Id(), ops));
        await other.GivenAsync(new RunCells(Id(), [Add(2m, "a", "b", "c")]));

        var second = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new RunCells(Id(), ops)), Ct);

        Assert.Equal([3m, 3m, 2m], second.Events.Select(e => e.Event).OfType<CellsRead>().Single().Readings.Select(r => r.Sum));
    }

    [Fact]
    public async Task Rows_loaded_ahead_and_rows_read_later_are_of_one_snapshot()
    {
        // [SCENARIO] ADR 0047 "Which snapshot ... a prefetch cannot mix two states of the database": a and c always change
        // together. A committed read names a and b, then another server adds to a and c, then a (loaded ahead), b and c (not
        // loaded ahead) are read: both or neither show the addition.
        var database = await server.CreateDatabaseAsync();
        var kernel = await KernelAsync(database, hints: true);
        var other = await KernelAsync(database, hints: false);
        await other.GivenAsync(new RunCells(Id(), [Add(1m, "a", "b", "c")]));

        var seen = await kernel.ReadCommittedAsync(
            Ctx,
            reads =>
            {
                reads.Prefetch([Cell("a"), Cell("b")]);
                Wait(() => other.GivenAsync(new RunCells(Id(), [Add(1m, "a", "c")])));
                return (A: reads.Get<ToyPrefetchCell>(Cell("a"))?.Sum, B: reads.Get<ToyPrefetchCell>(Cell("b"))?.Sum, C: reads.Get<ToyPrefetchCell>(Cell("c"))?.Sum);
            },
            Ct);

        Assert.Equal(seen.A, seen.C);
        Assert.Equal(1m, seen.B);
        Assert.Equal(2m, (await kernel.StateAsync<ToyPrefetchCell>(Cell("c"), Ct))!.Sum);
    }

    /// <summary>A read function is synchronous, so the other server's commit inside it is waited for.</summary>
    private static void Wait(Func<Task> run) => Task.Run(run).GetAwaiter().GetResult();

    // ---- tenants ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Two_tenants_with_the_same_keys_in_their_own_databases_each_read_their_own_rows()
    {
        // [SCENARIO] Tenant isolation (one tenant per database): interleaved hinted commands of A and B on equal stream ids
        // read only their own tenant's cells, also a cell only A has.
        var a = await KernelAsync(await server.CreateDatabaseAsync(), hints: true);
        var b = await KernelAsync(await server.CreateDatabaseAsync(), hints: true);
        await a.GivenAsync(new RunCells(Id(), [Add(1m, "x", "y"), Add(9m, "only-a")]));
        var seeded = await b.ExecuteAsync(TenantB, CommandPlan.Of(new RunCells(Id(), [Add(100m, "x", "y")])), Ct);
        Assert.True(seeded.Committed, Canon.Json(seeded.Errors));

        var results = await Task.WhenAll(Enumerable.Range(0, 12).Select(i => Task.Run(
            () => (i % 2 == 0 ? a : b).ExecuteAsync(i % 2 == 0 ? Ctx : TenantB, CommandPlan.Of(new RunCells(Id(), [Hint("x", "y", "only-a"), Get("x", "y", "only-a")])), Ct), Ct)));

        foreach (var (result, index) in results.Select((r, i) => (r, i)))
        {
            Assert.True(result.Committed, Canon.Json(result.Errors));
            decimal?[] expected = index % 2 == 0 ? [1m, 1m, 9m] : [100m, 100m, null];
            Assert.Equal(expected, result.Events.Select(e => e.Event).OfType<CellsRead>().Single().Readings.Select(r => r.Sum));
        }
    }

    [Fact]
    public async Task In_a_database_two_tenants_share_a_hint_answers_what_the_unhinted_command_answers()
    {
        // [SCENARIO] Tenant isolation, the shared database of today (Kernel.md, "One kernel database serves every tenant"):
        // whatever a command of tenant B may see of a stream tenant A wrote, naming it ahead shows no more and no less.
        var ids = (Id(), Id(), Id());
        var outcomes = new List<string>();
        foreach (var hints in new[] { true, false })
        {
            var kernel = await KernelAsync(await server.CreateDatabaseAsync(), hints);
            await kernel.GivenAsync(new RunCells(ids.Item1, [Add(1m, "x", "y")]));
            var read = await kernel.ExecuteAsync(TenantB, CommandPlan.Of(new RunCells(ids.Item2, [Hint("x", "y", "z"), Get("x", "z"), Versioned("y")])), Ct);
            var written = await kernel.ExecuteAsync(TenantB, CommandPlan.Of(new RunCells(ids.Item3, [Hint("x", "z"), Get("z", "x"), Add(1m, "z")])), Ct);
            outcomes.Add(PrefetchOutcome.Of(read) + PrefetchOutcome.Of(written) + Canon.Streams(await kernel.StreamsAsync(Ct)));
        }

        Assert.Equal(outcomes[1], outcomes[0]);
    }
}
