using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class ProjectsPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec services J52 and the invariants on the PostgreSQL kernel (needs Docker): the month gives the same events, entries
/// and numbers as in memory, and two commands racing to bill the same entries cannot both bill them; the read-set check
/// reruns the loser on the new state, which then finds nothing to bill.
/// </summary>
public sealed class ProjectsPostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 30, 18, 0, 0, TimeSpan.Zero);

    // Fixed ids, so both kernels get exactly the same commands.
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 40).Select(i => new Guid($"7e000000-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Givens() =>
    [
        NewCompany(Ids[0]),
        ApplyPack(Ids[1]),
        NewCustomer() with { CommandId = Ids[2] },
        NewCalendar(commandId: Ids[3]),
        NewR1(Ids[4]),
        NewR2(Ids[5]),
        NewWeb1(commandId: Ids[6]),
        RecordE1(Ids[7]),
        RecordX1(Ids[8]),
        RecordE2(Ids[9]),
        RecordE3(Ids[10]),
        RecordE4(Ids[11]),
        new ApproveProjectEntries(Ids[12], [E1, X1, E2, E3, E4]),
        new Finance.CreateAccount(Ids[13], WipAccount, "Viitlaekumised projektidelt", Finance.AccountCategory.Asset),
        new Finance.CreateAccount(Ids[14], WipRevenueAccount, "Projektide arveldamata tulu muutus", Finance.AccountCategory.Income),
        new SetProjectPostingSetup(Ids[15], WipAccount, WipRevenueAccount),
    ];

    private static Command[] Script() =>
    [
        .. Givens(),
        Wip(Nov30, commandId: Ids[16]),                       // J54: 1529.65
        InvoiceTm(Nov30, Dec2, commandId: Ids[17]),          // J32 on 2 Dec: SI-1
        new Sales.PostSalesCreditMemo(Ids[18], "SI-1", new DateOnly(2026, 12, 3)), // J49: SC-1
        InvoiceTm(Nov30, new DateOnly(2026, 12, 4), commandId: Ids[19]), // SI-2
        Wip(Dec31, commandId: Ids[20]),                       // J56: back to 0
    ];

    private static async Task<string> PlayAsync(IKernel kernel)
    {
        var results = new List<object>();
        foreach (var command in Script())
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
            results.Add(new { Events = result.Events.Select(e => new { Stream = e.Stream.ToString(), e.Event }), result.JournalEntries, result.Numbers });
        }

        return Json(results);
    }

    [Fact]
    public async Task The_month_billing_credit_and_WIP_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(inMemory, onPostgres);
        // The comparison must not be between two empty outcomes.
        Assert.Contains("\"SI-2\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("1529.65", inMemory, StringComparison.Ordinal);

        foreach (var entry in new[] { E1, X1, E2, E3, E4 })
        {
            var row = await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Entry(Company, entry), Ct);
            Assert.Equal(Json(memory.State<ProjectEntryState>(ProjectStreams.Entry(Company, entry))), Json(row?.State));
        }

        var position = (ProjectPosition?)(await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Position(Company, Web1), Ct))?.State;
        Assert.Equal(Json(new ProjectPosition(Web1, 0m, 23.75m, 662.28m, 0m, 0m, 1529.65m, 0m)), Json(position));
    }

    [Fact]
    public async Task J52_two_billings_racing_for_the_same_month_produce_one_invoice()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenAsync(pg);

        // Both bill the whole month; they wait at a barrier so they really decide on the same state.
        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer() => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(InvoiceTm(Nov30, Nov30)), Ct);
            },
            Ct);
        var results = await Task.WhenAll(Racer(), Racer());

        var winner = Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == ProjectErrors.NothingToBill);
        Assert.Equal("SI-1", Assert.Single(winner.Numbers).Value);
        foreach (var entry in new[] { E1, X1, E2, E3 })
        {
            var state = (ProjectEntryState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Entry(Company, entry), Ct))?.State;
            Assert.Equal("SI-1", state?.InvoiceNo);
        }

        var ledger = (ProjectLedgerState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Ledger(Company, Web1), Ct))?.State;
        Assert.Equal("SI-1", Assert.Single(ledger!.Invoices).InvoiceNo);
        Assert.Null(await pg.GetStateAsync(TestContexts.Default.Tenant, Sales.SalesStreams.Invoice(Company, "SI-2"), Ct));
    }

    [Fact]
    public async Task J52_billing_named_entries_and_billing_up_to_a_date_racing_never_bill_an_entry_twice()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenAsync(pg);

        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(Command command) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            },
            Ct);
        var results = await Task.WhenAll(Racer(InvoiceTm(Nov30, Nov30, [E2])), Racer(InvoiceTm(Nov3, Nov30)));

        // Either the named E2 wins (SI-1 = E2; the other bills E1 and X1 as SI-2) or the date-based one wins (E1, X1, E2;
        // the named one is refused as already invoiced). Never E2 on two invoices.
        var invoiced = new Dictionary<Guid, string>();
        foreach (var result in results.Where(r => r.Committed))
        {
            foreach (var billed in Events<ProjectInvoiced>(result))
            {
                foreach (var entry in billed.EntryIds)
                {
                    Assert.True(invoiced.TryAdd(entry, billed.InvoiceNo), $"Entry {entry} billed twice.");
                }
            }
        }

        Assert.Equal(new[] { E1, X1, E2 }.Order(), invoiced.Keys.Order());
        var e2 = (ProjectEntryState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Entry(Company, E2), Ct))?.State;
        Assert.Equal(invoiced[E2], e2?.InvoiceNo);
    }

    [Fact]
    public async Task J52_reversing_an_entry_while_it_is_billed_either_reverses_it_or_bills_it_never_both()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenAsync(pg);

        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(Command command) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            },
            Ct);
        var results = await Task.WhenAll(Racer(InvoiceTm(Nov30, Nov30)), Racer(new ReverseProjectEntry(Id(), E1)));

        var e1 = (ProjectEntryState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, ProjectStreams.Entry(Company, E1), Ct))?.State;
        Assert.NotNull(e1);
        Assert.False(e1.Status == ProjectEntryStatus.Reversed && e1.InvoiceNo is not null, "E1 is both reversed and invoiced.");
        var bill = results[0];
        Assert.True(bill.Committed, Json(bill.Errors));
        var billedE1 = Assert.Single(Events<ProjectInvoiced>(bill)).EntryIds.Contains(E1);
        Assert.Equal(billedE1, e1.InvoiceNo == "SI-1");
        Assert.Equal(!billedE1, results[1].Committed);
    }

    private static async Task GivenAsync(PostgresKernel pg)
    {
        foreach (var command in Givens())
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(given.Errors)}");
        }
    }
}
