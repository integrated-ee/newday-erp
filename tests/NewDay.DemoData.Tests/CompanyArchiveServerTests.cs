using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;
using NewDay.Server;

namespace NewDay.DemoData.Tests;

/// <summary>
/// Spec docs/specs/company-archive.md CA44 and CA47 (#699) on the shipped server (<see cref="ServerApp"/>, every module,
/// the development seed on) over PostgreSQL 17 (Testcontainers, a database per test). The dev database is made as
/// <see cref="DevDatabase"/> makes it (the server started once, its seed done, stopped); the demo company A is archived
/// with <c>company.archive</c> by admin@dev in that first run; then the server starts again with a clock the test sets
/// and a log the test reads. Needs Docker.
/// </summary>
public sealed class CompanyArchiveServerTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    private static readonly Guid A = DevTenant.DemoCompanyId;

    private static readonly Guid B = new("0d000000-0000-4000-8000-0000000008b2");

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CommandContext Admin(Guid company, string reason) =>
        new(Tenant, new CompanyId(company), new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), Provenance: new Provenance(reason));

    private static async Task OkAsync(IKernel kernel, CommandContext context, Command command)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit; got {Demo.Canonical(result.Errors)}");
    }

    private static Task ArchiveAAsync(IServiceProvider services) =>
        OkAsync(services.GetRequiredService<IKernel>(), Admin(A, "The demo company is archived"), new ArchiveCompany(Guid.NewGuid()));

    /// <summary>Starts the shipped server again on the database with <paramref name="time"/> and the test's log, as <see cref="DevDatabase.StartServerAsync"/> does.</summary>
    private static async Task<WebApplication> RestartAsync(DevDatabase db, TimeProvider time, CapturedLog log, params string[] more)
    {
        var app = ServerApp.Build(
        [
            "--environment=Testing",
            "--urls=http://127.0.0.1:0",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={db.ConnectionString}",
            "--ExchangeRates:UseFixed=true",
            "--" + ApiHost.PeriodEndPassOff,
            .. db.HostArguments,
            .. more,
        ], time);
        app.Services.GetRequiredService<ILoggerFactory>().AddProvider(log);
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>Waits until the development seed of this server start has finished.</summary>
    private static async Task SeedDoneAsync(WebApplication app)
    {
        var seed = app.Services.GetServices<IHostedService>().OfType<BackgroundService>().Single(s => s.GetType().Name == "DemoCompanySeed");
        Assert.NotNull(seed.ExecuteTask);
        await seed.ExecuteTask.WaitAsync(TimeSpan.FromMinutes(2), Ct);
    }

    private static Task<long> CountAsync(DevDatabase db, string table, Guid company) =>
        db.ScalarAsync<long>($"SELECT count(*) FROM {table} WHERE company = @c", ("c", company));

    private static async Task<string> RecordVersionsAsync(DevDatabase db, Guid company) =>
        string.Join("\n", (await db.RowsAsync("SELECT category, key, version FROM record_version WHERE company = @c ORDER BY category, key, version", ("c", company)))
            .Select(r => string.Join("|", r)));

    // ---- CA44 ---------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task CA44_control_a_year_later_the_seed_opens_the_new_fiscal_year_of_the_demo_company()
    {
        // Shows the restart below has work for the seed in A: without the archive it commits (the next year's periods).
        var db = await DevDatabase.CreateAsync(postgres);
        var before = await db.CompanyHashAsync(A);
        var log = new CapturedLog();

        await using (var app = await RestartAsync(db, new ShiftedTime(TimeSpan.FromDays(366)), log))
        {
            await SeedDoneAsync(app);
            await app.StopAsync(Ct);
        }

        Assert.NotEqual(before, await db.CompanyHashAsync(A));
    }

    [Fact]
    public async Task CA44_with_the_demo_company_archived_the_seed_commits_nothing_in_it_and_logs_no_refusal()
    {
        var db = await DevDatabase.CreateAsync(postgres, ArchiveAAsync);
        var before = (await db.CompanyHashAsync(A), await RecordVersionsAsync(db, A));
        var log = new CapturedLog();

        await using (var app = await RestartAsync(db, new ShiftedTime(TimeSpan.FromDays(366)), log))
        {
            await SeedDoneAsync(app);
            await app.StopAsync(Ct);
        }

        Assert.Equal(before, (await db.CompanyHashAsync(A), await RecordVersionsAsync(db, A)));
        var seedWarnings = log.Entries.Where(e => e.Category.EndsWith("DemoCompanySeed", StringComparison.Ordinal) && e.Level >= LogLevel.Warning).ToArray();
        Assert.True(seedWarnings.Length == 0, "The seed logged: " + string.Join(" / ", seedWarnings.Select(e => e.Message)));
    }

    // ---- CA47 ---------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The first run's givens: B on the Estonian pack; in A and B an enabled schedule of the USD rate every minute; A with an
    /// inbox address; then A archived. A's e-invoice receiving is the development seed's.
    /// </summary>
    private static Task GivenAAndBAsync(IServiceProvider services) => GivenAAndBAsync(services, archive: true);

    private static async Task GivenAAndBAsync(IServiceProvider services, bool archive)
    {
        var kernel = services.GetRequiredService<IKernel>();
        await OkAsync(kernel, Admin(B, "Test setup"), new CreateCompany(Guid.NewGuid(), B, "Beta AS", "10000099", "EUR", "EE", new DateOnly(2026, 1, 1)));
        await OkAsync(kernel, Admin(B, "Test setup"), new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));
        foreach (var company in new[] { A, B })
        {
            await OkAsync(kernel, Admin(company, "Test setup"), new CreateSchedule(
                Guid.NewGuid(),
                "usd-rate",
                "USD rate",
                [new ScheduledStep("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""))],
                new Recurrence("* * * * *", "UTC"),
                Reason: "The USD rate every minute"));
        }

        var options = services.GetRequiredService<InboxAddressOptions>();
        await OkAsync(
            kernel,
            new CommandContext(Tenant, new CompanyId(A), InboundMailWorker.Actor),
            new AssignInboxAddress(Guid.NewGuid(), InboxAddresses.For(Tenant, new CompanyId(A), "Demo OÜ", options)));
        if (archive)
        {
            await ArchiveAAsync(services);
        }
    }

    [Fact]
    public async Task CA47_control_without_the_archive_the_restart_runs_As_schedule()
    {
        // Shows the restart below has work in A: without the archive A's schedule runs on the ticks.
        var db = await DevDatabase.CreateAsync(postgres, services => GivenAAndBAsync(services, archive: false));
        var before = await CountAsync(db, "audit_record", A);

        await RunTheWholeHostAsync(db, new CapturedLog());

        Assert.True(await CountAsync(db, "audit_record", A) > before, "Without the archive A's schedule must run on the two ticks.");
    }

    [Fact]
    public async Task CA47_after_a_restart_two_scheduler_ticks_and_pack_runs_archived_A_is_unchanged_B_goes_on_and_the_log_says_nothing_about_A()
    {
        var db = await DevDatabase.CreateAsync(postgres, GivenAAndBAsync);
        var before = (Events: await CountAsync(db, "event", A), Audit: await CountAsync(db, "audit_record", A), Versions: await RecordVersionsAsync(db, A));
        var log = new CapturedLog();

        await RunTheWholeHostAsync(db, log);

        Assert.Equal(before, (await CountAsync(db, "event", A), await CountAsync(db, "audit_record", A), await RecordVersionsAsync(db, A)));
        var aboutA = log.Entries.Where(e => e.Level >= LogLevel.Warning && e.Mentions(A)).ToArray();
        Assert.True(aboutA.Length == 0, "Warnings or errors about archived A: " + string.Join(" / ", aboutA.Select(e => $"{e.Category}: {e.Message}")));
    }

    /// <summary>
    /// Restarts the server, waits for the seed, moves the clock across two scheduler ticks (B's schedule runs on each), then
    /// past an inbox poll and several pack runs until B has its inbox address, and stops.
    /// </summary>
    private static async Task RunTheWholeHostAsync(DevDatabase db, CapturedLog log)
    {
        var bRunsBefore = await db.ScalarAsync<long>("SELECT count(*) FROM audit_record WHERE company = @c AND command_name = 'schedule.record-run'", ("c", B));
        var clock = new ShiftedTime(TimeSpan.Zero);
        await using var app = await RestartAsync(
            db,
            clock,
            log,
            "--Scheduler:TickSeconds=1",
            $"--{FinanceServer.CheckIntervalKey}=00:00:02",
            $"--{InboxServer.PollIntervalKey}=00:00:05",
            "--EInvoicing:PollInterval=00:00:01",
            $"--{ServerApp.UseLocalOperatorKey}=true");
        await SeedDoneAsync(app);
        foreach (var tick in new[] { 1, 2 })
        {
            clock.Shift(TimeSpan.FromSeconds(61));
            var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
            while (await db.ScalarAsync<long>("SELECT count(*) FROM audit_record WHERE company = @c AND command_name = 'schedule.record-run'", ("c", B)) < bRunsBefore + tick)
            {
                Assert.True(DateTimeOffset.UtcNow < deadline, $"B's schedule did not run on tick {tick} within 30 s.");
                await Task.Delay(250, Ct);
            }
        }

        var until = DateTimeOffset.UtcNow.AddSeconds(30);
        while (!(await InboxMailboxes.AllAsync((IStateStore)app.Services.GetRequiredService<IKernel>(), Tenant, Ct)).Any(m => m.Company == B))
        {
            Assert.True(DateTimeOffset.UtcNow < until, "B got no inbox address within 30 s.");
            await Task.Delay(250, Ct);
        }

        await Task.Delay(TimeSpan.FromSeconds(3), Ct);
        await app.StopAsync(Ct);
    }

    /// <summary>The real clock shifted by an offset the test moves; timers run in real time.</summary>
    private sealed class ShiftedTime(TimeSpan offset) : TimeProvider
    {
        private long _offsetTicks = offset.Ticks;

        public void Shift(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));
    }

    /// <summary>Every log entry of the server with its category, level, text, structured values and exception.</summary>
    private sealed class CapturedLog : ILoggerProvider
    {
        private readonly ConcurrentQueue<Entry> _entries = new();

        public IReadOnlyList<Entry> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Logger(_entries, categoryName);

        public void Dispose()
        {
        }

        public sealed record Entry(string Category, LogLevel Level, string Message, IReadOnlyList<KeyValuePair<string, object?>> State, string? Exception)
        {
            public bool Mentions(Guid company)
            {
                var id = company.ToString("D");
                return Message.Contains(id, StringComparison.OrdinalIgnoreCase)
                    || (Exception?.Contains(id, StringComparison.OrdinalIgnoreCase) ?? false)
                    || State.Any(kv => Convert.ToString(kv.Value, System.Globalization.CultureInfo.InvariantCulture)?.Contains(id, StringComparison.OrdinalIgnoreCase) == true);
            }
        }

        private sealed class Logger(ConcurrentQueue<Entry> entries, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            {
                ArgumentNullException.ThrowIfNull(formatter);
                IReadOnlyList<KeyValuePair<string, object?>> values = state as IReadOnlyList<KeyValuePair<string, object?>> ?? [];
                entries.Enqueue(new Entry(category, logLevel, formatter(state, exception), [.. values], exception?.ToString()));
            }
        }
    }
}
