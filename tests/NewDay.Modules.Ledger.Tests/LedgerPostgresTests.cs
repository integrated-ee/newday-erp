using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class LedgerPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The month-end commands on the PostgreSQL kernel (needs Docker): the same script gives the same results as in
/// memory; concurrent journals get gapless numbers; one template for one date, and one revaluation for one date,
/// commit exactly once when two racers try at the same time (spec "Invariants").
/// </summary>
public sealed class LedgerPostgresTests(LedgerPostgres postgres) : IClassFixture<LedgerPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 12, 1, 10, 0, 0, TimeSpan.Zero);

    // Fixed ids, so both kernels get exactly the same commands.
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 30).Select(i => new Guid($"1ed9e700-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Givens() =>
    [
        NewCompany(Ids[0]),
        ApplyPack(Ids[1]),
        NewCustomer(Ids[2]),
        NewVendor(Ids[3]),
        CreateUsd(Ids[4]),
        UsdRate(Nov(1), 0.92m, Ids[5]),
        UsdRate(Nov30, 0.95m, Ids[6]),
    ];

    private static Command[] Script() =>
    [
        .. Givens(),
        SalesInvoice(commandId: Ids[7]),                                                                 // SI-1 124.00 USD
        RentAccrual(reverseOn: Dec1, commandId: Ids[8]),                                                 // GJ-1 (G11)
        new CreateRecurringJournal(Ids[9], "RENT", "Office rent", [L(Expenses, 500.00m), L(Bank, -500.00m)]),
        PostRent(Nov30, Ids[10]),                                                                        // GJ-2 (G23)
        new ReverseJournal(Ids[11], "GJ-2", Nov30),                                                       // G14
        new PostRevaluation(Ids[12], Nov30),                                                              // RV-1 (G30)
        new ReverseRevaluation(Ids[13], "RV-1"),                                                          // G41
    ];

    [Fact]
    public async Task Journals_recurring_postings_and_revaluation_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(inMemory, onPostgres);
        // The comparison must not be between two empty outcomes.
        Assert.Contains("\"RV-1\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("ledger.revaluation-reversed", inMemory, StringComparison.Ordinal);
        Assert.Contains("3.72", inMemory, StringComparison.Ordinal);

        foreach (var stream in new[] { LedgerStreams.Journal(Company, "GJ-1"), LedgerStreams.Journal(Company, "GJ-2"), LedgerStreams.Revaluation(Company, "RV-1"), LedgerStreams.RecurringJournal(Company, "RENT") })
        {
            var row = await pg.GetStateAsync(TestContexts.Default.Tenant, stream, Ct);
            Assert.NotNull(row);
            Assert.Equal(Json(memory.State<object>(stream)), Json(row.State));
        }
    }

    [Fact]
    public async Task Twenty_concurrent_journals_get_GJ_1_to_GJ_20()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenAsync(pg, NewCompany(), ApplyPack());

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(RentAccrual(amount: 1.00m)), Ct), Ct)));

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        Assert.Equal(
            Enumerable.Range(1, 20).Select(i => $"GJ-{i}").ToArray(),
            results.Select(r => Assert.Single(r.Numbers).Value).OrderBy(n => int.Parse(n[3..], System.Globalization.CultureInfo.InvariantCulture)).ToArray());
    }

    [Fact]
    public async Task Two_racers_posting_RENT_for_30_Nov_commit_once()
    {
        // [SCENARIO] G24 under concurrency: a manual run and the scheduled run of one day, at the same moment.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenAsync(pg, NewCompany(), ApplyPack(), RentTemplate());

        var results = await RaceAsync(pg, () => PostRent(Nov30));

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == LedgerErrors.RecurringAlreadyPosted);
        Assert.Null(await pg.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.Journal(Company, "GJ-2"), Ct));
    }

    [Fact]
    public async Task Two_racers_revaluing_30_Nov_commit_once()
    {
        // [SCENARIO] G40 under concurrency.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        await GivenAsync(pg, NewCompany(), ApplyPack(), NewCustomer(), CreateUsd(), UsdRate(Nov(1), 0.92m), UsdRate(Nov30, 0.95m), SalesInvoice());

        var results = await RaceAsync(pg, () => new PostRevaluation(Id(), Nov30));

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == LedgerErrors.AlreadyPosted);
        Assert.Null(await pg.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.Revaluation(Company, "RV-2"), Ct));
    }

    [Fact]
    public async Task G48_a_company_on_pack_7_without_the_ledger_module_upgrades_to_8_and_the_ledger_sees_its_history()
    {
        // [SCENARIO] G48: phase 1 is a database from before the month-end stream: no ledger module, the Estonian pack at
        // version 7 (no 3520/4520, no GJ/RV). Phase 2 opens the same database with the ledger module and upgrades.
        var database = await postgres.CreateDatabaseAsync();
        IModule[] before = [new Finance.FinanceModule(), new Sales.SalesModule(), new Purchasing.PurchasingModule(), new Payments.PaymentsModule(), new Payments.PurchasePaymentsModule(), new Localization.EU.EuLocalizationModule(), new Localization.EE.EstonianLocalizationModule(), new PackVersion7Module()];
        await using (var old = await PostgresKernel.CreateAsync(database, before, cancellationToken: Ct))
        {
            await GivenAsync(old, NewCompany(), ApplyPack(), NewCustomer(), CreateUsd(), UsdRate(Nov(1), 0.92m), UsdRate(Nov30, 0.95m), SalesInvoice(),
                new Finance.CreateCustomerPostingGroup(Id(), "EXPORT2", "Export customers 2", OtherReceivables));
            Assert.Null(await old.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.Setup(Company), Ct));
        }

        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), cancellationToken: Ct);
        await GivenAsync(pg, ApplyPack());

        var setup = await pg.GetStateAsync(TestContexts.Default.Tenant, LedgerStreams.Setup(Company), Ct);
        // Year-end close YE3 (#71): the setup the ledger slot gives a company without one also names 2990 (pack 19).
        Assert.Equal(new LedgerSetupState(UnrealizedGains, UnrealizedLosses, "2990"), setup?.State);

        var journal = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(RentAccrual()), Ct);
        Assert.True(journal.Succeeded, Json(journal.Errors));
        Assert.Equal("GJ-1", Assert.Single(journal.Numbers).Value);

        // Rows built from the event log written before the module existed: EXPORT2's account and SI-1.
        var control = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Journal(OtherReceivables, Bank, 10.00m)), Ct);
        Assert.Contains(control.Errors, e => e.Code == LedgerErrors.ControlAccount);

        var revaluation = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new PostRevaluation(Id(), Nov30)), Ct);
        Assert.True(revaluation.Succeeded, Json(revaluation.Errors));
        Assert.Equal(new[] { (Receivables, 3.72m), (UnrealizedGains, -3.72m) }, AccountsAndAmounts(revaluation.JournalEntries[0]));
    }

    /// <summary>Answers the Estonian pack code with version 7's content: version 8 without 3520, 4520 and the series GJ and RV.</summary>
    private sealed class PackVersion7Module : IModule
    {
        private static readonly string[] NewInVersion8 = ["account:3520", "account:4520", "number-series:GJ", "number-series:RV"];

        public string Name => "test-pack-7";

        public void Register(IModuleBuilder builder) => builder.Provide(Finance.SetupPacks.Content, new Pack());

        private sealed class Pack : IChainedProvider<Finance.SetupPackRequest, Finance.SetupPack?>
        {
            public Finance.SetupPack? Provide(Finance.SetupPackRequest request, Finance.SetupPack? previous, IReadContext reads) =>
                request.PackCode == Localization.EE.EstonianLocalizationModule.PackCode && previous is { } current
                    ? new Finance.SetupPack(current.Code, 7, current.Country, [.. current.Steps.Where(s => !NewInVersion8.Contains(s.Key, StringComparer.Ordinal))])
                    : previous;
        }
    }

    /// <summary>Two commands wait at a barrier and are released together, so they really decide on the same state.</summary>
    private static async Task<ExecutionResult[]> RaceAsync(PostgresKernel kernel, Func<Command> command)
    {
        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(Command c) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct);
            },
            Ct);
        return await Task.WhenAll(Racer(command()), Racer(command()));
    }

    private static async Task GivenAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }
    }

    private static async Task<string> PlayAsync(IKernel kernel)
    {
        var steps = new List<object>();
        foreach (var command in Script())
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
            steps.Add(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
        }

        return Json(steps);
    }
}
