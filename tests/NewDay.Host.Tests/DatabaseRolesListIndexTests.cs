using System.Text.Json;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// Review of PR #271 (ADR 0015 item 4) with the deployment roles: the first-use build runs as the app role, which owns
/// no table. A catalog with a synchronous projection the database has not folded (the scheduler's run rows) and a list
/// index over it makes the app role lock <c>stream</c> and <c>event</c>, delete and write <c>stream</c> rows and record
/// <c>sync_projection</c> and <c>list_index</c>; the grants must allow all of it. Needs Docker.
/// </summary>
public sealed class DatabaseRolesListIndexTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AppPassword = "test-only-app-pw-4b17";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_app_role_folds_a_new_sync_projection_and_builds_its_list_index_on_first_use()
    {
        var db = await OwnedDatabase.CreateAsync(postgres);
        var role = OwnedDatabase.NewAppRoleName();
        await using (var owner = db.OwnerSource())
        {
            await NewDayDatabase.MigrateAsync(owner, new DatabaseAppRole(role, AppPassword), Ct);
        }

        var company = new CompanyId(Guid.NewGuid());
        var tenant = new TenantId(Guid.NewGuid());
        var occurrence = new DateTimeOffset(2026, 11, 2, 16, 0, 0, TimeSpan.Zero);
        await using var app = NpgsqlDataSource.Create(db.As(role, AppPassword, pooling: true));

        // History from before the scheduler module was installed: a schedule and a recorded run, no run rows folded.
        await using (var before = new PostgresKernel(app, ModuleCatalog.Build([new FinanceModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false }))
        {
            var seed = new CommandContext(tenant, company, new Actor("deployment-test", ActorKind.System));
            var created = await before.ExecuteAsync(seed, new CreateSchedule(
                Guid.NewGuid(),
                "nightly",
                "Nightly rates",
                [new ScheduledStep("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""))],
                new Recurrence("0 16 * * *", "UTC")), Ct);
            Assert.True(created.Committed, "Test setup: the schedule must commit; got " + KernelJson.Canonical(created.Errors));
            var recorded = await before.ExecuteAsync(
                new CommandContext(tenant, company, ScheduleRunner.SystemActor),
                new RecordScheduleRun(Guid.NewGuid(), "nightly", occurrence, ScheduleRunOutcome.Missed, null, []),
                Ct);
            Assert.True(recorded.Committed, "Test setup: the run must commit; got " + KernelJson.Canonical(recorded.Errors));
        }

        await using var kernel = new PostgresKernel(app, ModuleCatalog.Build([new FinanceModule(), new SchedulerModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false });

        var rows = await kernel.ListIndexAsync(tenant, new ListIndexRead(ScheduleReadNames.RunList, ListKeys.Company(company), 10), Ct);

        var row = Assert.IsType<ScheduleRunRow>(Assert.Single(rows).Row.State);
        Assert.Equal(("nightly", occurrence), (row.Schedule, row.Occurrence));
        Assert.Equal(1L, await OwnedDatabase.ScalarAsync(app, "SELECT count(*) FROM sync_projection WHERE category = $1", ScheduleReadNames.RunRowCategory));
        Assert.Equal(1L, await OwnedDatabase.ScalarAsync(app, "SELECT count(*) FROM list_index WHERE name = $1", ScheduleReadNames.RunList));
    }
}
