using System.Diagnostics;
using System.Globalization;
using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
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
/// #318: <c>period.close</c> on a company with thousands of projects and open foreign-currency items, on the PostgreSQL
/// kernel with every shipped module (<see cref="global::NewDay.Server.Distribution.Modules"/>).
/// <para>
/// The close asks the <c>period.close-blockers</c> slot (docs/specs/slice-4/period-close.md, Model); its providers read
/// through the close's read context, and phase 2 takes a shared advisory lock per read. Two companies in one database
/// differ only in what the close should not have to pay for: the big one has many projects that never had any WIP activity
/// and many more open USD invoices (all at the period-end rate, so none has a revaluation difference). Both have the same
/// projects with WIP activity in November, their WIP posted as of 30 Nov, so neither has a hard blocker.
/// </para>
/// <para>What the fix must give (the issue's expectation; spec "Known limits", read cost on big companies):</para>
/// <list type="bullet">
/// <item>the big company's close commits (or refuses with a typed error); it never throws, in particular never a raw
/// PostgreSQL error such as 53200;</item>
/// <item>its preview (the simulation of <c>period.close</c>) returns exactly what executing it returns (PC5);</item>
/// <item>the advisory locks its commit transaction holds do not grow with the idle projects and the open items: at most
/// <see cref="LockSlack"/> more than the small company's close holds.</item>
/// </list>
/// The read-set sizes, lock counts and timings are written to the test output.
/// </summary>
public sealed class PeriodCloseScalePostgresTests(DefaultSettingsPostgres postgres, ITestOutputHelper output) : IClassFixture<DefaultSettingsPostgres>
{
    /// <summary>
    /// How many more advisory locks the big company's close may hold than the small one's. One
    /// <c>max_locks_per_transaction</c> (default 64): far below what 2,900 idle projects or 1,980 open items cost when
    /// each is a lock, and enough for a few per-currency or per-company rows.
    /// </summary>
    public const int LockSlack = 64;

    private static readonly DateTimeOffset Now = new(2026, 12, 2, 8, 0, 0, TimeSpan.Zero);
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    // R1 may record at most 24 h a day: the active projects' hours are spread over November's working days.
    private static readonly DateOnly[] WorkingDays =
        [.. Enumerable.Range(1, 30).Select(d => new DateOnly(2026, 11, d)).Where(d => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday))];
    private const string Usd = "USD";

    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    /// <summary>The sizes of the two companies.</summary>
    /// <param name="Active">Projects with time approved in November and WIP posted as of 30 Nov, in both companies.</param>
    /// <param name="Idle">Projects without any entry, in the big company only.</param>
    /// <param name="SmallItems">Open USD invoices of the small company.</param>
    /// <param name="BigItems">Open USD invoices of the big company.</param>
    public sealed record Sizes(int Active, int Idle, int SmallItems, int BigItems);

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

    [Fact]
    public async Task A_company_with_300_idle_projects_and_200_open_usd_invoices_closes_its_period_with_the_locks_of_a_small_one()
    {
        // [SCENARIO] #318 at a size the correctness run affords (the 3,000-project company is the performance test below):
        // 20 projects with WIP activity in both companies; the big one adds 300 idle projects and 190 more open USD
        // invoices. Its close commits like the small one's, the preview equals the execution, and it holds at most
        // LockSlack more advisory locks.
        await AssertCloseScalesAsync(new Sizes(Active: 20, Idle: 300, SmallItems: 10, BigItems: 200));
    }

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task A_company_with_3000_projects_and_2000_open_usd_invoices_closes_its_period_without_a_postgres_error()
    {
        // [SCENARIO] #318 at the issue's size: 3,000 projects (100 with WIP activity in November, 2,900 idle) and 2,000
        // open USD invoices, against 100 projects and 20 invoices. On a default server (64 locks per transaction × about
        // 120 backends) a lock per read cannot fit; the close must commit or refuse with a typed error, never throw
        // 53200, its preview must equal its execution, and its locks must not grow with the idle projects and the items.
        await AssertCloseScalesAsync(new Sizes(Active: 100, Idle: 2_900, SmallItems: 20, BigItems: 2_000));
    }

    private async Task AssertCloseScalesAsync(Sizes sizes)
    {
        var database = await postgres.CreateDatabaseAsync();
        await LogServerSettingsAsync(database);

        var closeIds = new HashSet<Guid>();
        var attempts = new Dictionary<Guid, List<int>>();
        var locksAtCommit = new Dictionary<Guid, long>();
        var hooks = new KernelTestHooks
        {
            BetweenPhases = (plan, attempt, _) =>
            {
                if (closeIds.Contains(plan.PlanId))
                {
                    lock (attempts)
                    {
                        attempts[plan.PlanId].Add(attempt);
                    }
                }

                return Task.CompletedTask;
            },
            BeforeCommit = async (plan, _, ct) =>
            {
                if (closeIds.Contains(plan.PlanId))
                {
                    // Every lock of the plan is held here: after the writes, before COMMIT. Nothing else runs.
                    await using var connection = new NpgsqlConnection(database);
                    await connection.OpenAsync(ct);
                    locksAtCommit[plan.PlanId] = await AdvisoryLocksAsync(connection, ct);
                }
            },
        };

        // Plans of the set-up hold up to 100 commands and their follow-ups.
        await using var kernel = await PostgresKernel.CreateAsync(
            database,
            global::NewDay.Server.Distribution.Modules(),
            new PostgresKernelOptions { Time = new FixedClock(Now), Hooks = hooks, MaxSteps = 5_000 },
            Ct);

        var small = TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };
        var big = TestContexts.Default with { Company = new CompanyId(Guid.NewGuid()) };

        var setup = Stopwatch.StartNew();
        await GivenCompanyAsync(kernel, small, sizes.Active, idle: 0, sizes.SmallItems);
        var smallSetup = setup.ElapsedMilliseconds;
        setup.Restart();
        await GivenCompanyAsync(kernel, big, sizes.Active, sizes.Idle, sizes.BigItems);
        var bigSetup = setup.ElapsedMilliseconds;
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Set-up: small company ({sizes.Active} projects, {sizes.SmallItems} USD invoices) {smallSetup} ms; big company ({sizes.Active + sizes.Idle} projects, {sizes.BigItems} USD invoices) {bigSetup} ms"));

        var smallRun = await CloseAsync(kernel, database, small, "small", closeIds, attempts, locksAtCommit);
        output.WriteLine(smallRun.Line());
        var bigRun = await CloseAsync(kernel, database, big, "big", closeIds, attempts, locksAtCommit);
        output.WriteLine(bigRun.Line());

        // The small company is the baseline: it must close (no hard blocker), or the givens are wrong.
        Assert.True(smallRun.Thrown is null, $"The small company's close threw: {Describe(smallRun.Thrown)}");
        var smallClosed = AssertClosed(smallRun.Executed!, "small");
        AssertPreviewEqualsExecution(smallRun);

        // The big company: never a raw database error, the same outcome as its preview, and the small one's locks.
        Assert.True(
            bigRun.Thrown is null,
            $"period.close on the big company must commit or refuse with a typed error, but it threw {Describe(bigRun.Thrown)}. {bigRun.Line()}");
        var executed = bigRun.Executed!;
        if (executed.Committed)
        {
            // Idle projects and items without a revaluation difference raise nothing: the same warnings as the small one.
            Assert.Equal(Json(smallClosed.Warnings), Json(AssertClosed(executed, "big").Warnings));
        }
        else
        {
            Assert.NotEmpty(executed.Errors);
            Assert.All(executed.Errors, e => Assert.False(string.IsNullOrEmpty(e.Code), $"A refusal is a typed error with a code: {Json(executed.Errors)}"));
        }

        AssertPreviewEqualsExecution(bigRun);
        if (executed.Committed)
        {
            // Both closes see the same blockers (the same active projects and no revaluation difference), so a refusal of
            // one and not the other would show; for the lock bound both must have reached their commit.
            var smallLocks = smallRun.LocksAtCommit ?? throw new Xunit.Sdk.XunitException("The small close committed without passing its BeforeCommit hook.");
            var bigLocks = bigRun.LocksAtCommit ?? throw new Xunit.Sdk.XunitException("The big close committed without passing its BeforeCommit hook.");
            Assert.True(
                bigLocks <= smallLocks + LockSlack,
                string.Create(CultureInfo.InvariantCulture, $"The big company's close held {bigLocks} advisory locks at commit, the small one's {smallLocks}: {sizes.Idle} idle projects and {sizes.BigItems - sizes.SmallItems} more open USD invoices may add at most {LockSlack}. {bigRun.Line()}"));
        }
    }

    private static PeriodClosed AssertClosed(ExecutionResult result, string name)
    {
        // The active projects' WIP is posted and no USD item has a revaluation difference: no hard blocker.
        Assert.True(result.Committed && result.Succeeded, $"The {name} company's close must commit (it has no hard blocker), but got {Json(result.Errors)}");
        var closed = Assert.Single(result.Events.Select(e => e.Event).OfType<PeriodClosed>());
        Assert.Equal(Nov1, closed.Start);
        return closed;
    }

    private static void AssertPreviewEqualsExecution(CloseRun run)
    {
        var executed = run.Executed!;
        Assert.False(run.Preview.Committed);
        Assert.Equal(executed.Succeeded, run.Preview.Succeeded);
        Assert.Equal(Json(run.Preview.Events), Json(executed.Events));
        Assert.Equal(Json(run.Preview.Errors), Json(executed.Errors));
    }

    /// <summary>Simulates, then executes <c>period.close</c> November for the company, sampling pg_locks meanwhile.</summary>
    private static async Task<CloseRun> CloseAsync(
        PostgresKernel kernel,
        string database,
        CommandContext context,
        string name,
        HashSet<Guid> closeIds,
        Dictionary<Guid, List<int>> attempts,
        Dictionary<Guid, long> locksAtCommit)
    {
        var close = new ClosePeriod(Id(), Nov1);
        var watch = Stopwatch.StartNew();
        var preview = await kernel.SimulateAsync(context, CommandPlan.Of(close with { CommandId = Id() }), Ct);
        var previewMs = watch.ElapsedMilliseconds;
        var reads = preview.Steps.SelectMany(s => s.Reads).ToArray();
        var distinct = reads.Select(r => r.Stream).Distinct().ToArray();
        var byCategory = string.Join(", ", distinct
            .GroupBy(s => s.ToString().Split('/')[0], StringComparer.Ordinal)
            .OrderByDescending(g => g.Count())
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => string.Create(CultureInfo.InvariantCulture, $"{g.Key} {g.Count()}")));

        lock (attempts)
        {
            closeIds.Add(close.CommandId);
            attempts[close.CommandId] = [];
        }

        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var sampler = SamplePeakLocksAsync(database, stop.Token);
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
            locksAtCommit.TryGetValue(close.CommandId, out var l) ? l : null,
            peak,
            previewMs,
            executeMs,
            attempts[close.CommandId]);
    }

    /// <summary>Company, pack, customer C, calendar, R1, the WIP accounts and setup, USD, then the projects and invoices.</summary>
    private static async Task GivenCompanyAsync(PostgresKernel kernel, CommandContext context, int active, int idle, int items)
    {
        await RunAsync(kernel, context, new CreateCompany(Id(), context.Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1)));
        await RunAsync(kernel, context, ApplyPack());
        await RunAsync(kernel, context, [NewCustomer(), NewCalendar(), NewR1(), .. WipSetup()]);
        await RunAsync(
            kernel,
            context,
            new CreateCurrency(Id(), Usd, "US dollar", 2),
            new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
            new SetExchangeRate(Id(), Usd, Nov30, 0.92m));

        // Projects with activity: time on 2 Nov, approved, WIP posted as of 30 Nov (no project.wip-not-posted).
        var activeCodes = Enumerable.Range(1, active).Select(i => string.Create(CultureInfo.InvariantCulture, $"ACT-{i:D4}")).ToArray();
        foreach (var batch in activeCodes.Chunk(100))
        {
            await RunAsync(kernel, context, [.. batch.Select(NewProject)]);
            var entries = batch.Select(code => (Code: code, Entry: Id())).ToArray();
            await RunAsync(kernel, context, [.. entries.Select((e, i) => Time(e.Entry, R1, Dev, WorkingDays[i % WorkingDays.Length], 1m, "Work", project: e.Code))]);
            await RunAsync(kernel, context, new ApproveProjectEntries(Id(), [.. entries.Select(e => e.Entry)]));
            foreach (var wip in batch.Chunk(50))
            {
                await RunAsync(kernel, context, [.. wip.Select(code => Wip(Nov30, project: code))]);
            }
        }

        // Projects that never had an entry.
        var idleCodes = Enumerable.Range(1, idle).Select(i => string.Create(CultureInfo.InvariantCulture, $"IDLE-{i:D4}"));
        foreach (var batch in idleCodes.Chunk(100))
        {
            await RunAsync(kernel, context, [.. batch.Select(NewProject)]);
        }

        // Open USD invoices posted 5 Nov at 0.92; the 30 Nov rate is 0.92 too, so none has a revaluation difference.
        foreach (var batch in Enumerable.Range(0, items).Chunk(50))
        {
            await RunAsync(kernel, context, [.. batch.Select(_ => UsdInvoice())]);
        }
    }

    private static CreateProject NewProject(string code) =>
        new(Id(), code, "Project " + code, CustomerC, BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [new ProjectTask(Dev, "Development")]);

    private static PostSalesInvoice UsdInvoice() =>
        new(Id(), CustomerC, Nov5, [new SalesLine("Consulting", 1m, 10.00m, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)], Currency: Usd);

    private static async Task RunAsync(PostgresKernel kernel, CommandContext context, params Command[] commands)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(commands), Ct);
        Assert.True(
            result.Committed && result.Succeeded,
            $"Test setup: a plan of {commands.Length} ({ContractNameAttribute.Of(commands[0].GetType())} first) must commit, but got {Json(result.Errors)}");
    }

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
            "SELECT current_setting('max_locks_per_transaction') || ' locks per transaction, ' || current_setting('max_connections') || ' connections, ' || current_setting('max_worker_processes') || ' worker processes'",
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
