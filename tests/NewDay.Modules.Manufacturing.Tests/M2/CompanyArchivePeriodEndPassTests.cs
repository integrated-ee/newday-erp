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
/// Spec docs/specs/company-archive.md CA43 (#699), the production half: the hosted <c>ProductionCostingService</c>'s
/// period-end variance pass starts on its own, so it settles November in active company B and commits nothing in archived
/// company A, although both have MO-1 of G-MO1 with variances waiting. The set-up is <c>PeriodEndPassPostgresTests</c>
/// MF286's, once per company of the same tenant; A is archived with <c>company.archive</c> by a person before the host
/// starts. PostgreSQL 17 (Testcontainers, a database per test). Needs Docker.
/// </summary>
public sealed class CompanyArchivePeriodEndPassTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CompanyId A = Company;

    private static readonly CompanyId B = new(new Guid("0d000000-0000-4000-8000-0000000007b2"));

    /// <summary>00:30 on 1 Dec in Tallinn: November has ended in both companies.</summary>
    private static readonly DateTimeOffset After = new(2026, 11, 30, 22, 30, 0, TimeSpan.Zero);

    private static CommandContext In(CompanyId company) => TestContexts.Default with { Company = company };

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, CompanyId company, Command command)
    {
        var result = await pg.ExecuteAsync(In(company), CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} in {company}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>MF286's givens in <paramref name="company"/>: Europe/Tallinn, G-STOCK, MO-1 released, consumed, timed and output.</summary>
    private static async Task GivenMo1Async(PostgresKernel pg, CompanyId company)
    {
        foreach (var command in Givens().Select(c => c is CreateCompany created ? created with { CompanyId = company.Value, TimeZone = "Europe/Tallinn" } : c).Concat(GStockM2()))
        {
            await OkAsync(pg, company, command);
        }

        var order = No(await OkAsync(pg, company, CreateOrder(T, 10m, Nov(2))), MoSeries);
        await OkAsync(pg, company, Release(order, Nov(2)));
        await OkAsync(pg, company, Consume(order, Nov(3), Comp(1, 42m), Comp(2, 160m), Comp(3, 5m, lot: "L-R1")));
        await OkAsync(pg, company, Time(order, Nov(4), Op(10, 3.5m), Op(20, 5.5m)));
        await OkAsync(pg, company, Output(order, Nov(5), 10m, lot: "T-1"));
    }

    /// <summary>Delivers the log to a costing worker and a production costing worker until nothing new is left (no pass).</summary>
    private static async Task DrainAsync(PostgresKernel pg)
    {
        var costing = new CostingWorker(pg, pg, TestContexts.Default.Tenant);
        var production = new ProductionCostingWorker(pg, pg, TestContexts.Default.Tenant);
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

    private static IHost Host(PostgresKernel pg, string database, TimeProvider time)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            [ManufacturingServer.PollIntervalKey] = "00:00:00.050",
            [ManufacturingServer.PeriodEndPassIntervalKey] = "00:00:00.200",
        });
        builder.Services.AddLogging();
        builder.Services.AddSingleton<IKernel>(pg);
        builder.Services.AddSingleton(pg.Catalog);
        builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(database));
        builder.Services.AddSingleton(time);
        ManufacturingServer.AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }

    /// <summary>The company of every production.settle-variances commit, by its audit record.</summary>
    private static async Task<CompanyId[]> SettledInAsync(PostgresKernel pg)
    {
        var ids = (await pg.ReadLogAsync(Ct)).Where(e => e.Event is ProductionVariancesSettled).Select(e => e.CommandId).Distinct().ToArray();
        return ids.Length == 0 ? [] : [.. (await pg.FindAuditAsync(TestContexts.Default.Tenant, ids, Ct)).Select(a => a.Company)];
    }

    [Fact]
    public async Task CA43_the_period_end_pass_settles_November_in_B_and_commits_nothing_in_archived_A()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        await GivenMo1Async(pg, A);
        await GivenMo1Async(pg, B);
        await DrainAsync(pg);
        await OkAsync(pg, A, new ArchiveCompany(Guid.NewGuid()));
        var logBefore = (await pg.ReadLogAsync(Ct)).Count;

        using var host = Host(pg, database, new FixedTime(After));
        await host.StartAsync(Ct);
        try
        {
            var until = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
            while (!(await SettledInAsync(pg)).Contains(B))
            {
                Assert.True(DateTimeOffset.UtcNow < until, "The hosted pass settled nothing in B within 15 s.");
                await Task.Delay(50, Ct);
            }

            // Several more passes (every 200 ms) that would reach A.
            await Task.Delay(TimeSpan.FromSeconds(2), Ct);
        }
        finally
        {
            await host.StopAsync(Ct);
        }

        Assert.Equal([B], await SettledInAsync(pg));
        var after = (await pg.ReadLogAsync(Ct)).Skip(logBefore).Select(e => e.CommandId).Distinct().ToArray();
        var companies = after.Length == 0 ? [] : (await pg.FindAuditAsync(TestContexts.Default.Tenant, after, Ct)).Select(a => a.Company).ToArray();
        Assert.DoesNotContain(A, companies);
    }

    /// <summary>A clock that always says <paramref name="now"/>; timers still run in real time.</summary>
    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
