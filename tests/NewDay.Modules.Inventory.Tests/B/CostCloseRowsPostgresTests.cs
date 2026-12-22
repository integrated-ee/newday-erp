using CsCheck;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.B.CostCloseRowsKit;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// The rows behind the close blocker <c>cost.pending</c> (<see cref="CostCloseRows"/>, #771) on PostgreSQL (Testcontainers;
/// needs Docker): a period close meets a posting or a batch, one between the other's phases, and loses nothing it did not
/// see; random histories give the in-memory kernel's rows, and so do a rebuild, a replay and the first start of a database
/// written before the rows existed; postings, batches and closes at the same time lose nothing and never deadlock.
/// </summary>
public sealed class CostCloseRowsPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);

    private static readonly string[] Nos = ["I-001", "I-002", "I-003", "I-004", "I-005"];

    private static async Task<ExecutionResult> OkAsync(PostgresKernel kernel, CommandPlan plan, CommandContext? context = null)
    {
        var result = await kernel.ExecuteAsync(context ?? AnnaPosts, plan, Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(plan.Commands[0].GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static Task<ExecutionResult> OkAsync(PostgresKernel kernel, params Command[] commands) =>
        OkAsync(kernel, commands.Length == 1 ? CommandPlan.Of(commands[0]) : new CommandPlan(Id(), commands));

    private static Task<PostgresKernel> StartAsync(string database, KernelTestHooks? hooks = null, int maxPlanFootprint = CommandPlan.DefaultMaxPlanFootprint) =>
        PostgresKernel.CreateAsync(database, CostingModules(), new PostgresKernelOptions { Hooks = hooks, MaxPlanFootprint = maxPlanFootprint }, Ct);

    /// <summary>The rows are the scan's, a replay gives the same, and so are the blockers of every month. Returns the rows.</summary>
    private static async Task<string[]> CheckAsync(PostgresKernel kernel)
    {
        var streams = await kernel.StreamsAsync(Ct);
        var scan = AssertTheRowsAreTheScan(Company, streams, await kernel.ReadLogAsync(Ct));
        Assert.Equal(CostCloseRowsKit.Text(streams), CostCloseRowsKit.Text(await kernel.ReplayAsync(Ct)));
        foreach (var start in new[] { Oct1, Nov(1), December(1) })
        {
            var end = start.AddMonths(1).AddDays(-1);
            Assert.Equal(Blockers(scan, end), await BlockersAsync(kernel, Company, start, end));
        }

        return Rows(Company, streams);
    }

    // ---- a period close meets a posting or a batch --------------------------------------------------------------------------

    /// <summary>
    /// At SHOP, I-001 moved last in October, I-002 in November, I-003 in November and in December; all costed but I-003's
    /// December movement. October is closed.
    /// </summary>
    private static async Task<PostgresKernel> ThreeMonthsAsync(string database)
    {
        var kernel = await StartAsync(database);
        foreach (var command in (Command[])
        [
            .. CostingGivens(), .. Nos.Take(3).Select(no => Item(no, "Part " + no, "PCS")), new ReopenPeriod(Id(), Oct1),
            Receipt(new DateOnly(2026, 10, 5), Shop, RLine("I-001", 10m, 1.00m)),
            Receipt(Nov(5), Shop, RLine("I-002", 10m, 1.00m), RLine("I-003", 10m, 1.00m)),
            .. Nos.Take(3).Select(no => Adjust(no, Shop)),
            Receipt(December(2), Shop, RLine("I-003", 10m, 1.00m)),
            new ClosePeriod(Id(), Oct1),
        ])
        {
            await OkAsync(kernel, command);
        }

        Assert.Equal(["I-001:SHOP 1/1", "I-002:SHOP 1/1", "I-003:SHOP 1/2"], await CheckAsync(kernel));
        return kernel;
    }

    /// <summary>
    /// The close of November and another command meet: one is decided, the other commits on another app server, then the first
    /// takes its locks. Returns the first one's result, the rows after both, and how often the first was decided again.
    /// </summary>
    private async Task<(ExecutionResult Decided, string[] Rows, long Reruns)> MeetAsync(bool theCloseIsDecidedFirst, Command other, params Command[] before)
    {
        Command close = new ClosePeriod(Id(), Nov(1));
        var (decided, between) = theCloseIsDecidedFirst ? (close, other) : (other, close);
        var database = await postgres.CreateDatabaseAsync();
        await using var second = await ThreeMonthsAsync(database);
        foreach (var command in before)
        {
            await OkAsync(second, command);
        }

        var met = 0;
        await using var first = await StartAsync(database, new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, _) =>
            {
                if (plan.PlanId == decided.CommandId && attempt == 0)
                {
                    met++;
                    await OkAsync(second, between);
                }
            },
        });

        var result = await first.ExecuteAsync(AnnaPosts, CommandPlan.Of(decided), Ct);

        Assert.Equal(1, met);
        return (result, await CheckAsync(first), first.Reruns);
    }

    [Theory]
    [InlineData("I-001", new[] { "I-001:SHOP 0/2", "I-002:SHOP 1/1", "I-003:SHOP 1/2" }, true)]
    [InlineData("I-002", new[] { "I-002:SHOP 1/2", "I-003:SHOP 1/2" }, true)]
    [InlineData("I-003", new[] { "I-002:SHOP 1/1", "I-003:SHOP 1/3" }, false)]
    public async Task A_posting_after_the_period_that_meets_its_close_is_not_lost(string item, string[] rows, bool makesPending)
    {
        // [SCENARIO] An issue on 3 December of an item the close is about to take out (I-001), of one that is costed (I-002) and
        // of one that is pending already (I-003), in both orders. The close takes out what the rows hold when it commits, not
        // when it was decided; it is decided again only when the issue made the item pending.
        var closeFirst = await MeetAsync(theCloseIsDecidedFirst: true, Issue(December(3), Shop, ILine(item, 1m)));
        Assert.True(closeFirst.Decided.Committed, Json(closeFirst.Decided.Errors));
        Assert.Equal(rows, closeFirst.Rows);
        Assert.Equal(makesPending, closeFirst.Reruns > 0);

        var issueFirst = await MeetAsync(theCloseIsDecidedFirst: false, Issue(December(3), Shop, ILine(item, 1m)));
        Assert.True(issueFirst.Decided.Committed, Json(issueFirst.Decided.Errors));
        Assert.Equal(rows, issueFirst.Rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_batch_that_meets_a_close_is_not_lost(bool theCloseIsDecidedFirst)
    {
        // [SCENARIO] The batch of I-003's December movement.
        var (decided, rows, _) = await MeetAsync(theCloseIsDecidedFirst, Adjust("I-003", Shop, 2, 2));

        Assert.True(decided.Committed, Json(decided.Errors));
        Assert.Equal(["I-002:SHOP 1/1", "I-003:SHOP 2/2"], rows);
    }

    [Fact]
    public async Task A_posting_in_the_period_that_meets_its_close_is_refused_and_leaves_no_trace()
    {
        // [SCENARIO] An issue on 29 November is decided, November closes, and the issue is decided again: the period is closed.
        // (The other order, the close refused for the issue, is CostPendingOpenSetPostgresTests'.)
        var (decided, rows, _) = await MeetAsync(theCloseIsDecidedFirst: false, Issue(Nov(29), Shop, ILine("I-002", 1m)));

        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(decided.Errors).Code);
        Assert.Equal(["I-002:SHOP 1/1", "I-003:SHOP 1/2"], rows);
    }

    [Fact]
    public async Task A_posting_in_an_older_open_period_that_meets_a_later_close_is_not_lost()
    {
        // [SCENARIO] October is open again while November closes, and an issue of I-001 on 20 October is dated in the very days the
        // close takes out. Committed before the close takes its locks, it makes the close decide again and refuse; committed
        // after the close, it brings I-001 back.
        Command Issued() => Issue(new DateOnly(2026, 10, 20), Shop, ILine("I-001", 1m));
        var closeFirst = await MeetAsync(theCloseIsDecidedFirst: true, Issued(), new ReopenPeriod(Id(), Oct1));
        Assert.Equal([(PeriodErrorCodes.CloseBlocked, null), (InventoryErrors.CostPending, "I-001")], closeFirst.Decided.Errors.Select(e => (e.Code, e.Args!.TryGetValue("item", out var item) ? item : null)));
        Assert.Equal(["I-001:SHOP 1/2", "I-002:SHOP 1/1", "I-003:SHOP 1/2"], closeFirst.Rows);
        Assert.True(closeFirst.Reruns > 0);

        var issueFirst = await MeetAsync(theCloseIsDecidedFirst: false, Issued(), new ReopenPeriod(Id(), Oct1));
        Assert.True(issueFirst.Decided.Committed, Json(issueFirst.Decided.Errors));
        Assert.Equal(["I-001:SHOP 0/2", "I-002:SHOP 1/1", "I-003:SHOP 1/2"], issueFirst.Rows);
    }

    [Fact]
    public async Task Costs_pending_after_the_period_for_many_items_do_not_make_its_close_too_large()
    {
        // [SCENARIO] 60 items received on 1 December and not costed yet, half of them new and half costed in November. November
        // closes in a kernel that lets a plan touch 150 names beside the rows of the last movements; with three names read of
        // each item it would be refused kernel.plan-too-large. What the close did not read of them it does not miss: an issue
        // of another item on 29 November, in a row that already lists one of the 60, commits between the close's phases, and
        // the close is decided again and refused for it. One of the 60 that moves once more does not make it decide again.
        var pending = CostPendingOpenSetKit.ItemNos(60);
        static int Row(string no) => CostCloseRows.Bucket(CostCloseRows.Pair(no, Shop), CostCloseRows.PostedBuckets);
        var other = CostPendingOpenSetKit.ItemNos(999).Skip(pending.Length).First(no => pending.Any(p => Row(p) == Row(no)));
        var database = await postgres.CreateDatabaseAsync();
        await using var second = await StartAsync(database);
        string[] costed = [.. pending.Take(30), other];
        foreach (var command in (Command[])
        [
            .. CostingGivens(), .. pending.Append(other).Select(no => Item(no, "Part " + no, "PCS")),
            Receipt(Nov(5), Shop, [.. costed.Select(no => RLine(no, 10m, 1.00m))]), .. costed.Select(no => Adjust(no, Shop)),
            Receipt(December(1), Shop, [.. pending.Select(no => RLine(no, 10m, 1.00m))]),
        ])
        {
            await OkAsync(second, command);
        }

        var between = new Dictionary<Guid, Command>();
        await using var limited = await StartAsync(
            database,
            new KernelTestHooks
            {
                BetweenPhases = async (plan, attempt, _) =>
                {
                    if (attempt == 0 && between.Remove(plan.PlanId, out var command))
                    {
                        await OkAsync(second, command);
                    }
                },
            },
            maxPlanFootprint: 150 + CostCloseRows.PostedBuckets);
        async Task<(ExecutionResult Result, bool DecidedAgain)> CloseAsync(Command meanwhile)
        {
            var close = new ClosePeriod(Id(), Nov(1));
            between.Add(close.CommandId, meanwhile);
            var reruns = limited.Reruns;
            var result = await limited.ExecuteAsync(AnnaPosts, CommandPlan.Of(close), Ct);
            Assert.Empty(between);
            return (result, limited.Reruns > reruns);
        }

        var preview = await limited.SimulateAsync(AnnaPosts, CommandPlan.Of(new ClosePeriod(Id(), Nov(1))), Ct);
        Assert.True(preview.Succeeded, Json(preview.Errors));

        var (refused, again) = await CloseAsync(Issue(Nov(29), Shop, ILine(other, 1m)));
        Assert.Equal([PeriodErrorCodes.CloseBlocked, InventoryErrors.CostPending], refused.Errors.Select(e => e.Code));
        Assert.Equal((other, "2026-11-29", "2"), (refused.Errors[1].Args!["item"], refused.Errors[1].Args!["date"], refused.Errors[1].Args!["version"]));
        Assert.True(again);

        await OkAsync(second, Adjust(other, Shop));
        var (closed, onceMore) = await CloseAsync(Issue(December(2), Shop, ILine(pending[0], 1m)));
        Assert.True(closed.Committed, Json(closed.Errors));
        Assert.False(onceMore);
        Assert.Equal(60, CostCloseRowsKit.Left(Company, await second.StreamsAsync(Ct)).Length);
        _ = await CheckAsync(second);
    }

    // ---- rebuild, replay, first use -------------------------------------------------------------------------------------------

    /// <summary>Takes the rows out of the database, and their categories out of the list of those it has: as a database written before #771.</summary>
    private static async Task ForgetTheRowsAsync(string database, int rows)
    {
        await using var db = NpgsqlDataSource.Create(database);
        foreach (var (table, count) in new[] { ("stream", rows), ("sync_projection", Categories.Length) })
        {
            await using var remove = db.CreateCommand($"DELETE FROM {table} WHERE category = ANY($1)");
            remove.Parameters.Add(new NpgsqlParameter { Value = Categories });
            Assert.Equal(count, await remove.ExecuteNonQueryAsync(Ct));
        }
    }

    [Fact]
    public async Task Random_histories_with_closed_months_give_the_in_memory_rows_and_so_do_a_rebuild_a_replay_and_a_first_start()
    {
        // [INVARIANT] ADR 0017, 0023 and 0045 on the histories of CostCloseRowsTests: every plan the in-memory kernel committed,
        // committed again in the same order.
        await CostCloseRowsTests.Steps.SampleAsync(
            async steps =>
            {
                var memory = CostCloseRowsTests.Run(steps).Kernel;
                var expected = CostCloseRowsKit.Text(memory.Streams());
                var database = await postgres.CreateDatabaseAsync();
                await using (var kernel = await StartAsync(database))
                {
                    foreach (var plan in memory.Audit.GroupBy(a => a.PlanId))
                    {
                        // A plan of one command carries its id; its further steps are the kernel's own.
                        var a = plan.First();
                        await OkAsync(
                            kernel,
                            plan.Key == a.CommandId ? CommandPlan.Of(a.Command) : new CommandPlan(plan.Key, [.. plan.Select(step => step.Command)]),
                            new CommandContext(a.Tenant, a.Company, a.Actor, a.CorrelationId, a.OnBehalfOf, a.Provenance));
                    }

                    Assert.Equal(expected, CostCloseRowsKit.Text(await kernel.StreamsAsync(Ct)));
                    _ = await CheckAsync(kernel);
                    _ = await kernel.RebuildProjectionsAsync(Ct);
                    Assert.Equal(expected, CostCloseRowsKit.Text(await kernel.StreamsAsync(Ct)));
                }

                await ForgetTheRowsAsync(database, memory.Streams().Count(s => Categories.Contains(s.Key.Category)));
                await using var after = await StartAsync(database);
                Assert.Equal(expected, CostCloseRowsKit.Text(await after.StreamsAsync(Ct)));
                _ = await CheckAsync(after);
            },
            iter: 4,
            threads: 1);
    }

    [Fact]
    public async Task The_first_start_of_an_existing_database_lists_only_what_moved_since_its_last_closed_period()
    {
        // [SCENARIO] 60 items received in October and costed, two of them moved again in November and one in December; October
        // and November are closed, and only the December movement is pending. The new rows hold those three, not the 60, and
        // the first close of December is refused for the one.
        var nos = CostPendingOpenSetKit.ItemNos(60);
        var database = await postgres.CreateDatabaseAsync();
        int written;
        await using (var before = await StartAsync(database))
        {
            foreach (var command in (Command[])
            [
                .. CostingGivens(), .. nos.Select(no => Item(no, "Part " + no, "PCS")), new ReopenPeriod(Id(), Oct1),
                Receipt(new DateOnly(2026, 10, 5), Shop, [.. nos.Select(no => RLine(no, 10m, 1.00m))]),
                .. nos.Select(no => Adjust(no, Shop)),
                Issue(Nov(5), Shop, ILine(nos[0], 1m), ILine(nos[1], 1m)), Adjust(nos[0], Shop), Adjust(nos[1], Shop),
                new ClosePeriod(Id(), Oct1), new ClosePeriod(Id(), Nov(1)),
                Issue(December(2), Shop, ILine(nos[2], 1m)),
            ])
            {
                await OkAsync(before, command);
            }

            written = (await before.StreamsAsync(Ct)).Count(s => Categories.Contains(s.Key.Category));
        }

        await ForgetTheRowsAsync(database, written);
        await using var after = await StartAsync(database);
        var refused = await after.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), December(1))), Ct);

        Assert.Equal([(PeriodErrorCodes.CloseBlocked, null), (InventoryErrors.CostPending, "I-003")], refused.Errors.Select(e => (e.Code, e.Args!.TryGetValue("item", out var item) ? item : null)));
        Assert.Equal(["I-001:SHOP 2/2", "I-002:SHOP 2/2", "I-003:SHOP 0/2"], await CheckAsync(after));
        await OkAsync(after, Adjust(nos[2], Shop));
        await OkAsync(after, new ClosePeriod(Id(), December(1)));
        Assert.Equal(["I-003:SHOP 2/2"], await CheckAsync(after));
    }

    // ---- all at the same time -------------------------------------------------------------------------------------------------

    [Fact]
    public async Task Postings_batches_and_closes_at_the_same_time_lose_nothing_and_never_deadlock()
    {
        // [INVARIANT] Two app servers. Four writers move an item each between MAIN and SHOP in December, two one way and two the
        // other, and cost every transfer by a plan of two cost.adjust, the source first; a fifth item is issued by one more
        // writer while another costs it; meanwhile November is closed and reopened over and over, which rewrites every row.
        // Every plan commits, and at the end the rows are the scan's. The kernel decides a plan again after a deadlock, so
        // only the database's counter tells of one: it is first shown to move.
        var database = await postgres.CreateDatabaseAsync();
        await MakeOneDeadlockAsync(database);
        var before = await DeadlocksAsync(database);
        Assert.True(before >= 1, "The counter did not move for a deadlock on advisory locks; it would prove nothing.");

        const int steps = 12;
        await using (var one = await StartAsync(database))
        await using (var two = await StartAsync(database))
        {
            foreach (var command in (Command[])
            [
                .. CostingGivens(), .. Nos.Select(no => Item(no, "Part " + no, "PCS")),
                Receipt(Nov(2), Main, [.. Nos.Select(no => RLine(no, 100m, 1.00m, A01))]), Receipt(Nov(2), Shop, [.. Nos.Select(no => RLine(no, 100m, 1.00m))]),
                .. Nos.SelectMany(no => new[] { Adjust(no, Main), Adjust(no, Shop) }),
            ])
            {
                await OkAsync(one, command);
            }

            var issuing = Task.Run(
                async () =>
                {
                    for (var step = 0; step < 2 * steps; step++)
                    {
                        await OkAsync(one, step % 2 == 0 ? Issue(December(3), Shop, ILine(Nos[4], 1m)) : Issue(December(3), Main, ILine(Nos[4], 1m, A01)));
                    }
                },
                Ct);
            var moving = Enumerable.Range(0, 4).Select(writer => Task.Run(
                async () =>
                {
                    var no = Nos[writer];
                    for (var step = 0; step < steps; step++)
                    {
                        // Transfers and batches of one writer run on different servers, and so do the writers' transfers.
                        var (transfers, batches) = (writer + step) % 2 == 0 ? (one, two) : (two, one);
                        if (writer % 2 == 0)
                        {
                            await OkAsync(transfers, Transfer(December(3), Main, Shop, TLine(no, 1m, fromBin: A01)));
                            await OkAsync(batches, Adjust(no, Main), Adjust(no, Shop));
                        }
                        else
                        {
                            await OkAsync(transfers, Transfer(December(3), Shop, Main, TLine(no, 1m, toBin: A01)));
                            await OkAsync(batches, Adjust(no, Shop), Adjust(no, Main));
                        }
                    }
                },
                Ct)).ToArray();
            var posting = Task.WhenAll([issuing, .. moving]);
            var costing = Task.Run(
                async () =>
                {
                    for (var turn = 0; !issuing.IsCompleted; turn++)
                    {
                        var result = await two.ExecuteAsync(AnnaPosts, CommandPlan.Of(Adjust(Nos[4], turn % 2 == 0 ? Shop : Main)), Ct);
                        Assert.True(result.Committed || result.Errors.Single().Code == InventoryErrors.CostUpToDate, Json(result.Errors));
                    }
                },
                Ct);
            var closes = 0;
            for (; !posting.IsCompleted || closes == 0; closes++)
            {
                await OkAsync(closes % 2 == 0 ? one : two, new ClosePeriod(Id(), Nov(1)));
                await OkAsync(closes % 2 == 0 ? two : one, new ReopenPeriod(Id(), Nov(1)));
            }

            await Task.WhenAll(posting, costing);
            Assert.True(closes >= 3, $"November closed only {closes} times.");

            var left = (await CheckAsync(one)).Where(r => r.Split(' ', '/') is var w && w[1] != w[2]).ToArray();
            Assert.All(left, l => Assert.StartsWith(Nos[4] + ":", l, StringComparison.Ordinal));
            foreach (var pair in left)
            {
                await OkAsync(one, Adjust(Nos[4], pair.Split(':', ' ')[1]));
            }

            Assert.All(await CheckAsync(one), r => Assert.True(r.Split(' ', '/') is var w && w[1] == w[2], r));
        }

        Assert.Equal(before, await DeadlocksAsync(database));
    }

    private static async Task<NpgsqlConnection> OpenAsync(string database)
    {
        var connection = new NpgsqlConnection(new NpgsqlConnectionStringBuilder(database) { Pooling = false }.ConnectionString);
        await connection.OpenAsync(Ct);
        return connection;
    }

    private static async Task<object?> RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    /// <summary>The deadlocks the database has counted, once every other session is ended: a session writes its counts when it exits.</summary>
    private static async Task<long> DeadlocksAsync(string database)
    {
        await using var connection = await OpenAsync(database);
        for (var attempt = 0; attempt < 100 && (long)(await RunAsync(connection, "SELECT count(pg_terminate_backend(pid)) FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()"))! > 0; attempt++)
        {
            await Task.Delay(100, Ct);
        }

        await RunAsync(connection, "SELECT pg_sleep(0.5)");
        return (long)(await RunAsync(connection, "SELECT deadlocks FROM pg_stat_database WHERE datname = current_database()"))!;
    }

    /// <summary>One deadlock of two sessions on advisory locks, which are what the kernel takes.</summary>
    private static async Task MakeOneDeadlockAsync(string database)
    {
        await using var first = await OpenAsync(database);
        await using var second = await OpenAsync(database);
        await RunAsync(first, "BEGIN; SELECT 1 FROM pg_advisory_xact_lock(1)");
        await RunAsync(second, "BEGIN; SELECT 1 FROM pg_advisory_xact_lock(2)");
        var deadlocked = 0;
        foreach (var crossed in new[] { RunAsync(first, "SELECT 1 FROM pg_advisory_xact_lock(2)"), RunAsync(second, "SELECT 1 FROM pg_advisory_xact_lock(1)") })
        {
            try
            {
                await crossed;
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.DeadlockDetected)
            {
                deadlocked++;
            }
        }

        Assert.Equal(1, deadlocked);
    }
}
