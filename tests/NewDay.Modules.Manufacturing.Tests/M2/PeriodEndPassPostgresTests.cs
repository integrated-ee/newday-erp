using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md MF286 (#597, A1 "The host"; erratum E61's precedent, <c>CycleSettlementHostTests</c>): the
/// hosted <c>ProductionCostingService</c> on PostgreSQL 17 (Testcontainers, a database per test) runs the period-end
/// variance pass with the host's <see cref="TimeProvider"/> and the company's time zone (Europe/Tallinn, UTC+2 in
/// winter). The service is registered as the host registers it (<c>ManufacturingServer.AddServices</c>) in a generic host
/// over the test kernel, so G-MO1 comes from the M2 kit. The inventory costing worker is run by the test (drained before
/// the host starts), as the in-memory harness runs it. Needs Docker.
/// <para>
/// The test host has no <c>TenancyGuard</c> (no identity store), so the service learns the tenant from the events it
/// handles, as <c>CostingService</c> does. The restart case therefore commits one command of another company of the same
/// tenant after the restart: the service then knows the tenant but has handled no event of the G-MO1 company since it
/// started, so it can only find that company through <c>production-variance-pending</c> in the store.
/// </para>
/// </summary>
public sealed class PeriodEndPassPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>23:30 on 30 Nov in Tallinn.</summary>
    private static readonly DateTimeOffset Before = new(2026, 11, 30, 21, 30, 0, TimeSpan.Zero);

    /// <summary>00:30 on 1 Dec in Tallinn (still 30 Nov in UTC).</summary>
    private static readonly DateTimeOffset After = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);

    private static readonly TimeSpan Quiet = TimeSpan.FromSeconds(2);

    /// <summary>A clock the test moves; timers still run in real time.</summary>
    private sealed class MovableTime(DateTimeOffset now) : TimeProvider
    {
        private long _ticks = now.UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command, CommandContext? context = null)
    {
        var result = await pg.ExecuteAsync(context ?? Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>The givens with the company in Europe/Tallinn, G-STOCK with CTRL and G-MO1 (MO-1 released), both workers drained.</summary>
    private async Task<(PostgresKernel Kernel, string Database, string Order)> GivenAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Select(c => c is CreateCompany company ? company with { TimeZone = "Europe/Tallinn" } : c).Concat(GStockM2()))
        {
            await OkAsync(pg, command);
        }

        var order = No(await OkAsync(pg, CreateOrder(T, 10m, Nov(2))), MoSeries);
        await OkAsync(pg, Release(order, Nov(2)));
        await OkAsync(pg, Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        await OkAsync(pg, Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
        await OkAsync(pg, Output(order, Nov(5), 10m, lot: "T-1"));
        await DrainAsync(pg);
        return (pg, database, order);
    }

    /// <summary>Delivers the log to a costing worker and a production costing worker until nothing new is left (no pass).</summary>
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

    /// <summary>A generic host with the production costing service as the server registers it, over <paramref name="pg"/>.</summary>
    private static IHost Host(PostgresKernel pg, string database, TimeProvider time, TimeSpan? passInterval)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        var settings = new Dictionary<string, string?> { [ManufacturingServer.PollIntervalKey] = "00:00:00.050" };
        if (passInterval is { } interval)
        {
            settings[ManufacturingServer.PeriodEndPassIntervalKey] = interval.ToString("c");
        }

        builder.Configuration.AddInMemoryCollection(settings);
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(pg);
        builder.Services.AddSingleton(pg.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        builder.Services.AddSingleton(time);
        ManufacturingServer.AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }

    private static async Task<ProductionVariancesSettled[]> SettledAsync(PostgresKernel pg) =>
        [.. (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<ProductionVariancesSettled>()];

    private static async Task<RecordedEvent> WaitForSettlementAsync(PostgresKernel pg)
    {
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            var found = (await pg.ReadLogAsync(Ct)).FirstOrDefault(e => e.Event is ProductionVariancesSettled);
            if (found is not null)
            {
                return found;
            }

            Assert.True(DateTimeOffset.UtcNow < until, "The hosted production costing service sent no production.settle-variances within 15 s.");
            await Task.Delay(50, Ct);
        }
    }

    /// <summary>November settled as MF87 by the pass: the derived id, the worker's actor, MF87's lines dated 30 Nov.</summary>
    private static async Task AssertNovemberSettledAsMf87Async(PostgresKernel pg, string order, RecordedEvent recorded)
    {
        var settled = Assert.Single(await SettledAsync(pg));
        Assert.Equal((order, Nov1), (settled.OrderNo, settled.Period));
        var cost = (await pg.GetStateAsync(Ctx.Tenant, ProductionStreams.Cost(Company, order), Ct))?.State as ProductionCostState;
        Assert.NotNull(cost);
        Assert.Equal(ProductionCostingWorker.VarianceCommandId(Ctx.Tenant, Company, order, Nov1, ProductionVariances.Fingerprint(cost, Nov1)), recorded.CommandId);
        var audit = Assert.Single(await pg.FindAuditAsync(Ctx.Tenant, [recorded.CommandId], Ct));
        Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);

        var entries = (await pg.ReadJournalAsync(Ct)).Where(e => e.CommandId == recorded.CommandId).ToArray();
        Assert.NotEmpty(entries);
        Assert.All(entries, e => Assert.Equal(Nov(30), e.Entry.PostingDate));
        var net = Sorted(entries.SelectMany(e => e.Entry.Lines.Where(l => l.Ledger is null))
            .GroupBy(l => l.Account)
            .Select(g => (g.Key, g.Sum(l => l.Amount.Amount), (string?)null, (string?)null))
            .Where(x => x.Item2 != 0m));
        Assert.Equal(
            Sorted([L(MaterialUsage, 8.00m), L(MaterialCost, 2.00m), L(LabourRate, 11.00m), L(LabourEfficiency, 30.00m), L(MachineEfficiency, 25.00m), L(OverheadVariance, 10.63m), L(Wip, -86.63m)]),
            net);
    }

    [Fact]
    public async Task MF286_the_hosted_pass_settles_November_once_it_has_ended_in_the_companys_time_zone()
    {
        // [SCENARIO] MF286 (21:30Z: nothing; 22:30Z: November as MF87)
        Assert.Equal(TimeSpan.FromMinutes(15), ManufacturingServer.DefaultPeriodEndPassInterval);
        Assert.Equal("ProductionCosting:PeriodEndPassInterval", ManufacturingServer.PeriodEndPassIntervalKey);
        var (pg, database, order) = await GivenAsync();
        var clock = new MovableTime(Before);
        using var host = Host(pg, database, clock, TimeSpan.FromMilliseconds(200));
        await host.StartAsync(Ct);
        try
        {
            // 23:30 in Tallinn: November has not ended; several passes run (at startup and every 200 ms).
            await Task.Delay(Quiet, Ct);
            Assert.Empty(await SettledAsync(pg));

            clock.Now = After;
            var recorded = await WaitForSettlementAsync(pg);

            await AssertNovemberSettledAsMf87Async(pg, order, recorded);
            // Later passes send nothing more (the month is settled; the ids are derived).
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            Assert.Single(await SettledAsync(pg));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task MF286_with_the_interval_zero_the_service_runs_no_pass_at_either_time()
    {
        // [SCENARIO] MF286 (ProductionCosting:PeriodEndPassInterval = 0: no pass at all, not even at startup)
        var (pg, database, order) = await GivenAsync();
        var clock = new MovableTime(Before);
        using var host = Host(pg, database, clock, TimeSpan.Zero);
        await host.StartAsync(Ct);
        try
        {
            await Task.Delay(Quiet, Ct);
            clock.Now = After;

            // The service still delivers events: a 3 Dec time posting is costed by the hosted worker.
            var time = await OkAsync(pg, Time(order, Dec(3), Op(20, 1m)));
            var version = Assert.Single(Emitted<ProductionPosted>(time)).MovementVersion;
            var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            while (!(await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<ProductionCostApplied>().Any(a => a.OrderNo == order && a.ToVersion >= version))
            {
                Assert.True(DateTimeOffset.UtcNow < until, "The hosted production costing worker did not cost the 3 Dec posting within 15 s.");
                await Task.Delay(50, Ct);
            }

            await Task.Delay(Quiet, Ct);
            Assert.Empty(await SettledAsync(pg));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task MF286_after_a_restart_the_pass_still_finds_the_company_from_the_pending_index()
    {
        // [SCENARIO] MF286 (after a restart of the host the pass still finds the company)
        var (pg, database, order) = await GivenAsync();
        var clock = new MovableTime(Before);
        using (var first = Host(pg, database, clock, TimeSpan.FromMilliseconds(200)))
        {
            await first.StartAsync(Ct);
            await Task.Delay(Quiet, Ct); // the first host catches up with the log; November has not ended
            await first.StopAsync(Ct);
        }

        Assert.Empty(await SettledAsync(pg));
        clock.Now = After;
        using var second = Host(pg, database, clock, TimeSpan.FromMilliseconds(200));
        await second.StartAsync(Ct);
        try
        {
            // One event of another company of the same tenant tells the new service the tenant (no TenancyGuard here).
            var other = new CompanyId(Guid.NewGuid());
            await OkAsync(pg, new CreateCompany(Id(), other.Value, "Other OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1), TimeZone: "Europe/Tallinn"), Ctx with { Company = other });

            var recorded = await WaitForSettlementAsync(pg);

            await AssertNovemberSettledAsMf87Async(pg, order, recorded);
        }
        finally
        {
            await second.StopAsync(Ct);
        }
    }
}
