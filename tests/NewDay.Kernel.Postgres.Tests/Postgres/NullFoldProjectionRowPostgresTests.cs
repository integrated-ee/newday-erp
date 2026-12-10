using System.Collections.Concurrent;
using System.Text.Json;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/kernel-ids-audit.md section 3a (#627) on PostgreSQL: kept versions (KN5), the lock of a row that stays
/// absent (KN6), concurrent writers (KN7), every rebuild path and parity with the in-memory kernel (KN8), the schema step
/// that refolds a database written before the change (KN9) and the kept-version guard (KN9b). Each test has its own
/// database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class NullFoldProjectionRowPostgresTests(PostgresServer server)
{
    /// <summary>The kernel schema before #627's step: what a database written by the previous release is at.</summary>
    private const int PreviousSchema = 15;

    private const string T = "T";

    private static readonly StreamId Row = NullFoldTallyModule.Row(T);

    private static readonly string[] Tags = ["a", "b", "c"];

    public static TheoryData<TallyForm> Forms => [TallyForm.SingleKey, TallyForm.ByKeys, TallyForm.KeepVersions];

    public static TheoryData<TallyForm, int> FormsAndSeeds
    {
        get
        {
            var data = new TheoryData<TallyForm, int>();
            foreach (var form in new[] { TallyForm.SingleKey, TallyForm.ByKeys, TallyForm.KeepVersions })
            {
                foreach (var seed in new[] { 1, 2, 3, 4 })
                {
                    data.Add(form, seed);
                }
            }

            return data;
        }
    }

    private static Guid Id() => Guid.NewGuid();

    /// <summary>A deterministic pseudo-random number in [0, range).</summary>
    private static int Pick(int seed, int step, int salt, int range) =>
        (int)((((uint)seed * 2654435761u) ^ ((uint)step * 40503u) ^ ((uint)salt * 2246822519u) ^ ((uint)(step * salt) * 97u)) % (uint)range);

    /// <summary>Random plans of one to three tallies over three tags: null, non-null and Clear folds, some reading the row.</summary>
    private static Command[][] RandomPlans(int seed, int plans, bool reads = true) =>
        [.. Enumerable.Range(0, plans).Select(p => Enumerable.Range(0, 1 + Pick(seed, p, 1, 3)).Select(i =>
        {
            var step = (p * 7) + i;
            var kind = Pick(seed, step, 2, 6);
            return (Command)new TallyTag(
                Id(),
                Tags[Pick(seed, step, 3, Tags.Length)],
                kind < 2 ? null : 1 + Pick(seed, step, 4, 5),
                Clear: kind == 5,
                Read: reads && Pick(seed, step, 5, 2) == 0);
        }).ToArray())];

    private static Command WithoutRead(Command command) => command is TallyTag t ? t with { Read = false } : command;

    private static string Decided(ExecutionResult result) => Canon.Json(result.Steps.Select(s => new
    {
        s.Command,
        s.Events,
        s.Errors,
        Reads = s.Reads.OfType<VersionRead>().Select(r => new { Stream = r.Stream.ToString(), r.Version, r.ObservedVersion, r.PlanStep }).ToArray(),
    }).ToArray());

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task ExecuteSqlAsync(string connectionString, string sql, params object?[] values)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in values)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
        }

        await command.ExecuteNonQueryAsync(Ct);
    }

    private static int? TotalOf(string? json)
    {
        if (json is null)
        {
            return null;
        }

        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (string.Equals(property.Name, "total", StringComparison.OrdinalIgnoreCase))
            {
                return property.Value.GetInt32();
            }
        }

        throw new InvalidOperationException("A tally row without a total: " + json);
    }

    /// <summary>The kept versions of <c>toy.tally</c> rows: (key, version, total or null), ordered.</summary>
    private static async Task<string> KeptAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT key, version, state::text FROM projection_row_version WHERE category = 'toy.tally' ORDER BY key COLLATE \"C\", version", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<object>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(new { Key = reader.GetString(0), Version = reader.GetInt64(1), Total = TotalOf(reader.IsDBNull(2) ? null : reader.GetString(2)) });
        }

        return Canon.Json(rows);
    }

    /// <summary>The kept versions the rule gives a log, in the form of <see cref="KeptAsync"/>.</summary>
    private static string KeptOf(IEnumerable<ToyTallied> tallies) => Canon.Json(TallyModel.Histories(tallies)
        .OrderBy(h => h.Key, StringComparer.Ordinal)
        .SelectMany(h => h.Value.Select((s, i) => (object)new { Key = h.Key, Version = (long)(i + 1), Total = s?.Total }))
        .ToArray());

    private static async Task<string> ListedAsync(PostgresKernel kernel) =>
        Canon.Json((await kernel.ListIndexAsync(Ctx.Tenant, new ListIndexRead(NullFoldTallyModule.ByTotal, "all", 1000), Ct)).Select(r => new { r.SortKey, r.Row.Stream.Key }).ToArray());

    private static string ListedOf(IReadOnlyDictionary<StreamId, StreamSnapshot> rows) => Canon.Json(rows
        .Where(r => r.Value.State is Tally)
        .Select(r => new { SortKey = ((Tally)r.Value.State!).Total.ToString("D8", System.Globalization.CultureInfo.InvariantCulture), r.Key.Key })
        .OrderBy(r => r.SortKey, StringComparer.Ordinal).ThenBy(r => r.Key, StringComparer.Ordinal)
        .ToArray());

    private static async Task CommitAsync(PostgresKernel kernel, params Command[] plan)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(plan), Ct);
        Assert.True(result.Committed && result.Succeeded, "The plan must commit: " + Canon.Json(result.Errors));
    }

    // ---- KN5 ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task KN5_a_keep_versions_row_keeps_no_version_for_nothing_and_its_first_state_is_version_1()
    {
        // [SCENARIO] KN5 on PostgreSQL: no projection_row_version row for the null fold of nothing.
        var db = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.KeepVersions), cancellationToken: Ct);
        await CommitAsync(kernel, new TallyTag(Id(), T, null));

        Assert.Equal(0L, await ScalarAsync(db, "SELECT count(*) FROM projection_row_version WHERE category = 'toy.tally'"));
        Assert.Equal(0L, await ScalarAsync(db, "SELECT count(*) FROM stream WHERE category = 'toy.tally'"));
        // LoadVersion of a keep-versions row reads projection_row_version (ADR 0036): no version 1 is kept.
        Assert.Equal(Canon.Json(Array.Empty<object>()), await KeptAsync(db));

        await CommitAsync(kernel, new TallyTag(Id(), T, 3));

        Assert.Equal(Canon.Json(new object[] { new { Key = T, Version = 1L, Total = (int?)3 } }), await KeptAsync(db));
        Assert.Equal(1L, await ScalarAsync(db, "SELECT max(version) FROM projection_row_version WHERE category = 'toy.tally' AND key = 'T'"));
        Assert.Equal(new StreamSnapshot(new Tally(3), 1), await kernel.LoadAsync(Row, Ct));
    }

    // ---- KN6 ------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Forms))]
    public void KN6_a_plan_whose_only_fold_leaves_an_absent_row_absent_still_locks_it_exclusively(TallyForm form)
    {
        // [SCENARIO] KN6: the overlay lists the row at version 0 with a null state, and phase 2 locks it exclusively, so a
        // concurrent commit cannot create it between this plan's read and its commit.
        var state = new InMemoryKernel(NullFoldTallyModule.With(form));
        var outcome = new PlanRunner(state.Catalog).Run(Ctx, CommandPlan.Of(new TallyTag(Id(), T, null)), state, state);

        Assert.True(outcome.Succeeded, Canon.Json(outcome.Steps.SelectMany(s => s.Errors)));
        Assert.Equal([new ProjectedRow(Row, 0, null)], outcome.Projections.Where(p => p.Row.Category == NullFoldTallyModule.Category).ToArray());
        var locks = LockSet.For(outcome, Ctx).Locks.ToDictionary(l => l.Key, l => l.Value);
        Assert.True(locks.TryGetValue(LockSet.StreamKey(Row), out var exclusive) && exclusive, "toy.tally/T must be locked exclusively.");
    }

    // ---- KN7 ------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task KN7_concurrent_writers_with_retries_leave_every_row_equal_to_a_replay_of_the_log()
    {
        // [SCENARIO] KN7: three writers commit random null, non-null and Clear tallies on three tags. Writer 0's first plan
        // (no count on absent tag a) is decided and then held until writer 1's first plan (a, count 3) has committed, so
        // the null fold decided on nothing commits onto an existing row. About one plan in ten fails before COMMIT and
        // one in fifteen loses its reply; the caller retries the same plan.
        var db = await server.CreateDatabaseAsync();
        var first0 = CommandPlan.Of(new TallyTag(Id(), "a", null));
        var first1 = CommandPlan.Of(new TallyTag(Id(), "a", 3));
        var decided0 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var committed1 = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var failedBeforeCommit = new ConcurrentDictionary<Guid, bool>();
        var lostReply = new ConcurrentDictionary<Guid, bool>();
        var scripts = new[]
        {
            RandomPlans(11, 30).Select(CommandPlan.Of).Prepend(first0).ToArray(),
            RandomPlans(12, 30).Select(CommandPlan.Of).Prepend(first1).ToArray(),
            RandomPlans(13, 30).Select(CommandPlan.Of).ToArray(),
        };
        var index = scripts.SelectMany(s => s).Select((p, i) => (p.PlanId, i)).ToDictionary(x => x.PlanId, x => x.i);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == first0.PlanId && attempt == 0)
                {
                    decided0.TrySetResult();
                    await committed1.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                }
            },
            BeforeCommit = (plan, attempt, ct) =>
                plan.PlanId != first0.PlanId && plan.PlanId != first1.PlanId && index.TryGetValue(plan.PlanId, out var i) && i % 10 == 4 && failedBeforeCommit.TryAdd(plan.PlanId, true)
                    ? throw new InjectedFailureException("Injected failure before COMMIT.")
                    : Task.CompletedTask,
            AfterCommit = (plan, ct) =>
            {
                if (plan.PlanId == first1.PlanId)
                {
                    committed1.TrySetResult();
                }

                return plan.PlanId != first0.PlanId && plan.PlanId != first1.PlanId && index.TryGetValue(plan.PlanId, out var i) && i % 15 == 7 && lostReply.TryAdd(plan.PlanId, true)
                    ? throw new InjectedFailureException("Injected lost reply after COMMIT.")
                    : Task.CompletedTask;
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.SingleKey), new PostgresKernelOptions { Hooks = hooks }, Ct);

        async Task<ExecutionResult> UntilAnsweredAsync(CommandPlan plan)
        {
            for (var tries = 0; ; tries++)
            {
                try
                {
                    return await kernel.ExecuteAsync(Ctx, plan, Ct);
                }
                catch (InjectedFailureException) when (tries < 5)
                {
                    // The caller does not know whether it committed; it retries the same plan.
                }
            }
        }

        async Task<List<(CommandPlan Plan, ExecutionResult Result)>> RunAsync(CommandPlan[] script)
        {
            var done = new List<(CommandPlan, ExecutionResult)>();
            foreach (var plan in script)
            {
                done.Add((plan, await UntilAnsweredAsync(plan)));
            }

            return done;
        }

        var writer0 = Task.Run(() => RunAsync(scripts[0]), Ct);
        await decided0.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var others = new[] { Task.Run(() => RunAsync(scripts[1]), Ct), Task.Run(() => RunAsync(scripts[2]), Ct) };
        var results = (await Task.WhenAll(others.Prepend(writer0))).SelectMany(r => r).ToArray();

        Assert.All(results, r => Assert.True(r.Result.Committed && r.Result.Succeeded, "Every tally commits: " + Canon.Json(r.Result.Errors)));
        Assert.NotEmpty(failedBeforeCommit);
        Assert.NotEmpty(lostReply);
        var log = await kernel.ReadLogAsync(Ct);
        var tallied = log.Where(e => e.Event is ToyTallied).ToArray();
        Assert.Equal(results.SelectMany(r => r.Plan.Commands).Select(c => c.CommandId).Order(), tallied.Select(e => e.CommandId).Order());

        // Writer 1's count committed before writer 0's null fold on a, which therefore versions the existing row.
        var onA = tallied.Where(e => ((ToyTallied)e.Event).Tag == "a").Select(e => e.CommandId).ToList();
        Assert.True(onA.IndexOf(first1.Commands[0].CommandId) < onA.IndexOf(first0.Commands[0].CommandId), "Writer 1's first plan must commit first.");

        var stored = await kernel.StreamsAsync(Ct);
        var expected = TallyModel.Text(TallyModel.Rows(TallyModel.Tallies(log)));
        Assert.Equal(expected, TallyModel.Text(TallyModel.Only(stored)));
        Assert.Equal(expected, TallyModel.Text(TallyModel.Only(KernelRebuild.Streams(kernel.Catalog, log, []))));
        Assert.Equal(Canon.Streams(stored), Canon.Streams(await kernel.ReplayAsync(Ct)));
        Assert.Equal(ListedOf(TallyModel.Only(stored)), await ListedAsync(kernel));
    }

    // ---- KN8 ------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(FormsAndSeeds))]
    public async Task KN8_random_logs_store_the_rules_rows_both_kernels_agree_and_every_rebuild_gives_them_back(TallyForm form, int seed)
    {
        // [SCENARIO] KN8 on PostgreSQL: stored equals rebuilt (KernelRebuild.Streams, ReplayAsync, RebuildProjectionsAsync,
        // the first-use build) for every row; the in-memory kernel holds the same rows; no row has only null versions;
        // simulate of each plan equals its execute.
        var plans = RandomPlans(seed, 12);
        var reference = new InMemoryKernel(NullFoldTallyModule.With(form));
        var db = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(form), cancellationToken: Ct);
        foreach (var plan in plans)
        {
            var simulated = await kernel.SimulateAsync(Ctx, CommandPlan.Of(plan), Ct);
            var executed = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(plan), Ct);
            var inMemory = reference.Execute(Ctx, CommandPlan.Of(plan));
            Assert.True(executed.Committed, Canon.Json(executed.Errors));
            Assert.Equal(Decided(executed), Decided(simulated));
            Assert.Equal(Decided(executed), Decided(inMemory));
        }

        var log = await kernel.ReadLogAsync(Ct);
        var tallies = TallyModel.Tallies(log).ToArray();
        var expected = TallyModel.Text(TallyModel.Rows(tallies));
        var stored = await kernel.StreamsAsync(Ct);
        Assert.Equal(expected, TallyModel.Text(TallyModel.Only(stored)));
        Assert.Equal(expected, TallyModel.Text(TallyModel.Only(reference.Streams())));
        Assert.Equal(Canon.Streams(stored.Where(s => s.Key.Category.StartsWith("toy.", StringComparison.Ordinal)).ToDictionary()), Canon.Streams(reference.Streams().Where(s => s.Key.Category.StartsWith("toy.", StringComparison.Ordinal)).ToDictionary()));
        Assert.Equal(expected, TallyModel.Text(TallyModel.Only(KernelRebuild.Streams(kernel.Catalog, log, []))));
        Assert.Equal(expected, TallyModel.Text(KernelRebuild.SyncProjectionRows(kernel.Catalog, log, [NullFoldTallyModule.Category])));
        Assert.Equal(Canon.Streams(stored), Canon.Streams(await kernel.ReplayAsync(Ct)));
        Assert.Equal(ListedOf(TallyModel.Only(stored)), await ListedAsync(kernel));
        Assert.All(TallyModel.Histories(tallies).Values, h => Assert.NotNull(h[0]));
        var kept = form == TallyForm.KeepVersions ? KeptOf(tallies) : Canon.Json(Array.Empty<object>());
        Assert.Equal(kept, await KeptAsync(db));

        // RebuildProjectionsAsync gives the same rows and keeps the same versions.
        await kernel.RebuildProjectionsAsync(Ct);
        Assert.Equal(Canon.Streams(stored), Canon.Streams(await kernel.StreamsAsync(Ct)));
        Assert.Equal(ListedOf(TallyModel.Only(stored)), await ListedAsync(kernel));
        Assert.Equal(kept, await KeptAsync(db));

        // The first-use build: the same tallies committed while no module folded toy.tally, then the projection registered.
        var later = await server.CreateDatabaseAsync();
        await using (var without = await PostgresKernel.CreateAsync(later, [new NullFoldTallyEventsModule()], cancellationToken: Ct))
        {
            foreach (var plan in plans)
            {
                await CommitAsync(without, [.. plan.Select(WithoutRead)]);
            }
        }

        await using var built = await PostgresKernel.CreateAsync(later, NullFoldTallyModule.With(form), cancellationToken: Ct);
        Assert.Equal(expected, TallyModel.Text(TallyModel.Only(await built.StreamsAsync(Ct))));
        Assert.Equal(ListedOf(TallyModel.Only(stored)), await ListedAsync(built));

        // The first-use build keeps no versions today (only commits do); whatever it keeps must not be a null-only row.
        var keptLater = await KeptAsync(later);
        Assert.True(keptLater == Canon.Json(Array.Empty<object>()) || keptLater == kept, "The first-use build kept other versions than the rule gives: " + keptLater);
    }

    [Fact]
    public async Task KN8b_after_RebuildProjectionsAsync_a_commit_onto_a_row_with_kept_versions_keeps_exactly_the_next_version()
    {
        // [SCENARIO] KN8 (review of #627): RebuildProjectionsAsync rewrites the stream rows of a keep-versions category but
        // not its append-only kept versions; the next fold of a row with kept versions 1..3 must keep version 4, without a
        // (category, key, version) collision.
        var db = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.KeepVersions), cancellationToken: Ct);
        await CommitAsync(kernel, new TallyTag(Id(), T, null));
        await CommitAsync(kernel, new TallyTag(Id(), T, 3));
        await CommitAsync(kernel, new TallyTag(Id(), T, null));
        await CommitAsync(kernel, new TallyTag(Id(), T, null, Clear: true));
        await CommitAsync(kernel, new TallyTag(Id(), "other", 1));
        var keptBefore = await KeptAsync(db);
        Assert.Equal(KeptOf(TallyModel.Tallies(await kernel.ReadLogAsync(Ct))), keptBefore);
        Assert.Equal(3L, await ScalarAsync(db, "SELECT max(version) FROM projection_row_version WHERE category = 'toy.tally' AND key = 'T'"));

        await kernel.RebuildProjectionsAsync(Ct);
        Assert.Equal(keptBefore, await KeptAsync(db));
        Assert.Equal(new StreamSnapshot(null, 3), await kernel.LoadAsync(Row, Ct));

        await CommitAsync(kernel, new TallyTag(Id(), T, 4));

        var log = await kernel.ReadLogAsync(Ct);
        Assert.Equal(KeptOf(TallyModel.Tallies(log)), await KeptAsync(db));
        Assert.Equal(
            "T@4=4",
            await ScalarAsync(db, "SELECT string_agg(key || '@' || version || '=' || coalesce((state->>'total'), (state->>'Total'), 'null'), ';') FROM projection_row_version WHERE category = 'toy.tally' AND key = 'T' AND version > 3"));
        Assert.Equal(new StreamSnapshot(new Tally(4), 4), await kernel.LoadAsync(Row, Ct));
        Assert.Equal(Canon.Streams(await kernel.StreamsAsync(Ct)), Canon.Streams(await kernel.ReplayAsync(Ct)));
    }

    // ---- KN9 ------------------------------------------------------------------------------------------------------

    /// <summary>Copies the event log and the stream rows of <paramref name="from"/> into <paramref name="to"/>, as stored.</summary>
    private static async Task CopyLogAndStreamsAsync(string from, string to)
    {
        await using var source = new NpgsqlConnection(from);
        await source.OpenAsync(Ct);
        await using var target = new NpgsqlConnection(to);
        await target.OpenAsync(Ct);

        await using (var events = new NpgsqlCommand(
            "SELECT category, key, version, contract_name, schema_version, data::text, command_id, company, actor_id, actor_kind, correlation_id, committed_at FROM event ORDER BY position",
            source))
        await using (var reader = await events.ExecuteReaderAsync(Ct))
        {
            var rows = new List<object?[]>();
            while (await reader.ReadAsync(Ct))
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(values);
            }

            await reader.DisposeAsync();
            foreach (var row in rows)
            {
                await using var insert = new NpgsqlCommand(
                    "INSERT INTO event (category, key, version, contract_name, schema_version, data, command_id, company, actor_id, actor_kind, correlation_id, committed_at) VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7, $8, $9, $10, $11, $12)",
                    target);
                foreach (var value in row)
                {
                    insert.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value });
                }

                await insert.ExecuteNonQueryAsync(Ct);
            }
        }

        await using (var streams = new NpgsqlCommand("SELECT category, key, version, state::text FROM stream", source))
        await using (var reader = await streams.ExecuteReaderAsync(Ct))
        {
            var rows = new List<(string, string, long, string?)>();
            while (await reader.ReadAsync(Ct))
            {
                rows.Add((reader.GetString(0), reader.GetString(1), reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3)));
            }

            await reader.DisposeAsync();
            foreach (var (category, key, version, state) in rows)
            {
                await using var insert = new NpgsqlCommand("INSERT INTO stream (category, key, version, state) VALUES ($1, $2, $3, $4::jsonb)", target);
                insert.Parameters.Add(new NpgsqlParameter { Value = category });
                insert.Parameters.Add(new NpgsqlParameter { Value = key });
                insert.Parameters.Add(new NpgsqlParameter { Value = version });
                insert.Parameters.Add(new NpgsqlParameter { Value = (object?)state ?? DBNull.Value });
                await insert.ExecuteNonQueryAsync(Ct);
            }
        }
    }

    /// <summary>
    /// A database at the previous schema whose log holds the tallies of <paramref name="history"/> (committed while no module
    /// folded toy.tally), and nothing of toy.tally yet: the test then inserts rows as the old kernel stored them.
    /// </summary>
    private async Task<string> OldDatabaseAsync(params Command[] history)
    {
        var scratch = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(scratch, [new NullFoldTallyEventsModule()], cancellationToken: Ct))
        {
            foreach (var command in history)
            {
                await CommitAsync(kernel, command);
            }
        }

        var old = await server.CreateDatabaseAsync();
        await using (var dataSource = NpgsqlDataSource.Create(old))
        {
            await KernelSchema.MigrateToAsync(dataSource, PreviousSchema, Ct);
        }

        await CopyLogAndStreamsAsync(scratch, old);
        return old;
    }

    [Fact]
    public async Task KN9_the_schema_step_refolds_a_null_only_row_of_the_previous_release_away()
    {
        // [SCENARIO] KN9: the previous kernel stored toy.tally/T at version 2 with a null state for two tallies without a
        // count, and recorded the category as folded. The upgrade forgets the folded categories, so the first start refolds
        // toy.tally under the rule: T is absent; the next count writes version 1.
        var db = await OldDatabaseAsync(new TallyTag(Id(), T, null), new TallyTag(Id(), T, null));
        await ExecuteSqlAsync(db, "INSERT INTO stream (category, key, version, state) VALUES ('toy.tally', $1, 2, NULL)", T);
        await ExecuteSqlAsync(db, "INSERT INTO sync_projection (category, built_at) VALUES ('toy.tally', now())");

        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.SingleKey), cancellationToken: Ct);

        Assert.Equal(StreamSnapshot.Empty, await kernel.LoadAsync(Row, Ct));
        Assert.Equal(0L, await ScalarAsync(db, "SELECT count(*) FROM stream WHERE category = 'toy.tally'"));
        Assert.Equal((long)KernelSchema.CurrentVersion, Convert.ToInt64(await ScalarAsync(db, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture));

        await CommitAsync(kernel, new TallyTag(Id(), T, 3));

        Assert.Equal(new StreamSnapshot(new Tally(3), 1), await kernel.LoadAsync(Row, Ct));
        var stored = await kernel.StreamsAsync(Ct);
        Assert.Equal(TallyModel.Text(TallyModel.Rows(TallyModel.Tallies(await kernel.ReadLogAsync(Ct)))), TallyModel.Text(TallyModel.Only(stored)));
        Assert.Equal(Canon.Streams(stored), Canon.Streams(await kernel.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task KN9d_the_upgrade_still_removes_the_rows_of_a_retired_sync_projection_category_and_refolds_the_registered_one()
    {
        // [SCENARIO] KN9 (review of #627): the schema-15 database also holds toy.retired, a synchronous projection category
        // the old kernel folded (in sync_projection, with stream rows) that no installed module registers any more. The
        // kernel removes a retired category's rows on start; the upgrade to the next schema must not lose that by
        // forgetting which categories were folded. The registered toy.tally is refolded under the rule: the null-only T
        // goes and U's stale row is replaced by the log's.
        var db = await OldDatabaseAsync(new TallyTag(Id(), T, null), new TallyTag(Id(), T, null), new TallyTag(Id(), "U", 2));
        await ExecuteSqlAsync(db, "INSERT INTO stream (category, key, version, state) VALUES ('toy.tally', $1, 2, NULL), ('toy.tally', 'U', 1, $2::jsonb)", T, KernelJson.Serialize(new Tally(99)));
        await ExecuteSqlAsync(db, "INSERT INTO stream (category, key, version, state) VALUES ('toy.retired', 'x', 3, $1::jsonb), ('toy.retired', 'y', 1, NULL)", KernelJson.Serialize(new Tally(1)));
        await ExecuteSqlAsync(db, "INSERT INTO sync_projection (category, built_at) VALUES ('toy.tally', now()), ('toy.retired', now())");

        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.SingleKey), cancellationToken: Ct);
        await kernel.LoadAsync(Row, Ct);

        Assert.Equal(0L, await ScalarAsync(db, "SELECT count(*) FROM stream WHERE category = 'toy.retired'"));
        Assert.Equal(0L, await ScalarAsync(db, "SELECT count(*) FROM sync_projection WHERE category = 'toy.retired'"));
        Assert.Equal(1L, await ScalarAsync(db, "SELECT count(*) FROM sync_projection WHERE category = 'toy.tally'"));
        Assert.Equal(StreamSnapshot.Empty, await kernel.LoadAsync(Row, Ct));
        Assert.Equal(new StreamSnapshot(new Tally(2), 1), await kernel.LoadAsync(NullFoldTallyModule.Row("U"), Ct));
        var stored = await kernel.StreamsAsync(Ct);
        Assert.Equal(Canon.Streams(stored), Canon.Streams(await kernel.ReplayAsync(Ct)));
    }

    // ---- KN9b -----------------------------------------------------------------------------------------------------

    private const string K = "k9b";

    /// <summary>
    /// A keep-versions row as a pre-change kernel kept it: a tally without a count then one with 3 kept versions 1 (null)
    /// and 2 (total 3); the rule rebuilds it at version 1, below the highest kept version.
    /// </summary>
    private async Task<string> KeptBelowDatabaseAsync(bool folded)
    {
        var db = await OldDatabaseAsync(new TallyTag(Id(), K, null), new TallyTag(Id(), K, 3));
        await using (var dataSource = NpgsqlDataSource.Create(db))
        {
            await KernelSchema.MigrateAsync(dataSource, Ct);
        }

        var three = KernelJson.Serialize(new Tally(3));
        await ExecuteSqlAsync(db, "INSERT INTO stream (category, key, version, state) VALUES ('toy.tally', $1, 2, $2::jsonb)", K, three);
        await ExecuteSqlAsync(db, "INSERT INTO projection_row_version (category, key, version, state) VALUES ('toy.tally', $1, 1, NULL), ('toy.tally', $1, 2, $2::jsonb)", K, three);
        if (folded)
        {
            await ExecuteSqlAsync(db, "INSERT INTO sync_projection (category, built_at) VALUES ('toy.tally', now())");
        }

        return db;
    }

    private static async Task<string> TallyRowsAsync(string db) => Canon.Json(new
    {
        Streams = await ScalarAsync(db, "SELECT coalesce(string_agg(key || '@' || version || '=' || coalesce(state::text, 'null'), ';' ORDER BY key), '') FROM stream WHERE category = 'toy.tally'"),
        Kept = await ScalarAsync(db, "SELECT coalesce(string_agg(key || '@' || version || '=' || coalesce(state::text, 'null'), ';' ORDER BY key, version), '') FROM projection_row_version WHERE category = 'toy.tally'"),
        Folded = await ScalarAsync(db, "SELECT count(*) FROM sync_projection WHERE category = 'toy.tally'"),
    });

    private static void AssertNamesTheRow(Exception refused)
    {
        // A clear kernel error, not the database's: a primary-key collision on projection_row_version also names the row.
        for (var e = refused; e is not null; e = e.InnerException)
        {
            Assert.False(e is NpgsqlException, "The guard must refuse before writing, not fail on a constraint: " + refused);
        }

        var message = refused.Message;
        Assert.Contains(NullFoldTallyModule.Category, message, StringComparison.Ordinal);
        Assert.Contains(K, message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task KN9b_RebuildProjectionsAsync_refuses_a_keep_versions_row_rebuilt_below_its_highest_kept_version_and_writes_nothing()
    {
        // [SCENARIO] KN9b (RebuildProjectionsAsync)
        var db = await KeptBelowDatabaseAsync(folded: true);
        await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.KeepVersions), cancellationToken: Ct);
        Assert.Equal(new StreamSnapshot(new Tally(3), 2), await kernel.LoadAsync(NullFoldTallyModule.Row(K), Ct));
        var before = await TallyRowsAsync(db);
        var streamsBefore = Canon.Streams(await kernel.StreamsAsync(Ct));

        var refused = await Assert.ThrowsAnyAsync<Exception>(() => kernel.RebuildProjectionsAsync(Ct));

        AssertNamesTheRow(refused);
        Assert.Equal(before, await TallyRowsAsync(db));
        Assert.Equal(streamsBefore, Canon.Streams(await kernel.StreamsAsync(Ct)));
    }

    [Fact]
    public async Task KN9b_the_first_use_build_refuses_a_keep_versions_row_rebuilt_below_its_highest_kept_version_and_writes_nothing()
    {
        // [SCENARIO] KN9b (the first-use build): toy.tally is not recorded as folded, so the kernel's first use folds it.
        var db = await KeptBelowDatabaseAsync(folded: false);
        var before = await TallyRowsAsync(db);

        var refused = await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            await using var kernel = await PostgresKernel.CreateAsync(db, NullFoldTallyModule.With(TallyForm.KeepVersions), cancellationToken: Ct);
            await kernel.LoadAsync(NullFoldTallyModule.Row(K), Ct);
        });

        AssertNamesTheRow(refused);
        Assert.Equal(before, await TallyRowsAsync(db));
    }
}
