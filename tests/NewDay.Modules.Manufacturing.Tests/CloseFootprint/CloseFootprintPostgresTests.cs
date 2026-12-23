using CsCheck;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.CloseFootprint.CloseKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.CloseFootprint;

/// <summary>
/// #809 on PostgreSQL 17: F2's property on histories run again there, F7 (a posting and a close at the same time; postings
/// on different orders) and F8 (rebuild, replay and an upgraded database). Every test makes its own database. Needs Docker.
/// </summary>
public sealed class CloseFootprintPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static Task<PostgresKernel> StartAsync(string database, KernelTestHooks? hooks = null) =>
        PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow), Hooks = hooks }, Ct);

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command, CommandContext? context = null)
    {
        var result = await pg.ExecuteAsync(context ?? Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task GivensAsync(PostgresKernel pg, params Command[] more)
    {
        foreach (var command in Givens().Concat(GStockM2()).Concat(more))
        {
            await OkAsync(pg, command);
        }
    }

    private static async Task<string[]> BlockersAsync(PostgresKernel pg, DateOnly month) =>
        Texts(await pg.ReadCommittedAsync(Ctx, r => r.Provide(PeriodSlots.CloseBlockers, new CloseBlockersRequest(Company, month, EndOf(month))), Ct));

    private static string Canon(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    private static async Task DrainAsync(PostgresKernel pg)
    {
        var costing = new CostingWorker(pg, pg, Ctx.Tenant);
        var production = new ProductionCostingWorker(pg, pg, Ctx.Tenant);
        var delivered = 0;
        for (var round = 1; ; round = NextRound(round))
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return;
            }

            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    /// <summary>
    /// Every command an in-memory company committed from its first one on (the givens and the workers' batches too), run
    /// again on PostgreSQL in the same order, with the same ids and actors. A follow-up step is not sent: its plan adds it.
    /// </summary>
    private static async Task RepeatAsync(PostgresKernel pg, InMemoryKernel company, Func<int, Task>? afterEach = null)
    {
        var i = 0;
        foreach (var audit in company.Audit.DistinctBy(a => a.PlanId))
        {
            await OkAsync(pg, audit.Command, new CommandContext(audit.Tenant, audit.Company, audit.Actor, audit.CorrelationId, audit.OnBehalfOf, audit.Provenance));
            if (afterEach is not null)
            {
                await afterEach(i++);
            }
        }
    }

    private static async Task AssertBlockersEqualTheScanAsync(PostgresKernel pg)
    {
        var scan = new Scan(await pg.StreamsAsync(Ct));
        foreach (var month in Months)
        {
            var (expected, actual) = (scan.Blockers(month), await BlockersAsync(pg, month));
            Assert.True(expected.SequenceEqual(actual, StringComparer.Ordinal), scan.Difference(month, expected, actual));
        }
    }

    // --- F2 and F8 on random histories --------------------------------------------------------------------------------------

    [Fact]
    public async Task F2_property_on_PostgreSQL_the_blockers_equal_the_scan_and_a_rebuild_changes_nothing()
    {
        // [PROPERTY] F2, F8: random histories, their committed commands repeated on PostgreSQL. The blockers equal the oracle's
        // after every tenth commit and at the end, and the in-memory kernel's; rebuild and replay give identical streams.
        var (histories, blocked) = (0, 0);
        await CloseHistory.Steps.SampleAsync(
            async steps =>
            {
                var history = CloseHistory.Begin();
                foreach (var step in steps)
                {
                    history.Apply(step);
                }

                var memory = history.H.Kernel;
                await using var pg = await StartAsync(await postgres.CreateDatabaseAsync());
                await RepeatAsync(pg, memory, i => i % 10 == 9 ? AssertBlockersEqualTheScanAsync(pg) : Task.CompletedTask);

                await AssertBlockersEqualTheScanAsync(pg);
                foreach (var month in Months)
                {
                    var expected = Blockers(memory, month);
                    Assert.Equal(expected, await BlockersAsync(pg, month));
                    blocked += expected.Length;
                }

                var written = Canon(await pg.StreamsAsync(Ct));
                _ = await pg.RebuildProjectionsAsync(Ct);
                Assert.Equal(written, Canon(await pg.StreamsAsync(Ct)));
                Assert.Equal(written, Canon(await pg.ReplayAsync(Ct)));
                await AssertBlockersEqualTheScanAsync(pg);
                histories++;
            },
            iter: 8,
            threads: 1);

        // Of 600 histories 373 end with a blocker: of four, none does in about one run of 50; of eight, in one of 2,400.
        Assert.True(histories >= 8);
        Assert.True(blocked > 0, "At least one history ends with a blocker, so the comparison is not vacuous.");
    }

    // --- F7: a posting and a close at the same time ---------------------------------------------------------------------------

    /// <summary>What another app server commits between the phases of November's close.</summary>
    public enum Between
    {
        Nothing,
        PostingOnAnOpenOrder,
        FirstPostingOfAnOrderReleasedMeanwhile,
        InvoiceDifferenceOnAClosedOrder,
        ReopenOfAClosedOrder,
        PostingInDecember,
    }

    [Theory]
    [InlineData(Between.Nothing)]
    [InlineData(Between.PostingOnAnOpenOrder)]
    [InlineData(Between.FirstPostingOfAnOrderReleasedMeanwhile)]
    [InlineData(Between.InvoiceDifferenceOnAClosedOrder)]
    [InlineData(Between.ReopenOfAClosedOrder)]
    [InlineData(Between.PostingInDecember)]
    public async Task F7_a_change_between_the_closes_phases_is_seen_by_the_close(Between change)
    {
        // [SCENARIO] F7: an open and a closed order, both caught up, so November can close. A change dated in November that
        // commits after the close was decided and before it takes its locks makes it rerun and refuse with that order. No
        // change, or one in December, does not stop it.
        var database = await postgres.CreateDatabaseAsync();
        var close = new ClosePeriod(Id(), Nov1);
        await using var other = await StartAsync(database);
        await GivensAsync(other, CloseHistory.HistoryGivens());
        var open = OrderNo(await OkAsync(other, CreateOrder(K, 10m, Nov(2))));
        await OkAsync(other, Release(open, Nov(2)));
        await OkAsync(other, Consume(open, Nov(3), Comp(1, 10m)));
        var closed = OrderNo(await OkAsync(other, CreateOrder(Tp, 1m, Nov(2))));
        await OkAsync(other, Release(closed, Nov(2)));
        var po = PoNo(await OkAsync(other, SubcontractPo(V3, Nov(2), M4PendingMembers.SubcontractLine(closed, 10, 1m, 12.50m))));
        await OkAsync(other, IssuePo(po));
        var receipt = GrNo(await OkAsync(other, Gr6(po, Nov(3), 1m)));
        await OkAsync(other, Output(closed, Nov(4), 1m, lot: "TP-1"));
        await OkAsync(other, CloseOrder(closed, Nov(5)));
        await DrainAsync(other);
        Assert.Empty(await BlockersAsync(other, Nov1));

        var blocker = "";
        async Task ChangeAsync()
        {
            switch (change)
            {
                case Between.PostingOnAnOpenOrder:
                    await OkAsync(other, Consume(open, Nov(10), Comp(1, 1m)));
                    await OkAsync(other, new AdjustCost(Id(), Sw, Plant));
                    blocker = Cost(open, Nov(10));
                    break;
                case Between.FirstPostingOfAnOrderReleasedMeanwhile:
                    var order = OrderNo(await OkAsync(other, CreateOrder(T, 10m, Nov(11))));
                    await OkAsync(other, Release(order, Nov(11)));
                    await OkAsync(other, Time(order, Nov(12), Op(20, 1m)));
                    blocker = Cost(order, Nov(12));
                    break;
                case Between.InvoiceDifferenceOnAClosedOrder:
                    await OkAsync(other, SubInvoice(receipt, Nov(20), 1m, 13.00m));
                    blocker = Cost(closed, Nov(20));
                    break;
                case Between.ReopenOfAClosedOrder:
                    await OkAsync(other, ReopenOrder(closed, Nov(21)));
                    blocker = Cost(closed, Nov(21));
                    break;
                case Between.PostingInDecember:
                    await OkAsync(other, Consume(open, Dec(1), Comp(1, 1m)));
                    break;
            }
        }

        await using var kernel = await StartAsync(database, new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, _) =>
            {
                if (plan.PlanId == close.CommandId && attempt == 0)
                {
                    await ChangeAsync();
                }
            },
        });

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(close), Ct);

        if (change is Between.Nothing or Between.PostingInDecember)
        {
            Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
            Assert.Empty(new Scan(await kernel.StreamsAsync(Ct)).Blockers(Nov1));
            return;
        }

        Assert.True(kernel.Reruns > 0, "The change must make the close rerun.");
        Assert.False(result.Committed, "The close was decided before the change and must not commit without seeing it.");
        Assert.Contains(blocker, Texts(result));
        Assert.Equal(new Scan(await kernel.StreamsAsync(Ct)).Blockers(Nov1), Texts(result));

        await DrainAsync(other);
        Assert.DoesNotContain(await BlockersAsync(other, Nov1), b => b.StartsWith(CostPending, StringComparison.Ordinal));
    }

    [Fact]
    public async Task F7_a_posting_racing_a_close_is_either_seen_by_it_or_refused_by_the_closed_period()
    {
        // [SCENARIO] F7: month after month, on two app servers at once: a time posting dated in the month (on an order open
        // since November, or the first posting of a new one) and the month's close. Exactly one of the two commits: the
        // posting, and the close is refused production.cost-pending for its order; or the close, and the posting is refused
        // period.closed. Never a closed month with an uncosted order.
        var database = await postgres.CreateDatabaseAsync();
        await using var a = await StartAsync(database);
        await using var b = await StartAsync(database);
        await GivensAsync(a);
        var old = OrderNo(await OkAsync(a, CreateOrder(M, 100m, Nov(1))));
        await OkAsync(a, Release(old, Nov(1)));
        await OkAsync(a, Time(old, Nov(1), Op(10, 1m)));
        await DrainAsync(a);
        var (seen, refused) = (0, 0);

        for (var round = 0; round < 14; round++)
        {
            var month = Nov1.AddMonths(round);
            var order = old;
            if (round % 2 == 1)
            {
                order = OrderNo(await OkAsync(a, CreateOrder(M, 10m, month)));
                await OkAsync(a, Release(order, month));
                await DrainAsync(a);
            }

            // The posting starts later and later in half of the rounds, so that the close often commits first.
            var (postAfter, closeAfter) = round % 4 < 2 ? (0, 0) : (25 * (round - 1), 0);
            async Task<ExecutionResult> SendAsync(PostgresKernel kernel, Command command, int delay)
            {
                await Task.Delay(delay, Ct);
                return await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            }

            var results = await Task.WhenAll(
                Task.Run(() => SendAsync(a, Time(order, month.AddDays(9), Op(10, 1m)), postAfter), Ct),
                Task.Run(() => SendAsync(b, new ClosePeriod(Id(), month), closeAfter), Ct));

            var (posting, close) = (results[0], results[1]);
            Assert.True(posting.Committed != close.Committed, $"{month:yyyy-MM}: exactly one commits, but the posting {posting.Committed} {Json(posting.Errors)}, the close {close.Committed} {Json(close.Errors)}");
            if (posting.Committed)
            {
                seen++;
                Assert.Equal(new[] { Cost(order, month.AddDays(9)) }, Texts(close));
                await DrainAsync(a);
                await OkAsync(b, new ClosePeriod(Id(), month));
            }
            else
            {
                refused++;
                Assert.Contains(posting.Errors, e => e.Code == PeriodErrorCodes.Closed);
            }

            Assert.Empty(new Scan(await a.StreamsAsync(Ct)).Blockers(month));
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"The posting committed first {seen} times, the close {refused} times.");
    }

    [Fact]
    public async Task F7_a_posting_whose_period_closes_between_its_phases_is_refused()
    {
        // [SCENARIO] F7, the other order made certain: the posting was decided while November was open and its order caught up,
        // so the close between its phases commits; the posting must then be refused period.closed.
        var database = await postgres.CreateDatabaseAsync();
        await using var other = await StartAsync(database);
        await GivensAsync(other);
        var order = OrderNo(await OkAsync(other, CreateOrder(M, 10m, Nov(1))));
        await OkAsync(other, Release(order, Nov(1)));
        await DrainAsync(other);
        var posting = Time(order, Nov(10), Op(10, 1m));
        await using var kernel = await StartAsync(database, new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, _) =>
            {
                if (plan.PlanId == posting.CommandId && attempt == 0)
                {
                    await OkAsync(other, new ClosePeriod(Id(), Nov1));
                }
            },
        });

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(posting), Ct);

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == PeriodErrorCodes.Closed);
        Assert.Empty(new Scan(await other.StreamsAsync(Ct)).Blockers(Nov1));
    }

    [Fact]
    public async Task F7_ordinary_postings_on_other_open_orders_between_the_phases_do_not_make_a_posting_rerun()
    {
        // [SCENARIO] F7: 70 open orders with a first posting each. While a progress report on the first is between its phases,
        // another app server posts a time entry on every other order. A progress report draws no number (the shared MP series
        // makes any two numbered postings rerun, today as well), so a rerun would come from a row the orders share.
        var database = await postgres.CreateDatabaseAsync();
        await using var other = await StartAsync(database);
        await GivensAsync(other);
        var orders = new List<string>();
        for (var i = 0; i < 70; i++)
        {
            var order = OrderNo(await OkAsync(other, CreateOrder(i == 0 ? K : T, 10m, Nov(2), i == 0 ? ProductionSharing.EquivalentUnits : ProductionSharing.Planned)));
            await OkAsync(other, Release(order, Nov(2)));
            await OkAsync(other, i == 0 ? Consume(order, Nov(3), Comp(1, 1m)) : Time(order, Nov(3), Op(20, 0.1m)));
            orders.Add(order);
        }

        await DrainAsync(other);
        var posting = Progress(orders[0], Nov(4), 0.5m);
        var between = 0;
        await using var kernel = await StartAsync(database, new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, _) =>
            {
                if (plan.PlanId == posting.CommandId && attempt == 0)
                {
                    foreach (var order in orders.Skip(1))
                    {
                        await OkAsync(other, Time(order, Nov(4), Op(20, 0.1m)));
                        between++;
                    }
                }
            },
        });

        await OkAsync(kernel, posting);

        Assert.Equal(69, between);
        Assert.Equal(0, kernel.Reruns);
    }

    // --- F8: rebuild and upgrade ----------------------------------------------------------------------------------------------

    /// <summary>
    /// A history with an order in every state the close can meet: <c>finished</c> (closed, costed, settled), <c>kit</c>
    /// (closed, with an unapplied notice), <c>painting</c> (closed, with an uncosted invoice difference), <c>table</c>
    /// (released, November unsettled), <c>uncosted</c> (released, uncosted postings of November and December), <c>idle</c>
    /// (released, costed) and <c>cancelled</c>.
    /// </summary>
    private static (InMemoryKernel Kernel, string[] November, string[] December, string Table) EveryState()
    {
        var h = NewHarness(CloseHistory.HistoryGivens());
        string New(string item)
        {
            var no = OrderNo(h.Run(CreateOrder(item, 2m, Nov(2))));
            h.Run(Release(no, Nov(2)));
            return no;
        }

        var finished = New(T);
        h.Run(Time(finished, Nov(3), Op(20, 1m)));
        h.Run(Output(finished, Nov(4), 2m, lot: "T-1"));
        h.Run(CloseOrder(finished, Nov(5)));
        var kit = New(K);
        h.Run(Consume(kit, Nov(3), Comp(2, 1m, lot: "L-R1")));
        h.Run(Output(kit, Nov(4), 2m));
        h.Run(CloseOrder(kit, Nov(5)));
        var painting = New(Tp);
        var po = PoNo(h.Run(SubcontractPo(V3, Nov(2), M4PendingMembers.SubcontractLine(painting, 10, 2m, 12.50m))));
        h.Run(IssuePo(po));
        var receipt = GrNo(h.Run(Gr6(po, Nov(3), 2m)));
        h.Run(Output(painting, Nov(4), 2m, lot: "TP-1"));
        h.Run(CloseOrder(painting, Nov(5)));
        var table = New(T);
        h.Run(Time(table, Nov(3), Op(20, 1m)));
        h.Run(Output(table, Nov(4), 1m, lot: "T-1"));
        var uncosted = New(K);
        var idle = New(K);
        h.Run(Consume(idle, Nov(3), Comp(1, 1m)));
        h.Run(new CancelProductionOrder(Id(), New(T)));

        h.StopProduction();
        h.Run(MatchInvoice(V1, "R-LATE", Dec(5), Movement(h.Kernel, R, Plant, 1)!.DocumentNo, 1, 10m, 8.50m));
        h.Run(SubInvoice(receipt, Dec(3), 2m, 13.00m));
        h.Run(Consume(uncosted, Nov(20), Comp(1, 1m)));
        h.Run(Consume(uncosted, Dec(20), Comp(1, 1m)));

        string[] november = [Cost(uncosted, Nov(20)), Variance(table, Nov1)];
        string[] december = [Cost(kit, Dec(5)), Cost(painting, Dec(3)), Cost(uncosted, Nov(20)), Variance(table, Nov1)];
        AssertBlocks(h, Nov1, november);
        AssertBlocks(h, Dec1, december);
        return (h.Kernel, november, december, table);
    }

    /// <summary>How the database lacks the rows of the modules' projections (#318, PC83).</summary>
    public enum Lacking
    {
        /// <summary>Every synchronous projection row of manufacturing and inventory missing, and the categories not listed.</summary>
        AllNotListed,

        /// <summary>The same rows missing, and the categories marked for a refold.</summary>
        AllMarkedForRefold,

        /// <summary>
        /// The upgrade itself: the rows that 69429902 (before #809) writes are there and listed, and only what a later version
        /// adds is missing. Until a version adds something this is a plain restart.
        /// </summary>
        OnlyWhatIsNewer,
    }

    /// <summary>The manufacturing and inventory categories <c>sync_projection</c> listed at 69429902, before #809.</summary>
    private static readonly string[] ListedBefore = [
        "inventory.account-uses",
        "inventory.cost-cycle-directory",
        "inventory.cost-cycle-order-directory",
        "inventory.cost-movement",
        "inventory.directory",
        "inventory.item-moved",
        "inventory.late-cost-latest",
        "inventory.lot",
        "inventory.movement",
        "inventory.on-hand",
        "inventory.reservation",
        "inventory.serial",
        "inventory.trace-degree",
        "inventory.trace-edge",
        "manufacturing.account-uses",
        "manufacturing.overhead-rule-directory",
        "manufacturing.production-graph-directory",
        "manufacturing.production-overhead-hours-directory",
        "manufacturing.production-pending-directory",
        "manufacturing.production-variance-pending-directory",
        "manufacturing.production-wip-entry",
    ];

    [Theory]
    [InlineData(Lacking.AllNotListed)]
    [InlineData(Lacking.AllMarkedForRefold)]
    [InlineData(Lacking.OnlyWhatIsNewer)]
    public async Task F8_a_database_with_orders_from_before_the_change_gives_the_same_blockers_on_its_first_close(Lacking lacking)
    {
        // [SCENARIO] F8
        var (memory, november, december, table) = EveryState();
        var database = await postgres.CreateDatabaseAsync();
        string written;
        await using (var before = await StartAsync(database))
        {
            await RepeatAsync(before, memory);
            written = Canon(await before.StreamsAsync(Ct));
        }

        await using (var db = NpgsqlDataSource.Create(database))
        {
            var listed = new List<string>();
            await using (var list = db.CreateCommand("SELECT category FROM sync_projection WHERE category LIKE 'manufacturing.%' OR category LIKE 'inventory.%' ORDER BY category COLLATE \"C\""))
            await using (var reader = await list.ExecuteReaderAsync(Ct))
            {
                while (await reader.ReadAsync(Ct))
                {
                    listed.Add(reader.GetString(0));
                }
            }

            TestContext.Current.TestOutputHelper?.WriteLine(string.Join(", ", listed.Select(c => $"\"{c}\"")));
            var missing = lacking == Lacking.OnlyWhatIsNewer ? listed.Except(ListedBefore).ToArray() : listed.ToArray();
            await using var remove = db.CreateCommand("DELETE FROM stream WHERE category = ANY($1)");
            remove.Parameters.Add(new NpgsqlParameter { Value = missing });
            var removed = await remove.ExecuteNonQueryAsync(Ct);
            Assert.True(lacking == Lacking.OnlyWhatIsNewer || removed > 0, "Rows must have been removed.");
            await using var mark = db.CreateCommand(lacking == Lacking.AllMarkedForRefold
                ? "UPDATE sync_projection SET built_at = '-infinity' WHERE category = ANY($1)"
                : "DELETE FROM sync_projection WHERE category = ANY($1)");
            mark.Parameters.Add(new NpgsqlParameter { Value = missing });
            _ = await mark.ExecuteNonQueryAsync(Ct);
        }

        await using var after = await StartAsync(database);
        var first = await after.ExecuteAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);

        Assert.False(first.Committed);
        Assert.Equal(november, Texts(first));
        Assert.Equal(december, await BlockersAsync(after, Dec1));
        await AssertBlockersEqualTheScanAsync(after);
        Assert.Equal(written, Canon(await after.StreamsAsync(Ct)));

        // The rows go on working: the worker catches up, November's table is settled, and both months close.
        await DrainAsync(after);
        await OkAsync(after, SettleVariances(table, Nov1));
        await OkAsync(after, new ClosePeriod(Id(), Nov1));
        await OkAsync(after, new ClosePeriod(Id(), Dec1));
        Assert.Equal(Canon(await after.ReplayAsync(Ct)), Canon(await after.StreamsAsync(Ct)));
    }

    [Fact]
    public async Task F8_rebuilding_the_projections_changes_no_row_and_no_blocker()
    {
        // [SCENARIO] F8 on the history with an order in every state.
        var (memory, november, december, _) = EveryState();
        await using var pg = await StartAsync(await postgres.CreateDatabaseAsync());
        await RepeatAsync(pg, memory);
        var written = Canon(await pg.StreamsAsync(Ct));

        _ = await pg.RebuildProjectionsAsync(Ct);

        Assert.Equal(written, Canon(await pg.StreamsAsync(Ct)));
        Assert.Equal(written, Canon(await pg.ReplayAsync(Ct)));
        Assert.Equal(november, await BlockersAsync(pg, Nov1));
        Assert.Equal(december, await BlockersAsync(pg, Dec1));
    }
}
