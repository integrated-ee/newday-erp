using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec X22 (#38): two scheduler workers, each with its own PostgreSQL kernel over one database (two app
/// servers), tick concurrently over the same occurrences. The plan ids derived from company, code and
/// occurrence make the second submission a duplicate, and the run stream refuses a second record, so each
/// occurrence's work commits once and is recorded once.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class SchedulerConcurrencyTests(PostgresServer server)
{
    private const string Code = "hourly-deposit";

    private static readonly DateTimeOffset Monday10 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task X22_two_workers_on_two_kernels_run_and_record_each_occurrence_exactly_once()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var clock = new SharedClock(Monday10);
        IModule[] modules = [new ToyModule(), new SchedulerModule()];
        await using var first = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock }, Ct);
        await using var second = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock }, Ct);
        await GivenAsync(first, new OpenAccount(Guid.NewGuid(), "A1", "A1"));
        await GivenAsync(first, new CreateSchedule(
            Guid.NewGuid(),
            Code,
            "Hourly deposit",
            [new ScheduledStep("toy.deposit", ParseJson("""{"accountNo":"A1","amount":10}"""))],
            new Recurrence("0 * * * *", "UTC")));

        var catalog = ModuleCatalog.Build(modules);
        var principals = new AllowAll();
        var runners = new[]
        {
            new ScheduleRunner(first, catalog, first, first, principals, clock),
            new ScheduleRunner(second, catalog, second, second, principals, clock),
        };

        // 20 ticks, 10 minutes apart: 10:00 to 13:10, so the 11:00, 12:00 and 13:00 occurrences fall due.
        for (var tick = 0; tick < 20; tick++)
        {
            clock.Now = Monday10.AddMinutes(10 * tick);
            await Task.WhenAll(runners.Select(r => r.RunDueAsync(Ctx.Tenant, Ct)));
        }

        var runs = (await first.ReadStreamAsync(Ctx.Tenant, Schedules.Runs(Ctx.Company, Code), Ct)).Select(e => e.Event).OfType<ScheduleRunRecorded>().ToArray();
        Assert.Equal(
            new[] { Monday10.AddHours(1), Monday10.AddHours(2), Monday10.AddHours(3) },
            runs.Select(r => r.Occurrence).ToArray());
        Assert.All(runs, r => Assert.Equal(ScheduleRunOutcome.Succeeded, r.Outcome));

        var account = await first.GetStateAsync(Ctx.Tenant, ToyModule.Account("A1"), Ct);
        Assert.Equal(30m, Assert.IsType<ToyAccount>(account?.State).Balance);

        // A restart: the two workers stop ticking; a new kernel and runner start on the same database with no
        // memory of their own. At 13:10 nothing is due again; at 14:05 the 14:00 occurrence runs once, even with
        // the restarted worker ticking twice at once.
        await using var restarted = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock }, Ct);
        var runner = new ScheduleRunner(restarted, catalog, restarted, restarted, principals, clock);

        Assert.Empty(await runner.RunDueAsync(Ctx.Tenant, Ct));
        clock.Now = Monday10.AddHours(4).AddMinutes(5);
        await Task.WhenAll(runner.RunDueAsync(Ctx.Tenant, Ct), new ScheduleRunner(restarted, catalog, restarted, restarted, principals, clock).RunDueAsync(Ctx.Tenant, Ct));

        var after = (await restarted.ReadStreamAsync(Ctx.Tenant, Schedules.Runs(Ctx.Company, Code), Ct)).Select(e => e.Event).OfType<ScheduleRunRecorded>().ToArray();
        Assert.Equal(
            new[] { Monday10.AddHours(1), Monday10.AddHours(2), Monday10.AddHours(3), Monday10.AddHours(4) },
            after.Select(r => r.Occurrence).ToArray());
        var balance = await restarted.GetStateAsync(Ctx.Tenant, ToyModule.Account("A1"), Ct);
        Assert.Equal(40m, Assert.IsType<ToyAccount>(balance?.State).Balance);
    }

    [Fact]
    public async Task X22_two_workers_after_downtime_record_the_gap_once_and_run_the_latest_occurrence_once()
    {
        // [SCENARIO] X22 with X13/X24 (decision 16): the servers were down from 10:00 to 15:05; both workers come back at
        // once. The four skipped hours are ONE Missed record (11:00 through 14:00), written once, and 15:00 runs once.
        var connectionString = await server.CreateDatabaseAsync();
        var clock = new SharedClock(Monday10);
        IModule[] modules = [new ToyModule(), new SchedulerModule()];
        await using var first = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock }, Ct);
        await using var second = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Time = clock }, Ct);
        await GivenAsync(first, new OpenAccount(Guid.NewGuid(), "A1", "A1"));
        await GivenAsync(first, new CreateSchedule(
            Guid.NewGuid(),
            Code,
            "Hourly deposit",
            [new ScheduledStep("toy.deposit", ParseJson("""{"accountNo":"A1","amount":10}"""))],
            new Recurrence("0 * * * *", "UTC")));
        var catalog = ModuleCatalog.Build(modules);
        var principals = new AllowAll();

        clock.Now = Monday10.AddHours(5).AddMinutes(5);
        await Task.WhenAll(
            new ScheduleRunner(first, catalog, first, first, principals, clock).RunDueAsync(Ctx.Tenant, Ct),
            new ScheduleRunner(second, catalog, second, second, principals, clock).RunDueAsync(Ctx.Tenant, Ct));

        var runs = (await first.ReadStreamAsync(Ctx.Tenant, Schedules.Runs(Ctx.Company, Code), Ct)).Select(e => e.Event).OfType<ScheduleRunRecorded>().ToArray();
        Assert.Equal(
            new[]
            {
                (ScheduleRunOutcome.Missed, Monday10.AddHours(1), 4, (DateTimeOffset?)Monday10.AddHours(4)),
                (ScheduleRunOutcome.Succeeded, Monday10.AddHours(5), 1, (DateTimeOffset?)null),
            },
            runs.Select(r => (r.Outcome, r.Occurrence, r.Count, r.Through)).ToArray());
        var account = await first.GetStateAsync(Ctx.Tenant, ToyModule.Account("A1"), Ct);
        Assert.Equal(10m, Assert.IsType<ToyAccount>(account?.State).Balance);
        Assert.Equal(Schedules.PlanId(Ctx.Tenant, Ctx.Company, Code, Monday10.AddHours(5)), runs[1].PlanId);
    }

    private static async Task GivenAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Succeeded, string.Join("; ", result.Errors.Select(e => e.Code)));
    }

    private static System.Text.Json.JsonElement ParseJson(string json)
    {
        using var document = System.Text.Json.JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>The clock both kernels and both runners read.</summary>
    private sealed class SharedClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowAll : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}
