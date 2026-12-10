using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §10 on the PostgreSQL kernel (#286, J72–J74; needs Docker). A command is held between deciding (phase 1)
/// and committing (phase 2) while another commits (<see cref="KernelTestHooks.BetweenPhases"/>), so the interleaving is
/// certain rather than left to timing. Recording time on a project must not change anything billing, WIP, approval or
/// another recording read: the held command commits on its first attempt (<see cref="PostgresKernel.Reruns"/> unchanged).
/// </summary>
public sealed class ProjectEntryIndexPostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    private static readonly DateOnly Nov6 = new(2026, 11, 6);

    /// <summary>Runs <see cref="Between"/> once, between the phases of the first attempt of the plan <see cref="PlanId"/>.</summary>
    private sealed class Interleave
    {
        public Guid PlanId { get; set; }

        public Func<CancellationToken, Task>? Between { get; set; }

        public Task Run(CommandPlan plan, int attempt, CancellationToken cancellationToken) =>
            plan.PlanId == PlanId && attempt == 0 && Between is { } between ? between(cancellationToken) : Task.CompletedTask;
    }

    /// <summary>Company, pack, C, STANDARD, R1, R2, WEB-1, the month recorded, approved (all or all but E3) and the WIP setup.</summary>
    private static Command[] Givens(bool approveE3 = true) =>
    [
        .. Resources(),
        NewWeb1(),
        .. RecordMonth(),
        approveE3 ? ApproveMonth() : Approve(E1, X1, E2, E4),
        .. WipSetup(),
    ];

    private async Task<PostgresKernel> NewKernelAsync(Interleave interleave, bool approveE3 = true)
    {
        var pg = await PostgresKernel.CreateAsync(
            await postgres.CreateDatabaseAsync(),
            AllModules(),
            new PostgresKernelOptions { Hooks = new KernelTestHooks { BetweenPhases = interleave.Run } },
            Ct);
        foreach (var command in Givens(approveE3))
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(given.Errors)}");
        }

        return pg;
    }

    /// <summary>Executes <paramref name="held"/>; <paramref name="between"/> commits after it decided and before it commits.</summary>
    private static async Task<(ExecutionResult Held, ExecutionResult Between, long Reruns)> InterleavedAsync(PostgresKernel pg, Interleave interleave, Command held, Command between)
    {
        var plan = CommandPlan.Of(held);
        ExecutionResult? betweenResult = null;
        interleave.PlanId = plan.PlanId;
        interleave.Between = async ct => betweenResult = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(between), ct);
        var reruns = pg.Reruns;

        var heldResult = await pg.ExecuteAsync(TestContexts.Default, plan, Ct);

        Assert.NotNull(betweenResult); // the hook ran: the interleaving really happened
        Assert.True(betweenResult.Committed && betweenResult.Succeeded, $"The command between the phases must commit: {Json(betweenResult.Errors)}");
        Assert.True(heldResult.Committed && heldResult.Succeeded, $"The held command must commit: {Json(heldResult.Errors)}");
        return (heldResult, betweenResult, pg.Reruns - reruns);
    }

    private static async Task<TState?> StateAsync<TState>(PostgresKernel pg, StreamId stream)
        where TState : class =>
        (TState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, stream, Ct))?.State;

    private static RecordProjectTime NewTime(Guid resource, decimal hours, string description) =>
        Time(Guid.NewGuid(), resource, Dev, Nov6, hours, description);

    [Fact]
    public async Task J72_two_people_recording_time_on_the_same_project_task_and_day_both_commit_on_the_first_attempt()
    {
        var interleave = new Interleave();
        await using var pg = await NewKernelAsync(interleave);
        var mine = NewTime(R2, 4m, "Payment page");
        var theirs = NewTime(R1, 3m, "Payment page review");

        var (_, _, reruns) = await InterleavedAsync(pg, interleave, mine, theirs);

        Assert.Equal(0L, reruns);
        Assert.Equal(ProjectEntryStatus.Submitted, (await StateAsync<ProjectEntryState>(pg, ProjectStreams.Entry(Company, mine.EntryId)))?.Status);
        Assert.Equal(ProjectEntryStatus.Submitted, (await StateAsync<ProjectEntryState>(pg, ProjectStreams.Entry(Company, theirs.EntryId)))?.Status);
        // Both recordings are in the position (the month itself is all approved, so nothing else is submitted).
        Assert.Equal(7m, (await StateAsync<ProjectPosition>(pg, ProjectStreams.Position(Company, Web1)))?.SubmittedHours);
    }

    [Fact]
    public async Task J72_twenty_recordings_on_one_project_in_parallel_never_rerun()
    {
        await using var pg = await NewKernelAsync(new Interleave());
        var commands = Enumerable.Range(0, 10)
            .SelectMany(d => new[]
            {
                Time(Guid.NewGuid(), R1, Dev, new DateOnly(2026, 11, 9).AddDays(d), 1.5m, "Parallel work"),
                Time(Guid.NewGuid(), R2, Dev, new DateOnly(2026, 11, 9).AddDays(d), 2m, "Parallel work"),
            })
            .ToArray();
        var reruns = pg.Reruns;

        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var racers = commands.Select(c => Task.Run(
            async () =>
            {
                await start.Task;
                return await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct);
            },
            Ct)).ToArray();
        start.SetResult();
        var results = await Task.WhenAll(racers);

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        Assert.Equal(0L, pg.Reruns - reruns);
        Assert.Equal(35m, (await StateAsync<ProjectPosition>(pg, ProjectStreams.Position(Company, Web1)))?.SubmittedHours);
    }

    [Fact]
    public async Task J73_billing_commits_on_the_first_attempt_while_someone_records_time_on_the_project()
    {
        var interleave = new Interleave();
        await using var pg = await NewKernelAsync(interleave);
        var recorded = NewTime(R1, 2m, "Code review");

        var (bill, _, reruns) = await InterleavedAsync(pg, interleave, InvoiceTm(Nov30, Nov30), recorded);

        Assert.Equal(0L, reruns);
        var invoiced = Assert.Single(Events<ProjectInvoiced>(bill));
        Assert.Equal(("SI-1", 1529.65m), (invoiced.InvoiceNo, invoiced.Net));
        Assert.Equal(new[] { E1, X1, E2, E3 }.Order(), invoiced.EntryIds.Order());
        var entry = await StateAsync<ProjectEntryState>(pg, ProjectStreams.Entry(Company, recorded.EntryId));
        Assert.Equal((ProjectEntryStatus.Submitted, (string?)null), (entry?.Status, entry?.InvoiceNo));
        Assert.Empty((await StateAsync<ProjectUnbilledEntries>(pg, ProjectStreams.Unbilled(Company, Web1)))?.Entries ?? []);
        Assert.NotNull(await StateAsync<ProjectUnbilledEntries>(pg, ProjectStreams.Unbilled(Company, Web1)));
    }

    [Fact]
    public async Task J73_recording_commits_on_the_first_attempt_while_the_project_is_billed()
    {
        var interleave = new Interleave();
        await using var pg = await NewKernelAsync(interleave);
        var recorded = NewTime(R2, 5m, "Search");

        var (_, bill, reruns) = await InterleavedAsync(pg, interleave, recorded, InvoiceTm(Nov30, Nov30));

        Assert.Equal(0L, reruns);
        Assert.Equal(new[] { E1, X1, E2, E3 }.Order(), Assert.Single(Events<ProjectInvoiced>(bill)).EntryIds.Order());
        Assert.Equal(5m, (await StateAsync<ProjectPosition>(pg, ProjectStreams.Position(Company, Web1)))?.SubmittedHours);
    }

    [Fact]
    public async Task J73_a_WIP_posting_commits_on_the_first_attempt_while_someone_records_time_on_the_project()
    {
        var interleave = new Interleave();
        await using var pg = await NewKernelAsync(interleave);

        var (wip, _, reruns) = await InterleavedAsync(pg, interleave, Wip(Nov30), NewTime(R1, 2m, "Code review"));

        Assert.Equal(0L, reruns);
        Assert.Equal(new ProjectWipPosted(Web1, Nov30, Nov30, 1529.65m, 0m, 1529.65m), Assert.Single(Events<ProjectWipPosted>(wip)));
    }

    [Fact]
    public async Task J73_an_approval_commits_on_the_first_attempt_while_someone_records_time_on_the_project()
    {
        var interleave = new Interleave();
        await using var pg = await NewKernelAsync(interleave, approveE3: false);

        var (_, _, reruns) = await InterleavedAsync(pg, interleave, Approve(E3), NewTime(R1, 2m, "Code review"));

        Assert.Equal(0L, reruns);
        Assert.Equal(ProjectEntryStatus.Approved, (await StateAsync<ProjectEntryState>(pg, ProjectStreams.Entry(Company, E3)))?.Status);
        var unbilled = await StateAsync<ProjectUnbilledEntries>(pg, ProjectStreams.Unbilled(Company, Web1));
        Assert.Equal(new[] { E1, X1, E2, E3 }.Order(), (unbilled?.Entries ?? []).Select(e => e.EntryId).Order());
    }

    [Fact]
    public async Task J74_the_unbilled_rows_on_postgres_equal_the_in_memory_kernels()
    {
        Command[] script =
        [
            .. Givens(),
            InvoiceTm(Nov3, Nov30),            // SI-1: E1, X1, E2
            CreditMemo("SI-1", Dec2),          // E1, X1, E2 unbilled again
            new ReverseProjectEntry(Id(), E2), // E2 leaves
        ];
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in script)
        {
            Run(memory, command);
            var onPg = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(onPg.Committed && onPg.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(onPg.Errors)}");
        }

        var row = ProjectStreams.Unbilled(Company, Web1);
        var inMemory = memory.Streams().GetValueOrDefault(row);
        var stored = await pg.GetStateAsync(TestContexts.Default.Tenant, row, Ct);
        Assert.NotNull(stored);
        Assert.Equal(Json(new { inMemory.Version, inMemory.State }), Json(new { stored.Version, stored.State }));
        Assert.Equal(new[] { E1, X1, E3 }.Order(), Assert.IsType<ProjectUnbilledEntries>(stored.State).Entries.Select(e => e.EntryId).Order());
    }
}
