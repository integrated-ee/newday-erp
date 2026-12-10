using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec <c>docs/specs/command-warnings.md</c> on PostgreSQL only: the <c>audit_record.warnings</c> column (CW2, CW32,
/// CW33), a committed step without an audit record is corruption (CW19), concurrent executions of the same command and
/// of two receipt deposits (CW23–CW26), migration 13 of a database with commits (CW31), a retry after the kernel
/// restarted, and the invariant "stored warnings are the decided warnings" under concurrency with retries and against
/// the in-memory kernel (identical results, audit records and <c>activity.list</c> pages).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class CommandWarningPostgresTests(PostgresServer server)
{
    private const string RestrictViolation = "23001";

    private static IModule[] Modules() => [new WarningFixtureModule()];

    private async Task<(PostgresKernel Kernel, string Database)> StartAsync(PostgresKernelOptions? options = null, Command[]? givens = null)
    {
        var database = await server.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(database, Modules(), options ?? new PostgresKernelOptions(), Ct);
        await kernel.GivenAsync(givens ?? WarningKit.Givens());
        return (kernel, database);
    }

    private static async Task<T?> ScalarAsync<T>(string database, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Ct);
        return result is null or DBNull ? default : (T)result;
    }

    private static async Task<int> SchemaVersionAsync(string database) =>
        Convert.ToInt32(await ScalarAsync<object>(database, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Runs SQL as the database owner with triggers off: a hand change no kernel path makes (test setup only).</summary>
    private static async Task AsOwnerWithoutTriggersAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SET session_replication_role = replica; " + sql + "; SET session_replication_role = origin;", connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static Task<string?> WarningsColumnAsync(string database, Guid commandId) =>
        ScalarAsync<string>(database, "SELECT warnings::text FROM audit_record WHERE command_id = @id", ("id", commandId));

    private static Task<AuditRecord> AuditAsync(PostgresKernel kernel, Guid commandId) => AuditAsync((IKernelHistory)kernel, commandId);

    private static async Task<AuditRecord> AuditAsync(IKernelHistory history, Guid commandId) =>
        Assert.Single(await history.FindAuditAsync(Ctx.Tenant, [commandId], Ct));

    // --- section 4: the column ----------------------------------------------------------------------------------------

    [Fact]
    public async Task CW2_CW32_the_column_holds_the_warnings_in_order_as_KernelJson_and_an_empty_array_when_none()
    {
        // [SCENARIO] CW2, CW32
        var (kernel, database) = await StartAsync();
        await using var _ = kernel;
        var (w2, n) = (WarningKit.W2(), WarningKit.N());

        var warned = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(w2), Ct);
        await kernel.ExecuteAsync(Ctx, CommandPlan.Of(n), Ct);

        var stored = JsonNode.Parse((await WarningsColumnAsync(database, w2.CommandId))!)!.AsArray();
        Assert.Equal(2, stored.Count);
        Assert.Equal([WarningFixtureErrors.LargeDeposit, WarningFixtureErrors.VeryLarge], stored.Select(w => w!["code"]!.GetValue<string>()));
        var expected = JsonSerializer.SerializeToNode(warned.Steps[0].Warnings, KernelJson.Options)!;
        Assert.True(JsonNode.DeepEquals(expected, stored), $"Stored {stored.ToJsonString()}, decided {expected.ToJsonString()}.");
        Assert.True(stored[0]!.AsObject().ContainsKey("suggestion"), "suggestion is written (null when absent).");
        Assert.Equal("R-1", stored[0]!["args"]!["receipt"]!.GetValue<string>());
        Assert.Equal("[]", await WarningsColumnAsync(database, n.CommandId));
    }

    [Theory]
    [InlineData("UPDATE audit_record SET warnings = '[]'")]
    [InlineData("UPDATE audit_record SET warnings = NULL")]
    public async Task CW33_the_column_is_append_only_like_the_rest_of_the_audit_record(string sql)
    {
        // [SCENARIO] CW33
        var (kernel, database) = await StartAsync();
        await using var _ = kernel;
        var w1 = WarningKit.W1();
        await kernel.GivenAsync(w1);

        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        var error = await Assert.ThrowsAsync<PostgresException>(() => command.ExecuteNonQueryAsync(Ct));

        Assert.Equal(RestrictViolation, error.SqlState);
        WarningKit.AssertLarge(Assert.Single((await AuditAsync(kernel, w1.CommandId)).Warnings), 1500m, null);
    }

    [Fact]
    public async Task CW19_a_committed_command_without_an_audit_record_is_corruption_not_no_warnings()
    {
        // [SCENARIO] CW19: LoadStepsAsync throws rather than returning the step without warnings.
        var (kernel, database) = await StartAsync();
        await using var _ = kernel;
        var w1 = WarningKit.W1();
        await kernel.GivenAsync(w1);
        await AsOwnerWithoutTriggersAsync(database, $"DELETE FROM audit_record WHERE command_id = '{w1.CommandId:D}'");

        await Assert.ThrowsAsync<InvalidOperationException>(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(w1), Ct));
    }

    [Fact]
    public async Task A_retry_after_the_kernel_restarted_returns_the_stored_warnings()
    {
        // Invariant: "a retry after restarting the PostgreSQL kernel returns them equal" (nothing held in memory).
        var (kernel, database) = await StartAsync();
        var plan = new CommandPlan(WarningKit.Id(), [WarningKit.W1(), WarningKit.N(), WarningKit.W2()]);
        var first = await kernel.ExecuteAsync(Ctx, plan, Ct);
        await kernel.DisposeAsync();

        await using var restarted = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        var retried = await restarted.ExecuteAsync(Ctx, plan, Ct);

        Assert.True(retried.Duplicate);
        Assert.Equal(first.Steps.Select(s => WarningKit.Json(s.Warnings)), retried.Steps.Select(s => WarningKit.Json(s.Warnings)));
        Assert.Equal(3, retried.Warnings.Count);
    }

    // --- section 2a: concurrency --------------------------------------------------------------------------------------

    /// <summary>Hooks that hold every first attempt of the given plan ids between the phases until <paramref name="count"/> of them have decided.</summary>
    private static KernelTestHooks Barrier(IReadOnlySet<Guid> planIds, int count, TaskCompletionSource decided)
    {
        var arrived = 0;
        return new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (attempt != 0 || !planIds.Contains(plan.PlanId))
                {
                    return;
                }

                if (Interlocked.Increment(ref arrived) == count)
                {
                    decided.TrySetResult();
                }

                await decided.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
            },
        };
    }

    [Fact]
    public async Task CW23_two_executions_of_the_same_command_at_once_commit_once_and_the_loser_returns_the_winners_warning()
    {
        // [SCENARIO] CW23: both decide before either writes; the loser's claim finds the id taken (StoredAsync).
        var w1 = WarningKit.W1();
        var decided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (kernel, _) = await StartAsync(new PostgresKernelOptions { Hooks = Barrier(new HashSet<Guid> { w1.CommandId }, 2, decided) });
        await using var __ = kernel;

        var results = await Task.WhenAll(
            Task.Run(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(w1), Ct), Ct),
            Task.Run(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(w1), Ct), Ct));

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Canon.Json(r.Errors)));
        var winner = Assert.Single(results, r => !r.Duplicate);
        var loser = Assert.Single(results, r => r.Duplicate);
        WarningKit.AssertLarge(Assert.Single(winner.Warnings), 1500m, null);
        Assert.Equal(WarningKit.Json(winner.Warnings), WarningKit.Json(loser.Warnings));
        Assert.Equal(WarningKit.Json(winner.Warnings), WarningKit.Json((await AuditAsync(kernel, w1.CommandId)).Warnings));
        Assert.Single(await kernel.ReadLogAsync(Ct), e => e.CommandId == w1.CommandId);
    }

    [Fact]
    public async Task CW24_a_second_execution_decided_after_the_first_committed_returns_the_stored_result_not_the_refusal()
    {
        // [SCENARIO] CW24: the first is held inside its commit until the second has decided on the snapshot without A2; the
        // second then meets the first's own effect (warnfx.account-exists) and must answer with the stored result
        // (RefusedAsync → StoredAsync), the winner's warning and no refusal.
        var open = new WarnOpenAccount(WarningKit.Id(), "A2", 2000m);
        var arrived = 0;
        var firstInCommit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondDecided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var hooks = new KernelTestHooks
        {
            BetweenPhases = (plan, attempt, _) =>
            {
                if (attempt == 0 && plan.PlanId == open.CommandId && Interlocked.Increment(ref arrived) == 2)
                {
                    secondDecided.TrySetResult();
                }

                return Task.CompletedTask;
            },
            BeforeCommit = async (plan, attempt, ct) =>
            {
                if (plan.PlanId == open.CommandId && firstInCommit.TrySetResult())
                {
                    try
                    {
                        await secondDecided.Task.WaitAsync(TimeSpan.FromSeconds(10), ct);
                    }
                    catch (TimeoutException)
                    {
                        // A kernel that serializes the second before it decides never lets it decide here: the outcome
                        // below must hold all the same.
                    }
                }
            },
        };
        var (kernel, _) = await StartAsync(new PostgresKernelOptions { Hooks = hooks });
        await using var __ = kernel;

        var first = Task.Run(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(open), Ct), Ct);
        await firstInCommit.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        var second = Task.Run(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(open), Ct), Ct);
        var results = await Task.WhenAll(first, second);

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, "Neither answer is the refusal: " + Canon.Json(r.Errors)));
        Assert.False(results[0].Duplicate);
        Assert.True(results[1].Duplicate);
        WarningKit.AssertLarge(Assert.Single(results[0].Warnings), 2000m, null);
        Assert.Equal(WarningKit.Json(results[0].Warnings), WarningKit.Json(results[1].Warnings));
        Assert.Equal(WarningKit.Json(results[0].Warnings), WarningKit.Json((await AuditAsync(kernel, open.CommandId)).Warnings));
    }

    [Fact]
    public async Task CW25_CW26_two_receipt_deposits_at_once_each_warn_about_the_receipt_they_drew_and_retry_with_it()
    {
        // [SCENARIO] CW25, CW26: both decide on the preview R-1; the one that commits second draws R-2 and its warning,
        // audit record and retry say R-2, never R-1.
        for (var round = 0; round < 3; round++)
        {
            var (w2, w2Prime) = (WarningKit.W2(), new WarnDeposit(WarningKit.Id(), "A1", 12500m, Receipt: true));
            var decided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var (kernel, _) = await StartAsync(new PostgresKernelOptions { Hooks = Barrier(new HashSet<Guid> { w2.CommandId, w2Prime.CommandId }, 2, decided) });
            await using var __ = kernel;

            var results = await Task.WhenAll(
                Task.Run(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(w2), Ct), Ct),
                Task.Run(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(w2Prime), Ct), Ct));

            Assert.All(results, r => Assert.True(r.Committed, Canon.Json(r.Errors)));
            Assert.Equal(["R-1", "R-2"], results.Select(r => Assert.Single(r.Numbers).Value).Order(StringComparer.Ordinal));
            foreach (var (command, result) in new[] { ((Command)w2, results[0]), (w2Prime, results[1]) })
            {
                var drawn = Assert.Single(result.Numbers).Value;
                Assert.Equal(drawn, result.Warnings[0].Args!["receipt"]);
                var audit = await AuditAsync(kernel, command.CommandId);
                Assert.Equal(WarningKit.Json(result.Warnings), WarningKit.Json(audit.Warnings));
                Assert.Equal(drawn, Assert.Single(audit.Numbers).Value);

                var retried = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
                Assert.True(retried.Duplicate);
                Assert.Equal(WarningKit.Json(result.Warnings), WarningKit.Json(retried.Warnings));
            }
        }
    }

    // --- section 4: migration 13 --------------------------------------------------------------------------------------

    private static async Task<string[]> ColumnsAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT column_name || ':' || data_type || ':' || is_nullable || ':' || coalesce(column_default, '') FROM information_schema.columns WHERE table_schema = current_schema() AND table_name = 'audit_record' ORDER BY ordinal_position",
            connection);
        var columns = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            columns.Add(reader.GetString(0));
        }

        return [.. columns];
    }

    private static Task<string?> RowsWithoutWarningsAsync(string database) =>
        ScalarAsync<string>(database, "SELECT string_agg((to_jsonb(a) - 'warnings')::text, E'\\n' ORDER BY a.command_id) FROM audit_record a");

    [Fact]
    public async Task CW31_a_database_at_12_with_commits_migrates_to_13_and_its_old_commits_read_as_without_warnings()
    {
        // [SCENARIO] CW31: a database written before migration 13 (made here by dropping the column of a fresh one, as the
        // owner with triggers off, since no kernel at 12 exists any more); then MigrateToAsync(…, 13).
        // At least 13: later migrations (14, #515's cost-object index) do not change what CW31 proves, since it migrates to 13 explicitly.
        Assert.True(KernelSchema.CurrentVersion >= 13, $"#324 brings kernel schema migration 13; CurrentVersion is {KernelSchema.CurrentVersion}.");
        var (kernel, database) = await StartAsync();
        var (w1, n) = (WarningKit.W1(), WarningKit.N());
        await kernel.GivenAsync(w1, n);
        await kernel.DisposeAsync();
        var columnsAt13 = await ColumnsAsync(database);
        Assert.Contains("warnings:jsonb:YES:", columnsAt13);
        await AsOwnerWithoutTriggersAsync(database, "ALTER TABLE audit_record DROP COLUMN warnings; UPDATE kernel_schema_version SET version = 12");
        var rowsAt12 = await RowsWithoutWarningsAsync(database);
        Assert.Equal(12, await SchemaVersionAsync(database));

        await using (var dataSource = NpgsqlDataSource.Create(database))
        {
            await KernelSchema.MigrateToAsync(dataSource, 13, Ct);
        }

        Assert.Equal(13, await SchemaVersionAsync(database));
        Assert.Equal(columnsAt13, await ColumnsAsync(database));
        Assert.Equal(rowsAt12, await RowsWithoutWarningsAsync(database));
        Assert.Null(await WarningsColumnAsync(database, w1.CommandId));

        await using var migrated = await PostgresKernel.CreateAsync(database, Modules(), new PostgresKernelOptions(), Ct);
        var retried = await migrated.ExecuteAsync(Ctx, CommandPlan.Of(w1), Ct);
        Assert.True(retried.Duplicate);
        Assert.Empty(retried.Warnings);
        Assert.Empty((await AuditAsync(migrated, w1.CommandId)).Warnings);

        var quiet = (await migrated.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { HasWarnings = false }, 50, null, Ct)).Entries.Select(e => e.Audit.CommandId).ToArray();
        Assert.Contains(w1.CommandId, quiet);
        Assert.Contains(n.CommandId, quiet);
        Assert.Empty((await migrated.FindActivityAsync(Ctx.Tenant, Ctx.Company, new ActivityQuery { HasWarnings = true }, 50, null, Ct)).Entries);

        // A commit after the migration stores its warnings again.
        var w2 = WarningKit.W2();
        await migrated.GivenAsync(w2);
        Assert.Equal(2, (await AuditAsync(migrated, w2.CommandId)).Warnings.Count);
    }

    // --- invariants: concurrency with retries; parity with the in-memory kernel ----------------------------------------

    private static readonly decimal[] Amounts = [50m, 1000m, 1000.01m, 1500m, 10000m, 10000.01m, 12000m];

    /// <summary>One plan of a concurrent batch: its deposits (amount index, receipt), whether it goes to the unknown account, and whether it is sent twice at once.</summary>
    public readonly record struct BatchPlan((int Amount, bool Receipt)[] Deposits, bool Refused, bool Twice);

    private static readonly Gen<BatchPlan> BatchPlans =
        Gen.Select(Gen.Select(Gen.Int[0, Amounts.Length - 1], Gen.Bool).Array[1, 3], Gen.Int[0, 5], Gen.Bool, (d, r, t) => new BatchPlan(d, r == 0, t));

    private async Task RunConcurrentAsync(BatchPlan[][] batches)
    {
        var (kernel, _) = await StartAsync();
        await using var __ = kernel;
        var committed = new List<(CommandPlan Plan, ExecutionResult Result)>();
        foreach (var batch in batches)
        {
            var plans = batch.Select(b => (b, new CommandPlan(WarningKit.Id(), [.. b.Deposits.Select(d => (Command)new WarnDeposit(WarningKit.Id(), b.Refused ? "A9" : "A1", Amounts[d.Amount], Receipt: d.Receipt))]))).ToArray();
            var sends = plans.SelectMany(p => Enumerable.Repeat(p.Item2, p.b.Twice ? 2 : 1)).ToArray();
            var results = await Task.WhenAll(sends.Select(plan => Task.Run(() => kernel.ExecuteAsync(Ctx, plan, Ct), Ct)));

            foreach (var group in sends.Zip(results).GroupBy(x => x.First.PlanId))
            {
                var plan = group.First().First;
                var answers = group.Select(x => x.Second).ToArray();
                if (!answers[0].Committed)
                {
                    Assert.All(answers, a => Assert.False(a.Committed));
                    Assert.Empty(await kernel.FindAuditAsync(Ctx.Tenant, [.. plan.Commands.Select(c => c.CommandId)], Ct));
                    continue;
                }

                var fresh = Assert.Single(answers, a => !a.Duplicate);
                Assert.All(answers.Where(a => a.Duplicate), a => Assert.Equal(fresh.Steps.Select(s => WarningKit.Json(s.Warnings)), a.Steps.Select(s => WarningKit.Json(s.Warnings))));
                foreach (var step in fresh.Steps)
                {
                    Assert.Equal(WarningKit.Json(step.Warnings), WarningKit.Json((await AuditAsync(kernel, step.Command.CommandId)).Warnings));
                    foreach (var warning in step.Warnings.Where(w => w.Args?.ContainsKey("receipt") == true))
                    {
                        Assert.Equal(Assert.Single(step.Numbers).Value, warning.Args!["receipt"]);
                    }
                }

                committed.Add((plan, fresh));
            }
        }

        var receipts = committed.SelectMany(c => c.Result.Numbers.Select(n => n.Value)).ToArray();
        Assert.Equal(receipts.Length, receipts.Distinct(StringComparer.Ordinal).Count());
        foreach (var (plan, result) in committed)
        {
            var retried = await kernel.ExecuteAsync(Ctx, plan, Ct);
            Assert.True(retried.Duplicate);
            Assert.Equal(result.Steps.Select(s => WarningKit.Json(s.Warnings)), retried.Steps.Select(s => WarningKit.Json(s.Warnings)));
        }
    }

    [Fact]
    public async Task Stored_warnings_are_the_decided_warnings_under_concurrency_with_retries()
    {
        // [SCENARIO] Invariant "stored warnings are the decided warnings", concurrent half: concurrent plans conflict on
        // series WR and on A1; a plan sent twice at once commits once and the loser returns the winner's warnings. The
        // scripted batch (two receipt deposits with warnings, one sent twice, a refused one) runs first, whatever the seed.
        BatchPlan[][] scripted =
        [[
            new([(6, true)], false, true),
            new([(4, true), (0, false)], false, false),
            new([(3, true)], true, true),
            new([(1, false)], false, true),
        ]];
        await RunConcurrentAsync(scripted);

        await BatchPlans.Array[1, 4].Array[1, 3].SampleAsync(async batches => await RunConcurrentAsync(batches), iter: 3, threads: 1);
    }

    [Fact]
    public async Task The_two_kernels_give_identical_results_audit_warnings_and_activity_pages()
    {
        // [SCENARIO] Invariant: "the two kernels give identical results, audit records and activity.list pages" (PV78
        // extended with hasWarnings). The same plans, ids included, on both; retries and refusals among them.
        await Gen.Select(Gen.Select(Gen.Int[0, Amounts.Length - 1], Gen.Bool, Gen.Int[0, 9]).Array[1, 3], Gen.Int[0, 4]).Array[1, 10].SampleAsync(
            async moves =>
            {
                // The givens are built once and sent to both kernels, so their command ids (and activity rows) match.
                var givens = WarningKit.Givens();
                var (pg, _) = await StartAsync(givens: givens);
                await using var __ = pg;
                var memory = new InMemoryKernel(Modules());
                foreach (var given in givens)
                {
                    Assert.True(memory.Execute(Ctx, CommandPlan.Of(given)).Committed);
                }

                var sent = new List<CommandPlan>();
                foreach (var (deposits, kind) in moves)
                {
                    var plan = kind == 4 && sent.Count > 0
                        ? sent[deposits.Length % sent.Count]
                        : new CommandPlan(WarningKit.Id(), [.. deposits.Select(d => (Command)new WarnDeposit(WarningKit.Id(), d.Item3 == 0 ? "A9" : "A1", Amounts[d.Item1], Receipt: d.Item2))]);
                    sent.Add(plan);

                    var m = memory.Execute(Ctx, plan);
                    var p = await pg.ExecuteAsync(Ctx, plan, Ct);

                    Assert.Equal(
                        Canon.Json(new { m.Committed, m.Duplicate, Steps = m.Steps.Select(s => new { s.Command.CommandId, s.Warnings, s.Errors, s.Numbers }) }),
                        Canon.Json(new { p.Committed, p.Duplicate, Steps = p.Steps.Select(s => new { s.Command.CommandId, s.Warnings, s.Errors, s.Numbers }) }));
                }

                var ids = sent.SelectMany(plan => plan.Commands.Select(c => c.CommandId)).Distinct().ToArray();
                string Audits(IEnumerable<AuditRecord> audits) => Canon.Json(audits.OrderBy(a => a.CommandId).Select(a => new { a.CommandId, a.Warnings }).ToArray());
                Assert.Equal(Audits(await memory.FindAuditAsync(Ctx.Tenant, ids, Ct)), Audits(await pg.FindAuditAsync(Ctx.Tenant, ids, Ct)));
                foreach (var hasWarnings in new bool?[] { true, false, null })
                {
                    var query = new ActivityQuery { HasWarnings = hasWarnings };
                    var fromMemory = (await memory.FindActivityAsync(Ctx.Tenant, Ctx.Company, query, ActivityQuery.MaxLimit, null, Ct)).Entries;
                    var fromPg = (await pg.FindActivityAsync(Ctx.Tenant, Ctx.Company, query, ActivityQuery.MaxLimit, null, Ct)).Entries;
                    Assert.Equal(fromMemory.Select(e => (e.Audit.CommandId, WarningKit.Json(e.Audit.Warnings))), fromPg.Select(e => (e.Audit.CommandId, WarningKit.Json(e.Audit.Warnings))));
                }
            },
            iter: 4,
            threads: 1);
    }
}
