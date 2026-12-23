using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory.Tests.A2;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;
using static NewDay.Modules.Inventory.Tests.B.PendingRetryKit;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// #924 and #927 beyond COST110 to COST121: failures that meet (a database that goes away after another failure, a company whose list
/// cannot be read), the notices of another costing, and the pass beside the events of the same worker, which share its memory of
/// the last batches.
/// </summary>
public sealed class PendingPassTests(ITestOutputHelper output)
{
    private static TenantId Tenant => TestContexts.Default.Tenant;

    [Fact]
    public async Task A_database_that_goes_away_after_another_failure_is_reported_together_with_it()
    {
        // MAIN fails on a bug. SHOP's read finds the database away: STORE is not tried, and neither failure is lost.
        var run = await CompanyAsync(before: [.. Locations.SelectMany(Stock)]);
        run.Missed([.. Locations.Select(l => Take(l, Nov(4)))]);
        var kernel = new TroubledKernel(run.Kernel, c => c.LocationCode == Main ? new InvalidOperationException("injected") : null);
        var reads = new AwayReads(run.Kernel, answers: 2);

        var thrown = await Record.ExceptionAsync(() => new CostingWorker(kernel, reads, Tenant).CostPendingAsync([Company], [], Ct));

        Assert.Equal(
            [(Main, typeof(InvalidOperationException)), (Shop, typeof(AwayError))],
            FailuresOf(thrown).Select(f => (f.LocationCode, f.InnerException!.GetType())));
        Assert.Equal((Main, 2), (Assert.Single(kernel.Asked).LocationCode, reads.CallsWhileAway));

        // The log of a server with many companies says whose stock it is.
        Assert.Equal($"Costing {F} at {Main} of company {Company.Value} failed: injected", FailuresOf(thrown)[0].Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_company_whose_list_cannot_be_read_does_not_keep_the_other_from_its_turn(bool brokenFirst)
    {
        var run = await CompanyAsync(before: Stock(Shop));
        run.Missed(Take(Shop, Nov(4)));
        var broken = new CompanyId(Guid.NewGuid());
        var worker = new CostingWorker(run.Kernel, new BrokenCompany(run.Kernel, broken), Tenant);

        var thrown = await Record.ExceptionAsync(() => worker.CostPendingAsync(brokenFirst ? [broken, Company] : [Company, broken], [], Ct));

        Assert.Equal("no list", Assert.IsType<InvalidOperationException>(thrown).Message);
        Assert.Equal([(Shop, Nov(4), 2.50m)], run.Adjustments());
    }

    [Theory]
    [InlineData(Main)]
    [InlineData(Shop)]
    public async Task Another_costings_notices_wake_the_other_stock_when_one_fails(string bad)
    {
        // COST112 for a production order's event, which names the stock it sent notices to as cost.applied does (part C).
        var run = await CompanyAsync(before: [.. Locations.SelectMany(Stock)]);
        run.Missed([.. Locations.Select(l => Take(l, Nov(4)))]);
        var kernel = new TroubledKernel(run.Kernel, c => c.LocationCode == bad ? new InvalidOperationException("injected") : null);
        var notices = new Notices([.. Locations.Select(l => new StockStreamRef(F, l))]);
        var recorded = new RecordedEvent(InventoryStreams.Cost(Company, "ORDER", "PLANT"), 1, 1, Guid.NewGuid(), "test.notices", notices, DateTimeOffset.UnixEpoch);

        var thrown = await Record.ExceptionAsync(() => new CostingWorker(kernel, run.Kernel, Tenant).HandleAsync(recorded, Ct));

        Assert.Equal(bad, Assert.Single(FailuresOf(thrown)).LocationCode);
        Assert.Equal(Locations.Where(l => l != bad).Select(l => (l, Nov(4), 2.50m)), run.Adjustments());
    }

    /// <summary>What the event of a production order's costing is to this worker.</summary>
    private sealed record Notices(IReadOnlyList<StockStreamRef> Dependants) : Event, ICostDependants;

    private static readonly Gen<int[][]> Steps = Gen.Int[0, 9999].Array[12].Array[1, 40];

    [Fact]
    public async Task Property_a_pass_beside_the_events_of_the_same_worker_changes_no_cost()
    {
        // [PROPERTY] Random documents (receipts, issues, transfers, moves, counts, reversals). One worker gets every event and runs
        // passes. At random the two meet: before or after a batch commits, and before the worker is told, a pass runs inside an
        // event's work, or the next events are handled inside a pass's. The costs are those of a new worker for every event.
        var (passInEvent, eventsInPass) = (0, 0);
        await Steps.SampleAsync(
            async steps =>
            {
                var run = CostingRun.Start();
                var one = new OneWorker(run);
                var posted = new List<Command>();
                for (var i = 0; i < steps.Length; i++)
                {
                    var s = steps[i];
                    switch (s[9] % 4)
                    {
                        case 0:
                            run.Gap.BeforeNext(one.MeetAsync);
                            break;
                        case 1:
                            run.Gap.AfterNext(one.MeetAsync);
                            break;
                    }

                    posted.Add(InventoryA2PropertyTests.ToCommand(s, i));
                    run.Execute(posted[^1]);
                    await (s[10] % 3 == 0 ? one.PassAsync() : one.DeliverAsync(s[11] % 5));
                }

                await one.DeliverAsync(int.MaxValue);
                run.SkipBacklog();
                run.AssertNothingPending();
                Assert.Equal(await CostingRun.ReferenceAsync([.. posted]), run.Costs());
                passInEvent += one.PassesInEvents;
                eventsInPass += one.EventsInPasses;
            },
            iter: 40,
            threads: 1);

        output.WriteLine($"{passInEvent} passes ran inside an event's work, {eventsInPass} events inside a pass's.");
        Assert.True(passInEvent >= 20 && eventsInPass >= 20, $"The two met too seldom: {passInEvent} and {eventsInPass} times.");
    }

    /// <summary>One worker that gets the run's events in log order and runs passes, as a server's does: at most one of each at a time.</summary>
    private sealed class OneWorker(CostingRun run)
    {
        private readonly CostingWorker _worker = run.NewWorker();
        private int _delivered = run.Kernel.Log.Count;
        private bool _handling;
        private bool _passing;

        public int PassesInEvents { get; private set; }

        public int EventsInPasses { get; private set; }

        public async Task DeliverAsync(int events)
        {
            _handling = true;
            for (; events > 0 && _delivered < run.Kernel.Log.Count; events--)
            {
                await _worker.HandleAsync(run.Kernel.Log[_delivered], Ct);
                _delivered++;
                EventsInPasses += _passing ? 1 : 0;
            }

            _handling = false;
        }

        public async Task PassAsync()
        {
            PassesInEvents += _handling ? 1 : 0;
            _passing = true;
            await _worker.CostPendingAsync([Company], [], Ct);
            _passing = false;
        }

        /// <summary>In the middle of a batch: the other of the two acts, unless both already do.</summary>
        public Task MeetAsync(CommandPlan plan) => _handling && _passing ? Task.CompletedTask : _handling ? PassAsync() : DeliverAsync(4);
    }

    /// <summary>Committed reads that fail for one company.</summary>
    private sealed class BrokenCompany(ICommittedReads inner, CompanyId broken) : ICommittedReads
    {
        public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) =>
            context.Company == broken ? throw new InvalidOperationException("no list") : inner.ReadCommittedAsync(context, read, cancellationToken);
    }
}
