using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/costing.md COST75 (#141): the costing worker runs in the host. <c>NewDay.Server</c>'s distribution is
/// started on PostgreSQL as in the hosting tests; nobody sends <c>cost.adjust</c>; the hosted <c>CostingService</c>
/// (subscriber and lease <c>inventory.costing</c>) costs COST10's documents, resumes after a restart without costing
/// anything twice, and waits while another instance holds the lease. Documents are posted through the host's kernel (the
/// same path the REST endpoint takes after authentication). Needs Docker.
/// </summary>
public sealed class CostingHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string F = "FILTER";
    private const string Shop = "SHOP";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static DateOnly Nov(int day) => new(2026, 11, day);

    private static async Task<WebApplication> StartAsync(string database, IModule? extra = null, ILoggerProvider? logs = null)
    {
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--Costing:PollInterval=00:00:00.100"],
            [.. global::NewDay.Server.Distribution.Modules(), .. extra is null ? [] : new[] { extra }]);
        builder.WebHost.UseTestServer();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static PostgresKernel KernelOf(WebApplication app) => Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

    private static async Task RunAsync(PostgresKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, $"{ContractNameAttribute.Of(command.GetType())}: {string.Join("; ", result.Errors.Select(e => e.Code))}");
        }
    }

    /// <summary>A fresh tenant's company with the pack, FILTER (FIFO) and SHOP.</summary>
    private static async Task<CommandContext> CompanyAsync(PostgresKernel kernel)
    {
        var context = new CommandContext(new TenantId(Guid.NewGuid()), new CompanyId(Guid.NewGuid()), new Actor("person-1", ActorKind.Person));
        await RunAsync(
            kernel,
            context,
            new CreateCompany(Guid.NewGuid(), context.Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode),
            new CreateItem(Guid.NewGuid(), F, "Filter", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo),
            new CreateLocation(Guid.NewGuid(), Shop, "Shop"));
        return context;
    }

    private static PostStockReceipt Receipt(DateOnly date, decimal quantity, decimal unitCost) =>
        new(Guid.NewGuid(), date, Shop, [new StockReceiptLine(F, quantity, unitCost)]);

    private static PostStockIssue IssueF(DateOnly date, decimal quantity) => new(Guid.NewGuid(), date, Shop, [new StockIssueLine(F, quantity)]);

    private static async Task<long> PositionAsync(PostgresKernel kernel, CommandContext context) =>
        ((await kernel.GetStateAsync(context.Tenant, InventoryStreams.Cost(context.Company, F, Shop), Ct))?.State as CostState)?.Position ?? 0;

    private static async Task<IReadOnlyList<PostedJournalEntry>> CaEntriesAsync(PostgresKernel kernel) =>
        [.. (await kernel.ReadJournalAsync(Ct)).Where(e => e.Entry.DocumentNo?.StartsWith("CA-", StringComparison.Ordinal) == true)];

    private static async Task<CostApplied[]> AppliedAsync(PostgresKernel kernel, CommandContext context) =>
        [.. (await kernel.ReadLogAsync(Ct)).Where(e => e.Stream == InventoryStreams.Cost(context.Company, F, Shop)).Select(e => e.Event).OfType<CostApplied>()];

    private static async Task WaitForPositionAsync(PostgresKernel kernel, CommandContext context, long position, TimeSpan within)
    {
        var until = DateTimeOffset.UtcNow + within;
        while (await PositionAsync(kernel, context) < position)
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Cost position {await PositionAsync(kernel, context)}, not {position}, after {within.TotalSeconds} s.");
            await Task.Delay(50, Ct);
        }
    }

    [Fact]
    public async Task COST75_without_anyone_sending_cost_adjust_the_host_posts_CA_1_within_5_seconds()
    {
        // [SCENARIO] COST75
        await using var app = await StartAsync(await postgres.CreateDatabaseAsync());
        var kernel = KernelOf(app);
        var context = await CompanyAsync(kernel);

        await RunAsync(kernel, context, Receipt(Nov(2), 10m, 2.00m), Receipt(Nov(3), 10m, 3.00m), IssueF(Nov(4), 15m));
        await WaitForPositionAsync(kernel, context, 3, TimeSpan.FromSeconds(5));

        var ca = Assert.Single(await CaEntriesAsync(kernel));
        Assert.Equal(("CA-1", Nov(4)), (ca.Entry.DocumentNo, ca.Entry.PostingDate));
        Assert.Equal(2.50m, ca.Entry.Lines.Single(l => l.Account == "1500").Amount.Amount);
        var audit = await kernel.FindAuditAsync(context.Tenant, [.. (await kernel.ReadLogAsync(Ct)).Where(e => e.Event is CostApplied).Select(e => e.CommandId)], Ct);
        Assert.All(audit, a => Assert.Equal(new Actor("inventory.costing", ActorKind.System), a.Actor));
    }

    [Fact]
    public async Task COST75_after_a_restart_the_subscriber_resumes_and_nothing_is_costed_twice()
    {
        // [SCENARIO] COST75, the restart.
        var database = await postgres.CreateDatabaseAsync();
        CommandContext context;
        await using (var first = await StartAsync(database))
        {
            var kernel = KernelOf(first);
            context = await CompanyAsync(kernel);
            await RunAsync(kernel, context, Receipt(Nov(2), 10m, 2.00m), Receipt(Nov(3), 10m, 3.00m));
            await WaitForPositionAsync(kernel, context, 2, TimeSpan.FromSeconds(5));
            await first.StopAsync(Ct);
        }

        await using (var offline = await PostgresKernel.CreateAsync(database, global::NewDay.Server.Distribution.Modules(), new PostgresKernelOptions(), Ct))
        {
            await RunAsync(offline, context, IssueF(Nov(4), 15m));
        }

        await using var second = await StartAsync(database);
        var restarted = KernelOf(second);
        await WaitForPositionAsync(restarted, context, 3, TimeSpan.FromSeconds(5));
        await Task.Delay(TimeSpan.FromSeconds(1), Ct); // time for a wrong resume to cost something again

        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, (await AppliedAsync(restarted, context)).Select(a => (a.FromVersion, a.ToVersion)));
        Assert.Single(await CaEntriesAsync(restarted));
    }

    [Fact]
    public async Task COST75_with_two_hosts_one_holds_the_lease_and_every_batch_commits_once()
    {
        // [SCENARIO] COST75, two host processes on one database.
        var database = await postgres.CreateDatabaseAsync();
        await using var first = await StartAsync(database);
        await using var second = await StartAsync(database);
        var kernel = KernelOf(first);
        var context = await CompanyAsync(kernel);

        await RunAsync(KernelOf(second), context, Receipt(Nov(2), 10m, 2.00m), Receipt(Nov(3), 10m, 3.00m), IssueF(Nov(4), 15m));
        await WaitForPositionAsync(kernel, context, 3, TimeSpan.FromSeconds(5));
        await Task.Delay(TimeSpan.FromSeconds(1), Ct);

        Assert.Equal(new[] { (1L, 1L), (2L, 2L), (3L, 3L) }, (await AppliedAsync(kernel, context)).Select(a => (a.FromVersion, a.ToVersion)));
        Assert.Single(await CaEntriesAsync(kernel));
    }

    [Fact]
    public async Task COST75_while_another_instance_holds_the_lease_the_costing_service_waits()
    {
        var database = await postgres.CreateDatabaseAsync();
        var key = BitConverter.ToInt64(SHA256.HashData(Encoding.UTF8.GetBytes("newday.subscriber:inventory.costing")), 0);
        await using var source = NpgsqlDataSource.Create(database);
        var holder = await source.OpenConnectionAsync(Ct);
        await using (var take = new NpgsqlCommand("SELECT pg_advisory_lock($1)", holder) { Parameters = { new() { Value = key } } })
        {
            await take.ExecuteScalarAsync(Ct);
        }

        await using var app = await StartAsync(database);
        var kernel = KernelOf(app);
        var context = await CompanyAsync(kernel);
        await RunAsync(kernel, context, Receipt(Nov(2), 10m, 2.00m), Receipt(Nov(3), 10m, 3.00m), IssueF(Nov(4), 15m));
        await Task.Delay(TimeSpan.FromSeconds(1.5), Ct);

        Assert.Equal(0L, await PositionAsync(kernel, context));
        Assert.Empty(await CaEntriesAsync(kernel));

        await using (var release = new NpgsqlCommand("SELECT pg_advisory_unlock($1)", holder) { Parameters = { new() { Value = key } } })
        {
            await release.ExecuteScalarAsync(Ct);
        }

        await holder.DisposeAsync();
        await WaitForPositionAsync(kernel, context, 3, TimeSpan.FromSeconds(5));
        Assert.Single(await CaEntriesAsync(kernel));
    }

    // --- review of PR #480, M1: the worker survives a cost.adjust that throws --------------------------------------------

    private const string G = "GADGET";

    /// <summary>
    /// The seam: an ordinary module whose <c>cost.adjust</c> validator throws for FILTER (validators run inside the
    /// kernel's decision, so <c>ExecuteAsync</c> throws to the worker). Counts every throw.
    /// </summary>
    private sealed class ThrowingCostAdjust(Func<Exception> failure) : IModule, ICommandValidator<AdjustCost>
    {
        private readonly ConcurrentQueue<string> _attempts = new();
        private int _throws;

        public int Throws => Volatile.Read(ref _throws);

        /// <summary>Every throw: when, and the batch it was for (from–to version and the derived command id).</summary>
        public string Attempts => string.Join("; ", _attempts);

        public string Name => "test-throwing-cost-adjust";

        public void Register(IModuleBuilder builder) => builder.Validate<AdjustCost>(this);

        public IEnumerable<TypedError> Validate(AdjustCost command, IReadContext reads)
        {
            if (command.ItemNo == F)
            {
                _attempts.Enqueue(FormattableString.Invariant($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} {command.FromVersion}-{command.ToVersion} {command.CommandId}"));
                Interlocked.Increment(ref _throws);
                throw failure();
            }

            return [];
        }
    }

    private sealed class CapturingLogs : ILoggerProvider
    {
        public ConcurrentQueue<(LogLevel Level, string Category, string Message, Exception? Exception)> Entries { get; } = new();

        /// <summary>The costing service's warnings and errors so far (each names the event's log position and attempts), for a failure message.</summary>
        public string CostingWarnings => string.Join(Environment.NewLine, Entries
            .Where(e => e.Level >= LogLevel.Warning && e.Category.Contains("Costing", StringComparison.Ordinal))
            .Select(e => $"{e.Level} {e.Message} ({e.Exception?.GetType().Name}: {e.Exception?.Message})"));

        public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

        public void Dispose()
        {
        }

        private sealed class Logger(CapturingLogs provider, string category) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                provider.Entries.Enqueue((logLevel, category, formatter(state, exception), exception));
        }
    }

    /// <summary>The costing service's subscriber (and lease) name.</summary>
    private const string CostingSubscriber = "inventory.costing";

    /// <summary>
    /// Waits until the costing subscriber's stored position (<c>subscriber_position</c>) has passed the last event committed
    /// so far, at most <paramref name="within"/>. The subscriber stores its position only after the costing service has
    /// handled the events up to it, so from then on the worker is done with every one of them (the way
    /// <c>InboxHandOnHostTests</c> waits). Events are delivered in (transaction id, position) order, as compared here.
    /// </summary>
    private static async Task WaitUntilCostingPassedAsync(string database, TimeSpan within)
    {
        await using var source = NpgsqlDataSource.Create(database);
        long last;
        await using (var read = source.CreateCommand("SELECT position FROM event ORDER BY tx_id DESC, position DESC LIMIT 1"))
        {
            last = (long)(await read.ExecuteScalarAsync(Ct))!;
        }

        var until = DateTimeOffset.UtcNow + within;
        while (true)
        {
            await using var passed = source.CreateCommand(
                """
                SELECT count(*) FROM subscriber_position s
                JOIN event e ON (s.tx_id, s.position) >= (e.tx_id, e.position)
                WHERE s.name = $1 AND e.position = $2
                """);
            passed.Parameters.Add(new NpgsqlParameter { Value = CostingSubscriber });
            passed.Parameters.Add(new NpgsqlParameter { Value = last });
            if ((long)(await passed.ExecuteScalarAsync(Ct))! == 1)
            {
                return;
            }

            Assert.True(DateTimeOffset.UtcNow < until, $"The costing subscriber had not passed log position {last} after {within.TotalSeconds} s.");
            await Task.Delay(50, Ct);
        }
    }

    public static TheoryData<string, int> Failures() => new()
    {
        { "non-transient", 1 }, // InvalidOperationException: skipped at once
        { "transient", 3 },     // NpgsqlException: at most 3 attempts, then skipped
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task M1_a_cost_adjust_that_throws_is_logged_and_skipped_and_the_next_item_is_still_costed(string kind, int maxAttemptsPerEvent)
    {
        // Review of PR #480, M1. Once the costing subscriber has passed the setup, FILTER's three movements come first in the
        // log, GADGET's other two after them: a worker stuck on FILTER (retrying forever, or stopping its subscriber) would
        // never reach GADGET.
        var failing = new ThrowingCostAdjust(() => kind == "transient" ? new NpgsqlException("injected transient failure") : new InvalidOperationException("injected failure"));
        var logs = new CapturingLogs();
        var database = await postgres.CreateDatabaseAsync();
        await using var app = await StartAsync(database, failing, logs);
        var kernel = KernelOf(app);
        var context = await CompanyAsync(kernel);
        await RunAsync(kernel, context, new CreateItem(Guid.NewGuid(), G, "Gadget", "PCS", "GOODS", ItemTracking.None, CostingMethod.Fifo));
        await RunAsync(kernel, context, new PostStockReceipt(Guid.NewGuid(), Nov(2), Shop, [new StockReceiptLine(G, 10m, 2.00m)]));

        // Wait until the costing subscriber has handled the whole setup (#568). Each of the company's 12 period.opened events
        // retries every pending item (as the spec says), so one handled after FILTER's first movement would add FILTER
        // attempts the bound below does not count. GADGET's receipt being costed does not show it: the first period.opened
        // handled after the receipt committed costs it, while the later ones are still to come.
        await WaitUntilCostingPassedAsync(database, TimeSpan.FromSeconds(30));
        Assert.Equal(1L, ((await kernel.GetStateAsync(context.Tenant, InventoryStreams.Cost(context.Company, G, Shop), Ct))?.State as CostState)?.Position);
        Assert.Equal(0, failing.Throws);
        await RunAsync(kernel, context, Receipt(Nov(2), 10m, 2.00m), Receipt(Nov(3), 10m, 3.00m), IssueF(Nov(4), 15m));
        await RunAsync(
            kernel,
            context,
            new PostStockReceipt(Guid.NewGuid(), Nov(3), Shop, [new StockReceiptLine(G, 10m, 3.00m)]),
            new PostStockIssue(Guid.NewGuid(), Nov(4), Shop, [new StockIssueLine(G, 15m)]));

        // GADGET is costed: CA-1 is its adjustment (2.50, as COST10).
        var until = DateTimeOffset.UtcNow.AddSeconds(10);
        while (((await kernel.GetStateAsync(context.Tenant, InventoryStreams.Cost(context.Company, G, Shop), Ct))?.State as CostState)?.Position != 3)
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"GADGET was not costed within 10 s ({kind} failure on FILTER); FILTER threw {failing.Throws} times: {failing.Attempts}{Environment.NewLine}{logs.CostingWarnings}");
            await Task.Delay(50, Ct);
        }

        await Task.Delay(TimeSpan.FromSeconds(1), Ct); // time for a worker that retries without end to show it
        var ca = Assert.Single(await CaEntriesAsync(kernel));
        Assert.Contains(ca.Entry.Lines, l => l.Stock == new StockRef(G, Shop) && l.Amount.Amount == 2.50m);

        // FILTER: tried, at most the allowed attempts for each of its three events, logged, and still cost pending.
        Assert.True(failing.Throws >= 1 && failing.Throws <= 3 * maxAttemptsPerEvent, $"FILTER threw {failing.Throws} times, not 1 to {3 * maxAttemptsPerEvent}: {failing.Attempts}{Environment.NewLine}{logs.CostingWarnings}");
        Assert.Contains(logs.Entries, e => e.Level >= LogLevel.Warning && (e.Message.Contains(F, StringComparison.Ordinal) || e.Exception?.Message.Contains("injected", StringComparison.Ordinal) == true));
        Assert.Equal(0L, await PositionAsync(kernel, context));

        var close = await kernel.ExecuteAsync(context, CommandPlan.Of(new ClosePeriod(Guid.NewGuid(), Nov(1))), Ct);
        Assert.False(close.Committed);
        var blocker = Assert.Single(close.Errors, e => e.Code == "cost.pending");
        Assert.Equal((F, Shop, "1"), (blocker.Args!["item"], blocker.Args["location"], blocker.Args["version"]));
    }
}
