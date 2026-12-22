using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.PendingRetryKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md, "Pending items are tried again" (#924, #927), in memory: the pass over the listed items, and an item
/// whose costing fails ahead of healthy ones, in the pass, on a period event and among an event's dependants.
/// </summary>
public sealed class PendingRetryTests
{
    private static readonly Command[] AllTaken = [.. Locations.SelectMany(l => (Command[])[.. Stock(l), Take(l, Nov(4))])];

    private static InvalidOperationException Bug() => new("injected");

    private static CostingWorker Worker(CostingRun run, IKernel kernel) => new(kernel, run.Reads, TestContexts.Default.Tenant);

    private static SoftClosePeriod SoftClose(params string[] allowed) => new(Id(), Nov(1), allowed);

    private static RecordedEvent Last(CostingRun run) => run.Kernel.Log[^1];

    [Fact]
    public async Task COST110_the_pass_costs_every_pending_item_that_no_event_comes_for()
    {
        // [SCENARIO] COST110. Three dates each, so three batches each; the pass goes on until an item has nothing left.
        var run = await CompanyAsync();
        run.Missed(AllTaken);

        var attempts = await run.PassAsync();

        Assert.Equal(9, attempts.Count);
        Assert.All(attempts, a => Assert.Equal(CostBatchOutcome.Committed, a.Outcome));
        Assert.All(attempts, a => Assert.Equal(CostingWorker.BatchCommandId(TestContexts.Default.Tenant, Company, a.ItemNo, a.LocationCode, a.FromVersion, a.ToVersion), a.CommandId));
        Assert.Equal([(Main, Nov(4), 2.50m), (Shop, Nov(4), 2.50m), (Store, Nov(4), 2.50m)], run.Adjustments());
        run.SkipBacklog();
        run.AssertNothingPending();
        ReplayAssert.RebuildsIdenticalState(run.Kernel);

        // A second pass, and every event after all: nothing more.
        var (log, costs) = (run.Kernel.Log.Count, run.Costs());
        Assert.Empty(await run.PassAsync());
        foreach (var recorded in run.Kernel.Log.ToArray())
        {
            await run.HandAsync(recorded);
        }

        Assert.Equal((log, costs), (run.Kernel.Log.Count, run.Costs()));
    }

    [Fact]
    public async Task COST110_an_archived_companys_pending_item_is_costed_too()
    {
        // [SCENARIO] COST110 with company-archive.md CA46: a movement committed before the archive is costed after it.
        var run = await CompanyAsync(before: Stock(Shop));
        run.Missed(Take(Shop, Nov(4)), new ArchiveCompany(Id()));

        await run.PassAsync();

        Assert.Equal([(Shop, Nov(4), 2.50m)], run.Adjustments());
    }

    [Theory]
    [InlineData("opened", Main)]
    [InlineData("opened", Store)]
    [InlineData("soft-closed", Main)]
    [InlineData("soft-closed", Store)]
    [InlineData("reopened", Main)]
    [InlineData("reopened", Store)]
    public async Task COST111_a_period_event_costs_the_other_items_when_one_fails(string change, string bad)
    {
        // [SCENARIO] COST111. The failing location is the first or the last of the three, so in one of the two cases it comes ahead
        // of the healthy ones whatever the order of the loop.
        var run = await CompanyAsync(december: false, [.. Locations.SelectMany(Stock)]);
        run.Missed([.. Locations.Select(l => Take(l, Nov(30)))]);
        if (change != "soft-closed")
        {
            run.Missed(SoftClose("revaluation.post"));
        }

        run.Commit(change switch
        {
            "opened" => new OpenPeriod(Id(), December(1), December(31)),
            "soft-closed" => SoftClose("cost.adjust"),
            _ => new ReopenPeriod(Id(), Nov(1)),
        });
        var cause = Bug();
        var worker = Worker(run, new TroubledKernel(run.Kernel, c => c.LocationCode == bad ? cause : null));

        var thrown = await Record.ExceptionAsync(() => worker.HandleAsync(Last(run), Ct));

        var date = change == "opened" ? December(1) : Nov(30);
        Assert.Equal(Locations.Where(l => l != bad).Select(l => (l, date, 2.50m)), run.Adjustments());
        var failure = Assert.Single(FailuresOf(thrown));
        Assert.Equal((F, bad), (failure.ItemNo, failure.LocationCode));
        Assert.Same(cause, failure.InnerException);
        Assert.Equal(2L, run.PositionAt(bad));
    }

    [Fact]
    public async Task COST111_every_failure_is_reported_and_the_caller_has_what_was_sent()
    {
        // [SCENARIO] COST111 with two that fail, on both sides of the healthy one.
        var run = await CompanyAsync(december: false, [.. Locations.SelectMany(Stock)]);
        run.Missed([.. Locations.Select(l => Take(l, Nov(30)))]);
        run.Commit(SoftClose("cost.adjust"));
        var worker = Worker(run, new TroubledKernel(run.Kernel, c => c.LocationCode != Shop ? Bug() : null));
        var attempts = new List<CostBatchAttempt>();

        var thrown = await Record.ExceptionAsync(() => worker.HandleAsync(Last(run), attempts, Ct));

        Assert.Equal([Main, Store], FailuresOf(thrown).Select(f => f.LocationCode));
        var sent = Assert.Single(attempts);
        Assert.Equal((Shop, 3L, CostBatchOutcome.Committed), (sent.LocationCode, sent.FromVersion, sent.Outcome));
    }

    [Theory]
    [InlineData(Main)]
    [InlineData(Shop)]
    [InlineData(Store)]
    public async Task COST112_an_items_batch_wakes_its_other_dependants_when_one_fails(string bad)
    {
        // [SCENARIO] COST112. A person costs MAIN's transfers of 4 Nov, 5 to SHOP and 5 to STORE. The event wakes both. One of them
        // fails, or MAIN itself does, whose own next movement comes first.
        var run = await CompanyAsync(before: Stock(Main));
        run.Missed(TransferF(Nov(4), 5m), A2.InventoryA2TestData.Transfer(Nov(4), Main, Store, A2.InventoryA2TestData.TLine(F, 5m, fromBin: A01)), Issue(Nov(5), Main, ILine(F, 1m, A01)));
        run.Commit(Adjust(F, Main));
        Assert.Equal([Shop, Store], Assert.IsType<CostApplied>(Last(run).Event).Dependants.Select(d => d.LocationCode).Order(StringComparer.Ordinal));
        var worker = Worker(run, new TroubledKernel(run.Kernel, c => c.LocationCode == bad ? Bug() : null));

        var thrown = await Record.ExceptionAsync(() => worker.HandleAsync(Last(run), Ct));

        Assert.Equal(
            [(Main, bad == Main ? 4L : 5L), (Shop, bad == Shop ? 0L : 1L), (Store, bad == Store ? 0L : 1L)],
            Locations.Select(l => (l, run.PositionAt(l))));
        Assert.Equal(bad, Assert.Single(FailuresOf(thrown)).LocationCode);
    }

    [Fact]
    public async Task COST113_the_pass_goes_on_past_items_that_fail_reports_them_together_and_tries_them_again()
    {
        // [SCENARIO] COST113
        var run = await CompanyAsync();
        run.Missed(AllTaken);
        var trouble = true;
        var kernel = new TroubledKernel(run.Kernel, c => trouble && c.LocationCode != Shop ? Bug() : null);
        var worker = Worker(run, kernel);
        var attempts = new List<CostBatchAttempt>();

        var thrown = await Record.ExceptionAsync(() => worker.CostPendingAsync([Company], attempts, Ct));

        Assert.Equal([Main, Store], FailuresOf(thrown).Select(f => f.LocationCode));
        Assert.Equal([(Shop, 1L), (Shop, 2L), (Shop, 3L)], attempts.Select(a => (a.LocationCode, a.FromVersion)));
        Assert.Equal([(Shop, Nov(4), 2.50m)], run.Adjustments());

        // The same worker's next pass: only the two, once each, and it says so again.
        kernel.Asked.Clear();
        attempts.Clear();
        thrown = await Record.ExceptionAsync(() => worker.CostPendingAsync([Company], attempts, Ct));
        Assert.Equal([Main, Store], FailuresOf(thrown).Select(f => f.LocationCode));
        Assert.Equal([Main, Store], kernel.Asked.Select(c => c.LocationCode).Order(StringComparer.Ordinal));
        Assert.Empty(attempts);

        trouble = false;
        await worker.CostPendingAsync([Company], attempts, Ct);
        Assert.Equal([(Main, Nov(4), 2.50m), (Shop, Nov(4), 2.50m), (Store, Nov(4), 2.50m)], run.Adjustments());
        run.SkipBacklog();
        run.AssertNothingPending();
    }

    [Fact]
    public async Task COST113_a_company_whose_item_fails_does_not_keep_the_next_company_from_its_turn()
    {
        // [SCENARIO] COST113 with two companies, asked for in both orders.
        var run = await CompanyAsync(before: Stock(Shop));
        run.Missed(Take(Shop, Nov(4)));
        var other = new CompanyId(Guid.NewGuid());
        var context = TestContexts.Default with { Company = other };
        Command[] books =
        [
            new CreateCompany(Id(), other.Value, "Other OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)), ApplyPack(),
            FifoItem(F, "Filter", "PCS"), ShopLocation(), .. Stock(Shop),
        ];
        foreach (var command in books)
        {
            Run(run.Kernel, command, context);
        }

        run.SkipBacklog();
        var calls = new List<CompanyId>();
        foreach (var order in new CompanyId[][] { [Company, other], [other, Company] })
        {
            Run(run.Kernel, Issue(Nov(4), Shop, ILine(F, 1m)), context);
            run.SkipBacklog();
            var kernel = new CompanyTrouble(run.Kernel, Company);
            var attempts = new List<CostBatchAttempt>();

            var thrown = await Record.ExceptionAsync(() => Worker(run, kernel).CostPendingAsync(order, attempts, Ct));

            Assert.Equal((F, Shop), (Assert.Single(FailuresOf(thrown)).ItemNo, Assert.Single(FailuresOf(thrown)).LocationCode));
            Assert.All(attempts, a => Assert.Equal((other, CostBatchOutcome.Committed), (a.Company, a.Outcome)));
            calls.AddRange(attempts.Select(a => a.Company).Distinct());
        }

        Assert.Equal([other, other], calls);
        Assert.Equal(4L, run.Kernel.State<CostState>(InventoryStreams.Cost(other, F, Shop))!.Position);
    }

    [Fact]
    public async Task COST114_items_that_wait_cost_one_look_each_and_are_no_failure()
    {
        // [SCENARIO] COST114: no period takes MAIN's cost, and SHOP's comes from MAIN. SHOP waits for a source, MAIN for a period.
        var run = await CompanyAsync(december: false, Stock(Main));
        run.Commit(TransferF(Nov(30)));
        run.Commit(SoftClose("revaluation.post"));
        await run.DrainAsync();
        Assert.Equal((2L, 0L), (run.PositionAt(Main), run.PositionAt(Shop)));
        var kernel = new TroubledKernel(run.Kernel);
        var worker = Worker(run, kernel);
        var log = run.Kernel.Log.Count;

        for (var pass = 0; pass < 3; pass++)
        {
            var reads = run.Reads.Calls;
            kernel.Asked.Clear();
            var attempts = new List<CostBatchAttempt>();
            await worker.CostPendingAsync([Company], attempts, Ct);

            Assert.True(run.Reads.Calls - reads <= 3, $"{run.Reads.Calls - reads} reads: one for the list and one for each item are enough.");
            Assert.All(kernel.Asked.GroupBy(c => c.LocationCode), g => Assert.Single(g));
            Assert.All(attempts, a => Assert.Equal(a.LocationCode == Main ? CostBatchOutcome.PeriodNotOpen : CostBatchOutcome.SourcePending, a.Outcome));
            Assert.Equal(log, run.Kernel.Log.Count);
        }

        // December opens and the event is lost. The pass costs MAIN; SHOP follows, in the pass or by MAIN's own event.
        run.Missed(new OpenPeriod(Id(), December(1), December(31)));
        await worker.CostPendingAsync([Company], [], Ct);
        await run.DrainAsync();
        run.AssertNothingPending();
        Assert.Equal([(Main, December(1), 2.50m), (Shop, December(1), -2.50m)], run.Adjustments());
    }

    [Fact]
    public async Task COST115_an_empty_list_costs_one_read_and_many_items_one_read_each()
    {
        // [SCENARIO] COST115: 150 items with one receipt each. Every fiftieth fails.
        var run = await CompanyAsync(before: Stock(Shop));
        var reads = run.Reads.Calls;
        var idle = new TroubledKernel(run.Kernel);
        await Worker(run, idle).CostPendingAsync([Company], [], Ct);
        Assert.Equal((1, 0), (run.Reads.Calls - reads, idle.Asked.Count));

        static string No(int i) => string.Create(CultureInfo.InvariantCulture, $"PART-{i:000}");
        run.Missed([.. Enumerable.Range(0, 150).Select(i => FifoItem(No(i), "Part", "PCS")), Receipt(Nov(5), Store, [.. Enumerable.Range(0, 150).Select(i => RLine(No(i), 1m, 1.00m))])]);
        reads = run.Reads.Calls;
        var kernel = new TroubledKernel(run.Kernel, c => c.ItemNo.EndsWith("00", StringComparison.Ordinal) || c.ItemNo.EndsWith("50", StringComparison.Ordinal) ? Bug() : null);
        var attempts = new List<CostBatchAttempt>();

        var thrown = await Record.ExceptionAsync(() => Worker(run, kernel).CostPendingAsync([Company], attempts, Ct));

        Assert.Equal(["PART-000", "PART-050", "PART-100"], FailuresOf(thrown).Select(f => f.ItemNo).Order(StringComparer.Ordinal));
        Assert.Equal(147, attempts.Where(a => a.Outcome == CostBatchOutcome.Committed).Select(a => a.ItemNo).Distinct().Count());
        Assert.Equal((150, 147), (kernel.Asked.Count, attempts.Count));
        Assert.True(run.Reads.Calls - reads <= 151, $"{run.Reads.Calls - reads} reads for 150 items.");
    }

    [Fact]
    public async Task COST116_a_database_that_is_away_ends_the_pass_and_a_command_that_timed_out_does_not()
    {
        // [SCENARIO] COST116. The database's client calls both transient. Away: after the read that failed at most one more asks
        // whether it answers. A timeout: the database answers, so it is that item's own failure.
        var run = await CompanyAsync();
        run.Missed(AllTaken);
        var away = new AwayReads(run.Kernel, answers: 1);

        var thrown = await Record.ExceptionAsync(() => new CostingWorker(run.Kernel, away, TestContexts.Default.Tenant).CostPendingAsync([Company], [], Ct));

        Assert.NotNull(thrown);
        Assert.IsType<AwayError>(thrown is CostingFailedException one ? one.InnerException : thrown);
        Assert.InRange(away.CallsWhileAway, 1, 2);
        Assert.Empty(run.Adjustments());

        var late = new AwayError();
        thrown = await Record.ExceptionAsync(() => Worker(run, new TroubledKernel(run.Kernel, c => c.LocationCode == Main ? late : null)).CostPendingAsync([Company], [], Ct));
        Assert.Same(late, Assert.Single(FailuresOf(thrown)).InnerException);
        Assert.Equal([(Shop, Nov(4), 2.50m), (Store, Nov(4), 2.50m)], run.Adjustments());
    }

    [Fact]
    public async Task COST116_a_server_that_stops_ends_the_pass_at_once()
    {
        // [SCENARIO] COST116: a cancelled call is no item's failure.
        var run = await CompanyAsync();
        run.Missed(AllTaken);
        using var stop = new CancellationTokenSource();
        var kernel = new TroubledKernel(run.Kernel, _ =>
        {
            stop.Cancel();
            return new OperationCanceledException(stop.Token);
        });

        var thrown = await Record.ExceptionAsync(() => Worker(run, kernel).CostPendingAsync([Company], [], stop.Token));

        Assert.IsType<OperationCanceledException>(thrown is CostingFailedException one ? one.InnerException : thrown, exactMatch: false);
        Assert.Single(kernel.Asked);
    }

    /// <summary>The kernel, but every <c>cost.adjust</c> of one company throws.</summary>
    private sealed class CompanyTrouble(IKernel inner, CompanyId bad) : IKernel
    {
        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) => inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            context.Company == bad ? Task.FromException<ExecutionResult>(Bug()) : inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
