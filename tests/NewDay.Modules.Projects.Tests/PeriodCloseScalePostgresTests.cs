using System.Diagnostics;
using System.Globalization;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.PeriodCloseCandidates;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// A PostgreSQL 17 server of its own with the image's default settings (<c>max_connections</c> 100,
/// <c>max_locks_per_transaction</c> 64), so the shared lock table is the size a default production server has. The
/// process's shared test server runs with 1,000 connections, which makes its lock table ten times larger and would hide
/// SQLSTATE 53200 (out of shared memory: the lock table is full).
/// </summary>
public sealed class DefaultSettingsPostgres : PostgresFixture, IAsyncLifetime
{
    /// <inheritdoc />
    protected override bool OwnServer => true;
}

/// <summary>
/// docs/specs/slice-4/period-close.md §9 (#318), the scale guard on PostgreSQL: <c>period.close</c> with every shipped
/// module (<see cref="global::NewDay.Server.Distribution.Modules"/>) on a server with default settings. The close's
/// advisory locks at commit (counted in the <c>BeforeCommit</c> hook) grow with the projects and items that can still
/// block, never with history (PC89, with November's own settlements counted apart as erratum item 4 says; PC94) and by
/// at most the per-candidate costs of decision 19 and #301 (PC90); a close
/// over the footprint limit is refused before any lock (PC91); and the issue's reproduction commits within an absolute
/// bound (PC95, performance run). The read-set sizes, lock counts and timings are written to the test output.
/// <para>
/// Sizes: the correctness sizes are the spec's; each is the smallest that still separates "grows with history" from the
/// slack: B's history (650 projects, 250 settled invoices) is ten times the 64-lock slack, L2 − L1 (40 active, 40 open)
/// costs 200 locks by design against a bound of 264, and L3's 60 entries and 20 invoices after E are far below anything
/// that would hide a per-project or per-entry regression.
/// </para>
/// </summary>
public sealed class PeriodCloseScalePostgresTests(DefaultSettingsPostgres postgres, ITestOutputHelper output) : IClassFixture<DefaultSettingsPostgres>
{
    /// <summary>The slack of every bound: one <c>max_locks_per_transaction</c> (default 64).</summary>
    public const int LockSlack = 64;

    private static readonly DateTimeOffset Now = new(2026, 12, 10, 8, 0, 0, TimeSpan.Zero);

    private const string Usd = "USD";

    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    /// <summary>What a company holds (§9's givens).</summary>
    /// <param name="Active">Time-and-materials projects with time approved in November and WIP posted as of 30 Nov.</param>
    /// <param name="Open">USD invoices posted 5 Nov at 0.92, open.</param>
    /// <param name="Idle">History: projects without any entry.</param>
    /// <param name="InvoicedOctober">History: time-and-materials projects with time in October invoiced in full in October, no WIP posted.</param>
    /// <param name="InvoicedNov15">History: time-and-materials projects with time in early November invoiced in full on 15 Nov, no WIP posted.</param>
    /// <param name="FixedInvoiced">History: fixed-price projects with a plan line dated in October, invoiced in full in October.</param>
    /// <param name="PaidOctober">History: USD invoices posted 5 Oct and paid in full on 20 Oct.</param>
    /// <param name="PaidNov20">History: USD invoices posted 5 Nov and paid in full on 20 Nov.</param>
    /// <param name="EntriesPerActive">Time entries per active project (PC94: 3).</param>
    /// <param name="ActiveInvoicedDec3">PC94's L3: each active project's November time invoiced on 3 Dec after its WIP was posted.</param>
    public sealed record Shape(
        int Active,
        int Open,
        int Idle = 0,
        int InvoicedOctober = 0,
        int InvoicedNov15 = 0,
        int FixedInvoiced = 0,
        int PaidOctober = 0,
        int PaidNov20 = 0,
        int EntriesPerActive = 1,
        bool ActiveInvoicedDec3 = false);

    private static Shape Small(bool performance) => performance ? new Shape(Active: 100, Open: 20) : new Shape(Active: 20, Open: 10);

    private static Shape Big(bool performance) => performance
        ? Small(true) with { Idle = 1_000, InvoicedOctober = 900, InvoicedNov15 = 100, FixedInvoiced = 900, PaidOctober = 2_000, PaidNov20 = 200 }
        : Small(false) with { Idle = 100, InvoicedOctober = 100, InvoicedNov15 = 50, FixedInvoiced = 100, PaidOctober = 200, PaidNov20 = 50 };

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>What one close did: the preview, the execution (or what it threw), the locks and the times.</summary>
    private sealed record CloseRun(
        string Name,
        ExecutionResult Preview,
        ExecutionResult? Executed,
        Exception? Thrown,
        int ReadSet,
        string ReadsByCategory,
        long? LocksAtCommit,
        long PeakLocks,
        long PreviewMs,
        long ExecuteMs,
        IReadOnlyList<int> Attempts)
    {
        public string Line() => string.Create(
            CultureInfo.InvariantCulture,
            $"{Name}: preview {PreviewMs} ms ({Outcome(Preview)}), execute {ExecuteMs} ms ({(Thrown is null ? Outcome(Executed!) : Describe(Thrown))}), read set {ReadSet} [{ReadsByCategory}], advisory locks at commit {(LocksAtCommit is { } l ? l.ToString(CultureInfo.InvariantCulture) : "never reached")}, peak advisory locks seen {PeakLocks}, attempts [{string.Join(",", Attempts)}]");
    }

    /// <summary>One database on the default-settings server, a kernel over it with every shipped module, and the hooks that count the close's locks.</summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly HashSet<Guid> _closeIds = [];
        private readonly Dictionary<Guid, List<int>> _attempts = [];
        private readonly Dictionary<Guid, long> _locksAtCommit = [];

        private Harness(string database) => Database = database;

        public string Database { get; }

        public PostgresKernel Kernel { get; private set; } = null!;

        /// <summary>Every plan id a hook of this harness saw (PC91: the close's must never be among them).</summary>
        public HashSet<Guid> HookedPlans { get; } = [];

        public static async Task<Harness> StartAsync(PostgresFixture postgres, int? maxPlanFootprint = null)
        {
            var harness = new Harness(await postgres.CreateDatabaseAsync());
            harness.Kernel = await harness.KernelAsync(maxPlanFootprint);
            return harness;
        }

        /// <summary>Another kernel (app server) over the same database, with the same hooks and, when given, its own limit.</summary>
        public async Task<PostgresKernel> KernelAsync(int? maxPlanFootprint)
        {
            var hooks = new KernelTestHooks
            {
                BetweenPhases = (plan, attempt, _) =>
                {
                    lock (_attempts)
                    {
                        HookedPlans.Add(plan.PlanId);
                        if (_closeIds.Contains(plan.PlanId))
                        {
                            _attempts[plan.PlanId].Add(attempt);
                        }
                    }

                    return Task.CompletedTask;
                },
                BeforeCommit = async (plan, _, ct) =>
                {
                    lock (_attempts)
                    {
                        HookedPlans.Add(plan.PlanId);
                    }

                    if (_closeIds.Contains(plan.PlanId))
                    {
                        // Every lock of the plan is held here: after the writes, before COMMIT. Nothing else runs.
                        await using var connection = new NpgsqlConnection(Database);
                        await connection.OpenAsync(ct);
                        _locksAtCommit[plan.PlanId] = await AdvisoryLocksAsync(connection, ct);
                    }
                },
            };

            // Plans of the set-up hold up to 100 commands and their follow-ups.
            var options = new PostgresKernelOptions
            {
                Time = new FixedClock(Now),
                Hooks = hooks,
                MaxSteps = 5_000,
                MaxPlanFootprint = maxPlanFootprint ?? CommandPlan.DefaultMaxPlanFootprint,
            };

            return await PostgresKernel.CreateAsync(Database, global::NewDay.Server.Distribution.Modules(), options, Ct);
        }

        /// <summary>Simulates, then executes <c>period.close</c> November for the company on <paramref name="kernel"/>, sampling pg_locks meanwhile.</summary>
        public async Task<CloseRun> CloseAsync(CommandContext context, string name, PostgresKernel? kernel = null)
        {
            kernel ??= Kernel;
            var close = new ClosePeriod(Id(), Nov1);
            lock (_attempts)
            {
                _closeIds.Add(close.CommandId);
                _attempts[close.CommandId] = [];
            }

            var watch = Stopwatch.StartNew();
            var preview = await kernel.SimulateAsync(context, CommandPlan.Of(close with { CommandId = Id() }), Ct);
            var previewMs = watch.ElapsedMilliseconds;
            var distinct = preview.Steps.SelectMany(s => s.Reads).Select(r => r.Stream).Distinct().ToArray();
            var byCategory = string.Join(", ", distinct
                .GroupBy(s => s.Category, StringComparer.Ordinal)
                .OrderByDescending(g => g.Count())
                .ThenBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key} {g.Count()}")));

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var sampler = SamplePeakLocksAsync(Database, stop.Token);
            ExecutionResult? executed = null;
            Exception? thrown = null;
            watch.Restart();
            try
            {
                executed = await kernel.ExecuteAsync(context, CommandPlan.Of(close), Ct);
            }
#pragma warning disable CA1031 // What the close throws is the finding; the test reports and asserts on it.
            catch (Exception e)
#pragma warning restore CA1031
            {
                thrown = e;
            }

            var executeMs = watch.ElapsedMilliseconds;
            await stop.CancelAsync();
            var peak = await sampler;
            return new CloseRun(
                name,
                preview,
                executed,
                thrown,
                distinct.Length,
                byCategory,
                _locksAtCommit.TryGetValue(close.CommandId, out var l) ? l : null,
                peak,
                previewMs,
                executeMs,
                _attempts[close.CommandId]);
        }

        public async ValueTask DisposeAsync() => await Kernel.DisposeAsync();
    }

    // ---- PC89 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC89_history_adds_no_more_than_the_slack_to_the_close()
    {
        // [SCENARIO] PC89 (correctness size): S 20 active, 10 open; B the same plus 100 idle, 100 invoiced in October,
        // 50 invoiced 15 Nov, 100 invoiced fixed-price projects, 200 USD invoices paid in October and 50 paid 20 Nov.
        await AssertHistoryAddsNoLocksAsync(performance: false);
    }

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task PC89_performance_history_of_3000_projects_adds_no_more_than_the_slack_to_the_close()
    {
        // [SCENARIO] PC89 (performance run): S 100 active, 20 open; B the same plus 1,000 idle, 900 invoiced in October,
        // 100 invoiced 15 Nov, 900 invoiced fixed-price projects, 2,000 USD invoices paid in October and 200 paid 20 Nov.
        await AssertHistoryAddsNoLocksAsync(performance: true);
    }

    /// <summary>
    /// Erratum item 4 (#318): the foreign-currency items that are not open now, were posted on or before E and have an event
    /// dated from month(E) on, which #301 reads once each as it reads each open item. Taken from the givens, not measured:
    /// of §9's history these are the USD invoices posted 5 Nov and paid 20 Nov (the October ones have no event from
    /// November on).
    /// </summary>
    private static int SettledFromMonthOfE(Shape shape) => shape.PaidNov20;

    private async Task AssertHistoryAddsNoLocksAsync(bool performance)
    {
        await using var harness = await Harness.StartAsync(postgres);
        await LogServerSettingsAsync(harness.Database);
        var small = NewContext();
        var big = NewContext();
        await GivenAsync(harness.Kernel, small, Small(performance), "small");
        await GivenAsync(harness.Kernel, big, Big(performance), "big");

        var smallRun = Report(await harness.CloseAsync(small, "S"));
        var bigRun = Report(await harness.CloseAsync(big, "B"));

        var smallClosed = AssertCommitted(smallRun);
        var bigClosed = AssertCommitted(bigRun);
        Assert.Equal(Json(smallClosed.Warnings), Json(bigClosed.Warnings));
        var (smallLocks, bigLocks) = (smallRun.LocksAtCommit!.Value, bigRun.LocksAtCommit!.Value);

        // Erratum item 4: B ≤ S + a + 64, a counting November's own settlements apart from history (B 50, or 200 in the
        // performance run; S 0).
        var a = SettledFromMonthOfE(Big(performance)) - SettledFromMonthOfE(Small(performance));
        Assert.Equal(performance ? 200 : 50, a);
        Assert.True(
            bigLocks <= smallLocks + a + LockSlack,
            Inv($"B's close held {bigLocks} advisory locks at commit, S's {smallLocks}: November's {a} settled items may add {a} and the rest of its history at most {LockSlack}. {bigRun.Line()}"));
    }

    // ---- PC90 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC90_the_close_grows_by_at_most_four_locks_per_active_project_and_one_per_open_item()
    {
        // [SCENARIO] PC90: L1 20 active, 10 open; L2 60 active, 50 open; no history. locks(L2) − locks(L1) ≤ 4 × 40 + 1 × 40
        // + 64. Today's close already pays these costs; the bound catches a candidate or an item that costs more.
        await using var harness = await Harness.StartAsync(postgres);
        var l1 = NewContext();
        var l2 = NewContext();
        await GivenAsync(harness.Kernel, l1, new Shape(Active: 20, Open: 10), "L1");
        await GivenAsync(harness.Kernel, l2, new Shape(Active: 60, Open: 50), "L2");

        var run1 = Report(await harness.CloseAsync(l1, "L1"));
        var run2 = Report(await harness.CloseAsync(l2, "L2"));

        _ = AssertCommitted(run1);
        _ = AssertCommitted(run2);
        const int bound = (4 * 40) + (1 * 40) + LockSlack;
        var growth = run2.LocksAtCommit!.Value - run1.LocksAtCommit!.Value;
        Assert.True(growth <= bound, Inv($"locks(L2) − locks(L1) = {growth}, more than {bound}. {run1.Line()} {run2.Line()}"));
    }

    // ---- PC91 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC91_a_close_over_the_footprint_limit_is_refused_before_any_lock_and_November_stays_open()
    {
        // [SCENARIO] PC91 (PostgreSQL): B of PC89, the kernel's limit 100. Simulate and execute give kernel.plan-too-large
        // (limit 100, command period.close); nothing is thrown; the close's BetweenPhases and BeforeCommit hooks never run
        // and no advisory lock is held for it while the call runs; November is still open.
        await using var harness = await Harness.StartAsync(postgres);
        var big = NewContext();
        await GivenAsync(harness.Kernel, big, Big(performance: false), "B");
        await using var limited = await harness.KernelAsync(maxPlanFootprint: 100);

        var run = Report(await harness.CloseAsync(big, "B, limit 100", limited));

        Assert.True(run.Thrown is null, $"Nothing is thrown, but got {Describe(run.Thrown)}");
        AssertTooLarge(run.Preview, 100);
        AssertTooLarge(run.Executed!, 100);
        Assert.Empty(run.Attempts);
        Assert.Null(run.LocksAtCommit);
        Assert.Equal(0L, run.PeakLocks);

        // November is still open: the kernel without the limit closes it.
        var closed = await harness.Kernel.ExecuteAsync(big, CommandPlan.Of(new ClosePeriod(Id(), Nov1)), Ct);
        Assert.True(closed.Committed && closed.Succeeded, $"November is still open and closes without the limit: {Json(closed.Errors)}");
    }

    [Fact]
    public void PC91_in_memory_a_close_over_the_footprint_limit_gives_the_same_refusal()
    {
        // [SCENARIO] PC91 (in memory): 40 active projects (four names each at least: over 100 on their own), limit 100.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules())) { MaxPlanFootprint = 100 };
        Given(kernel, TestContexts.Default, [.. Resources(), .. WipSetup()]);
        foreach (var code in Enumerable.Range(1, 40).Select(i => Inv($"ACT-{i:D4}")))
        {
            Given(kernel, TestContexts.Default, [Tm(code), .. ApprovedTime(code, Nov3, 0.25m), Wip(Nov30, project: code)]);
        }

        var before = (kernel.Log.Count, Json(kernel.Streams().Select(s => new { s.Key, s.Value.Version })));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(new ClosePeriod(Id(), Nov1)));

        AssertTooLarge(simulated, 100);
        AssertTooLarge(executed, 100);
        Assert.Equal(before, (kernel.Log.Count, Json(kernel.Streams().Select(s => new { s.Key, s.Value.Version }))));
    }

    // ---- PC94 ----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC94_entries_invoiced_after_the_period_end_cost_one_lock_each_and_one_per_invoice()
    {
        // [SCENARIO] PC94: L1 of PC90 with 3 time entries per active project (60 entries); L3 the same, but each project's
        // November time invoiced on 3 Dec after its WIP was posted as of 30 Nov (20 invoices, k = 60). Both commit (L3's
        // WIP as of 30 Nov equals its posted WIP); locks(L3) − locks(L1) ≤ k + 20 + 64.
        await using var harness = await Harness.StartAsync(postgres);
        var l1 = NewContext();
        var l3 = NewContext();
        await GivenAsync(harness.Kernel, l1, new Shape(Active: 20, Open: 10, EntriesPerActive: 3), "L1");
        await GivenAsync(harness.Kernel, l3, new Shape(Active: 20, Open: 10, EntriesPerActive: 3, ActiveInvoicedDec3: true), "L3");

        var run1 = Report(await harness.CloseAsync(l1, "L1"));
        var run3 = Report(await harness.CloseAsync(l3, "L3"));

        _ = AssertCommitted(run1);
        _ = AssertCommitted(run3);
        const int k = 60;
        const int bound = k + 20 + LockSlack;
        var growth = run3.LocksAtCommit!.Value - run1.LocksAtCommit!.Value;
        Assert.True(growth <= bound, Inv($"locks(L3) − locks(L1) = {growth}, more than {bound}. {run1.Line()} {run3.Line()}"));
    }

    // ---- PC95 ----------------------------------------------------------------------------------------------------------

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task PC95_the_issue_reproduction_commits_within_the_absolute_bound()
    {
        // [SCENARIO] PC95: one company with 100 active projects, 2,900 idle projects and 2,000 open USD invoices. Commits,
        // the preview equals the execution, nothing is thrown, locks at commit ≤ fixed + 4 × 100 + 1 × 2,000 + 64, where
        // fixed is the locks at commit of a company with the same set-up and no projects or invoices, in the same run.
        // Erratum item 4 adds one lock per item not open now with an event from month(E) on: none in this reproduction.
        await using var harness = await Harness.StartAsync(postgres);
        await LogServerSettingsAsync(harness.Database);
        var empty = NewContext();
        var issue = NewContext();
        var shape = new Shape(Active: 100, Open: 2_000, Idle: 2_900);
        await GivenAsync(harness.Kernel, empty, new Shape(Active: 0, Open: 0), "fixed");
        await GivenAsync(harness.Kernel, issue, shape, "issue");

        var fixedRun = Report(await harness.CloseAsync(empty, "fixed"));
        var run = Report(await harness.CloseAsync(issue, "issue"));

        _ = AssertCommitted(fixedRun);
        _ = AssertCommitted(run);
        Assert.Equal(0, SettledFromMonthOfE(shape));
        var bound = fixedRun.LocksAtCommit!.Value + (4 * 100) + (1 * 2_000) + SettledFromMonthOfE(shape) + LockSlack;
        Assert.True(run.LocksAtCommit!.Value <= bound, Inv($"The close held {run.LocksAtCommit} advisory locks at commit, more than {bound}. {run.Line()}"));
    }

    // ---- assertions ----------------------------------------------------------------------------------------------------

    private CloseRun Report(CloseRun run)
    {
        output.WriteLine(run.Line());
        return run;
    }

    /// <summary>Nothing thrown; the close committed <c>period.closed</c>; the preview equals the execution; the hook counted its locks.</summary>
    private static PeriodClosed AssertCommitted(CloseRun run)
    {
        Assert.True(run.Thrown is null, $"{run.Name}: period.close must commit or refuse with a typed error, but it threw {Describe(run.Thrown)}. {run.Line()}");
        var executed = run.Executed!;
        Assert.True(executed.Committed && executed.Succeeded, $"{run.Name}: the close must commit (no hard blocker), but got {Json(executed.Errors)}");
        var closed = Assert.Single(executed.Events.Select(e => e.Event).OfType<PeriodClosed>());
        Assert.Equal(Nov1, closed.Start);
        Assert.False(run.Preview.Committed);
        Assert.Equal(executed.Succeeded, run.Preview.Succeeded);
        Assert.Equal(Json(run.Preview.Events), Json(executed.Events));
        Assert.Equal(Json(run.Preview.Errors), Json(executed.Errors));
        Assert.True(run.LocksAtCommit is not null, $"{run.Name}: the close committed without passing its BeforeCommit hook.");
        return closed;
    }

    private static void AssertTooLarge(ExecutionResult result, int limit)
    {
        Assert.False(result.Committed, "A close over the footprint limit must not commit.");
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.PlanTooLarge, (string?)null, "plan-footprint", (string?)null), (error.Code, error.Field, error.Rule, error.Suggestion?.Command));
        Assert.Equal(
            Json(new SortedDictionary<string, string>(StringComparer.Ordinal) { ["command"] = "period.close", ["limit"] = limit.ToString(CultureInfo.InvariantCulture) }),
            Json(new SortedDictionary<string, string>(error.Args!.ToDictionary(), StringComparer.Ordinal)));
        Assert.Empty(result.Events);
    }

    // ---- givens --------------------------------------------------------------------------------------------------------

    private static CommandContext NewContext() => TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };

    private static string Inv(FormattableString text) => FormattableString.Invariant(text);

    /// <summary>Working days of a month: R1 records a quarter hour per entry, spread over them.</summary>
    private static DateOnly[] WorkingDays(int month, int lastDay = 31) =>
        [.. Enumerable.Range(1, lastDay).Where(d => d <= DateTime.DaysInMonth(2026, month)).Select(d => new DateOnly(2026, month, d)).Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))];

    /// <summary>§9's set-up, then the company's projects and invoices.</summary>
    private async Task GivenAsync(PostgresKernel kernel, CommandContext context, Shape shape, string name)
    {
        var watch = Stopwatch.StartNew();
        await RunAsync(kernel, context, new CreateCompany(Id(), context.Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1)));
        await RunAsync(kernel, context, ApplyPack());
        await RunAsync(kernel, context, [NewCustomer(), NewCalendar(), NewR1(), .. WipSetup()]);

        // USD at 0.92 on 1 Nov and 30 Nov (§9) and from 1 Oct (erratum item 11: the history posts and pays USD in October).
        await RunAsync(
            kernel,
            context,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Oct1, 0.92m),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new SetExchangeRate(Id(), Usd, Nov30, 0.92m));

        var november = WorkingDays(11);
        var october = WorkingDays(10);
        var earlyNovember = WorkingDays(11, lastDay: 13);

        // Active: time approved in November, WIP posted as of 30 Nov; in L3 then invoiced on 3 Dec.
        await ProjectsAsync(kernel, context, Codes("ACT", shape.Active), november, shape.EntriesPerActive, async batch =>
        {
            foreach (var wip in batch.Chunk(50))
            {
                await RunAsync(kernel, context, [.. wip.Select(code => Wip(Nov30, project: code))]);
            }

            if (shape.ActiveInvoicedDec3)
            {
                foreach (var invoices in batch.Chunk(25))
                {
                    await RunAsync(kernel, context, [.. invoices.Select(code => InvoiceTm(Nov30, Dec3, project: code))]);
                }
            }
        });

        // History.
        foreach (var batch in Codes("IDLE", shape.Idle).Chunk(100))
        {
            await RunAsync(kernel, context, [.. batch.Select(Tm)]);
        }

        await ProjectsAsync(kernel, context, Codes("OCT", shape.InvoicedOctober), october, 1, async batch =>
        {
            foreach (var invoices in batch.Chunk(25))
            {
                await RunAsync(kernel, context, [.. invoices.Select(code => InvoiceTm(Oct31, Oct31, project: code))]);
            }
        });

        await ProjectsAsync(kernel, context, Codes("N15", shape.InvoicedNov15), earlyNovember, 1, async batch =>
        {
            foreach (var invoices in batch.Chunk(25))
            {
                await RunAsync(kernel, context, [.. invoices.Select(code => InvoiceTm(new DateOnly(2026, 11, 15), new DateOnly(2026, 11, 15), project: code))]);
            }
        });

        foreach (var batch in Codes("FIX", shape.FixedInvoiced).Chunk(50))
        {
            await RunAsync(kernel, context, [.. batch.Select(code => Fixed(code, new ProjectBillingPlanLine("F1", "October instalment", 1000.00m, Oct15)))]);
            foreach (var invoices in batch.Chunk(25))
            {
                await RunAsync(kernel, context, [.. invoices.Select(code => InvoicePlan(code, Oct20, "F1"))]);
            }
        }

        // USD invoices: open (5 Nov), paid in October (5 Oct, paid 20 Oct) and paid 20 Nov (5 Nov).
        foreach (var batch in Enumerable.Range(0, shape.Open).Chunk(50))
        {
            await RunAsync(kernel, context, [.. batch.Select(_ => UsdInvoice(Nov5))]);
        }

        await PaidAsync(kernel, context, shape.PaidOctober, new DateOnly(2026, 10, 5), Oct20);
        await PaidAsync(kernel, context, shape.PaidNov20, Nov5, Nov20);
        output.WriteLine(Inv($"Set-up {name}: {shape} in {watch.ElapsedMilliseconds} ms"));
    }

    private static string[] Codes(string prefix, int count) => [.. Enumerable.Range(1, count).Select(i => Inv($"{prefix}-{i:D4}"))];

    /// <summary>Time-and-materials projects with <paramref name="entries"/> approved quarter-hour entries each on <paramref name="days"/>, then <paramref name="after"/> per batch.</summary>
    private static async Task ProjectsAsync(PostgresKernel kernel, CommandContext context, string[] codes, DateOnly[] days, int entries, Func<string[], Task> after)
    {
        var day = 0;
        foreach (var batch in codes.Chunk(100))
        {
            await RunAsync(kernel, context, [.. batch.Select(Tm)]);
            var recorded = batch.SelectMany(code => Enumerable.Range(0, entries).Select(_ => (Code: code, Entry: Id()))).ToArray();
            foreach (var chunk in recorded.Chunk(100))
            {
                await RunAsync(kernel, context, [.. chunk.Select(e => Time(e.Entry, R1, Dev, days[day++ % days.Length], 0.25m, "Work", project: e.Code))]);
                await RunAsync(kernel, context, new ApproveProjectEntries(Id(), [.. chunk.Select(e => e.Entry)]));
            }

            await after(batch);
        }
    }

    private static async Task PaidAsync(PostgresKernel kernel, CommandContext context, int count, DateOnly posted, DateOnly paid)
    {
        foreach (var batch in Enumerable.Range(0, count).Chunk(50))
        {
            var invoices = await RunAsync(kernel, context, [.. batch.Select(_ => UsdInvoice(posted))]);
            var numbers = invoices.Numbers.Where(n => n.Series == SalesNumberSeries.Invoice).Select(n => n.Value).ToArray();
            Assert.Equal(batch.Length, numbers.Length);
            await RunAsync(kernel, context, [.. numbers.Select(no => new RecordReceivedPayment(Id(), CustomerC, paid, EstonianAccounts.Bank, 10.00m, Usd, null, [new PaymentApplication(no)]))]);
        }
    }

    /// <summary>A USD invoice to C of exactly 10.00 (exempt).</summary>
    private static PostSalesInvoice UsdInvoice(DateOnly posted) =>
        new(Id(), CustomerC, posted, [new SalesLine("Consulting", 1m, 10.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Exempt)], Currency: Usd);

    private static async Task<ExecutionResult> RunAsync(PostgresKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(commands), Ct);
        Assert.True(
            result.Committed && result.Succeeded,
            $"Test setup: a plan of {commands.Length} ({ContractNameAttribute.Of(commands[0].GetType())} first) must commit, but got {Json(result.Errors)}");
        return result;
    }

    // ---- locks ---------------------------------------------------------------------------------------------------------

    /// <summary>The advisory locks held in this database by other sessions than <paramref name="connection"/>'s.</summary>
    private static async Task<long> AdvisoryLocksAsync(NpgsqlConnection connection, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_locks
            WHERE locktype = 'advisory' AND granted AND pid <> pg_backend_pid()
              AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
            """,
            connection);
        return (long)(await command.ExecuteScalarAsync(cancellationToken))!;
    }

    /// <summary>Samples <see cref="AdvisoryLocksAsync"/> until cancelled and returns the largest count seen.</summary>
    private static Task<long> SamplePeakLocksAsync(string database, CancellationToken stop) => Task.Run(async () =>
    {
        var peak = 0L;
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(CancellationToken.None);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                peak = Math.Max(peak, await AdvisoryLocksAsync(connection, CancellationToken.None));
            }
            catch (PostgresException)
            {
                // The lock table may be full while the close fails; keep sampling.
            }
        }

        return peak;
    });

    private async Task LogServerSettingsAsync(string database)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT current_setting('max_locks_per_transaction') || ' locks per transaction, ' || current_setting('max_connections') || ' connections'",
            connection);
        output.WriteLine("Server: " + (string)(await command.ExecuteScalarAsync(Ct))!);
    }

    private static string Outcome(ExecutionResult result) =>
        result.Succeeded
            ? string.Join(",", result.Events.Select(e => ContractNameAttribute.Of(e.Event.GetType())))
            : "refused " + string.Join(",", result.Errors.Select(e => e.Code));

    private static string Describe(Exception? e)
    {
        if (e is null)
        {
            return "nothing";
        }

        for (var inner = e; inner is not null; inner = inner.InnerException)
        {
            if (inner is PostgresException pg)
            {
                return $"{e.GetType().Name} with PostgreSQL SQLSTATE {pg.SqlState} ({pg.MessageText}; hint: {pg.Hint})";
            }
        }

        return e.GetType().Name + ": " + e.Message;
    }
}
