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
using static NewDay.Modules.Manufacturing.Tests.FixedOverheadPassKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md MF315 and the host half of MF311 (#601, decision 95, "Which companies" and "Not a company
/// choice"): the hosted <c>ProductionCostingService</c> on PostgreSQL 17 (Testcontainers, a database per test) with the
/// host's <see cref="TimeProvider"/> and the company in Europe/Tallinn, registered as the server registers it
/// (<c>ManufacturingServer.AddServices</c>), as <c>PeriodEndPassPostgresTests</c> (MF286) does. The givens are drained by
/// a costing worker and a production costing worker before a host starts. Needs Docker.
/// <para>
/// The test host has no <c>TenancyGuard</c>, so the service learns the tenant from the events it handles (as in MF286's
/// restart case): MF315 commits one command of another company of the same tenant after the restart, so the service can
/// find MF305's company only through its <c>production-overhead-hours-directory</c> in the store. That company has no
/// standard order, so it has no <c>production-variance-pending</c> entry.
/// </para>
/// </summary>
public sealed class FixedOverheadPassPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>23:00 on 31 Dec in Tallinn.</summary>
    private static readonly DateTimeOffset Before = new(2026, 12, 31, 21, 0, 0, TimeSpan.Zero);

    /// <summary>00:30 on 1 Jan in Tallinn (still 31 Dec in UTC).</summary>
    private static readonly DateTimeOffset After = new(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);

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

    private static async Task<string> KOrderAsync(PostgresKernel pg, decimal quantity, DateOnly date, decimal hours)
    {
        var order = No(await OkAsync(pg, CreateOrder(K, quantity, date)), MoSeries);
        await OkAsync(pg, Release(order, date));
        await OkAsync(pg, Time(order, date, Op(10, hours)));
        return order;
    }

    /// <summary>
    /// MF305's givens in Europe/Tallinn (OH-CNC `fixed`; MO-90 60 h with its output, MO-91 65 h; 4300 2,000.00 in December),
    /// with G-MO1's MO-1 first when <paramref name="withMo1"/> (MF311), both workers drained.
    /// </summary>
    private async Task<(PostgresKernel Kernel, string Database, string Mo90, string Mo91, string? Mo1)> GivenAsync(bool withMo1)
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        Command[] more = [FixedOhCnc(), .. KWithCnc()];
        foreach (var command in Givens().Select(c => c is CreateCompany company ? company with { TimeZone = "Europe/Tallinn" } : c).Concat(GStockM2()).Concat(more))
        {
            await OkAsync(pg, command);
        }

        string? mo1 = null;
        if (withMo1)
        {
            mo1 = No(await OkAsync(pg, CreateOrder(T, 10m, Nov(2))), MoSeries);
            await OkAsync(pg, Release(mo1, Nov(2)));
            await OkAsync(pg, Consume(mo1, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
            await OkAsync(pg, Time(mo1, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
            await OkAsync(pg, Output(mo1, Nov(5), 10m, lot: "T-1"));
        }

        var mo90 = await KOrderAsync(pg, 10m, Dec(5), 60m);
        var mo91 = await KOrderAsync(pg, 12m, Dec(6), 65m);
        await OkAsync(pg, Output(mo90, Dec(20), 10m));
        await OkAsync(pg, Expense(Dec(15), 2000.00m));
        await DrainAsync(pg);
        return (pg, database, mo90, mo91, mo1);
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
    private static IHost Host(PostgresKernel pg, string database, TimeProvider time, TimeSpan passInterval)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ManufacturingServer.PollIntervalKey] = "00:00:00.050",
            [ManufacturingServer.PeriodEndPassIntervalKey] = passInterval.ToString("c"),
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(pg);
        builder.Services.AddSingleton(pg.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        builder.Services.AddSingleton(time);
        ManufacturingServer.AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }

    private static async Task<RecordedEvent[]> FixedSettledAsync(PostgresKernel pg) =>
        [.. (await pg.ReadLogAsync(Ct)).Where(e => e.Event is FixedOverheadSettled)];

    private static async Task<RecordedEvent> WaitForFixedSettlementAsync(PostgresKernel pg)
    {
        var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (true)
        {
            var found = (await FixedSettledAsync(pg)).FirstOrDefault();
            if (found is not null)
            {
                return found;
            }

            Assert.True(DateTimeOffset.UtcNow < until, "The hosted production costing service sent no production.settle-fixed-overhead within 15 s.");
            await Task.Delay(50, Ct);
        }
    }

    private static decimal Sum(IEnumerable<PostedJournalEntry> entries, Func<JournalLine, bool> line) =>
        entries.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && line(l)).Sum(l => l.Amount.Amount);

    [Fact]
    public async Task MF315_after_a_restart_the_hosted_pass_finds_a_company_with_only_fixed_overhead_from_the_hours_directory()
    {
        // [SCENARIO] MF315
        var (pg, database, mo90, mo91, _) = await GivenAsync(withMo1: false);
        var clock = new MovableTime(Before);
        using (var first = Host(pg, database, clock, TimeSpan.FromMilliseconds(200)))
        {
            await first.StartAsync(Ct);
            await Task.Delay(Quiet, Ct); // the first host catches up with the log; December has not ended in Tallinn
            await first.StopAsync(Ct);
        }

        Assert.Empty(await FixedSettledAsync(pg));
        clock.Now = After;
        using var second = Host(pg, database, clock, TimeSpan.FromMilliseconds(200));
        await second.StartAsync(Ct);
        try
        {
            // One event of another company of the same tenant tells the new service the tenant (no TenancyGuard here).
            var other = new CompanyId(Guid.NewGuid());
            await OkAsync(pg, new CreateCompany(Id(), other.Value, "Other OÜ", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1), TimeZone: "Europe/Tallinn"), Ctx with { Company = other });

            var recorded = await WaitForFixedSettlementAsync(pg);

            // December settled as MF305: the derived id, the worker's actor, MF243's entry dated 31 Dec.
            var expected = ProductionCostingWorker.SettlementCommandId(Ctx.Tenant, Company, OhCnc, Dec1, 125m, 2000m, 0);
            Assert.Equal(expected, recorded.CommandId);
            var settled = Assert.IsType<FixedOverheadSettled>(recorded.Event);
            Assert.Equal((OhCnc, Dec1, 125m, 2000.00m, 2000.00m, 500.00m), (settled.RuleCode, settled.Period, settled.Hours, settled.ActualFixedOverhead, settled.Absorbed, settled.Excess));
            Assert.Equal(new[] { (mo90, 240.00m), (mo91, 260.00m) }, settled.Reductions.Select(r => (r.OrderNo, r.Amount)).ToArray());
            var audit = Assert.Single(await pg.FindAuditAsync(Ctx.Tenant, [recorded.CommandId], Ct));
            Assert.Equal(ProductionCostingWorker.Actor, audit.Actor);

            var entries = (await pg.ReadJournalAsync(Ct)).Where(e => e.CommandId == recorded.CommandId).ToArray();
            Assert.NotEmpty(entries);
            Assert.All(entries, e => Assert.Equal(Dec(31), e.Entry.PostingDate));
            Assert.Equal(-240.00m, Sum(entries, l => l.Account == Wip && l.CostObject == ProductionRef(mo90)));
            Assert.Equal(-260.00m, Sum(entries, l => l.Account == Wip && l.CostObject == ProductionRef(mo91)));
            Assert.Equal(500.00m, Sum(entries, l => l.Account == OverheadAbsorption));
            Assert.Equal(0m, Sum(entries, _ => true));

            // Later passes send nothing more (settled on the current hours).
            await Task.Delay(TimeSpan.FromSeconds(1), Ct);
            Assert.Single(await FixedSettledAsync(pg));
        }
        finally
        {
            await second.StopAsync(Ct);
        }
    }

    [Fact]
    public async Task MF311_with_the_interval_zero_the_host_sends_nothing_and_December_stays_blocked()
    {
        // [SCENARIO] MF311 (the host with ProductionCosting:PeriodEndPassInterval = 0; the worker without Explain is FixedOverheadPassTests)
        var (pg, database, _, mo91, mo1) = await GivenAsync(withMo1: true);
        Assert.NotNull(mo1);
        var clock = new MovableTime(After);
        using var host = Host(pg, database, clock, TimeSpan.Zero);
        await host.StartAsync(Ct);
        try
        {
            await Task.Delay(Quiet, Ct);

            // The service still delivers events: a 2 Jan time posting on MO-91 is costed by the hosted worker.
            var time = await OkAsync(pg, Time(mo91, Jan(2), Op(10, 1m)));
            var version = Assert.Single(Emitted<ProductionPosted>(time)).MovementVersion;
            var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            while (!(await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<ProductionCostApplied>().Any(a => a.OrderNo == mo91 && a.ToVersion >= version))
            {
                Assert.True(DateTimeOffset.UtcNow < until, "The hosted production costing worker did not cost the 2 Jan posting within 15 s.");
                await Task.Delay(50, Ct);
            }

            await Task.Delay(Quiet, Ct);
            var log = await pg.ReadLogAsync(Ct);
            Assert.DoesNotContain(log, e => e.Event is FixedOverheadSettled);
            Assert.DoesNotContain(log, e => e.Event is ProductionVariancesSettled);

            var close = await pg.SimulateAsync(Ctx, CommandPlan.Of(new ClosePeriod(Id(), Dec1)), Ct);
            Assert.False(close.Committed);
            Assert.Equal(PeriodErrorCodes.CloseBlocked, close.Errors[0].Code);
            var blocker = Assert.Single(close.Errors, e => e.Code == "production.overhead-unsettled" && Arg(e, "period") == "2026-12");
            Assert.Equal(OhCnc, Arg(blocker, "rule"));
        }
        finally
        {
            await host.StopAsync(Ct);
        }
    }
}
