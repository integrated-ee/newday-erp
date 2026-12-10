using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class BankPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// The bank module on the PostgreSQL kernel (needs Docker): the same commands give the same events and states as in
/// memory, and the one-time rules hold when two commands race - a statement is imported once, an entry is matched
/// once, a payment goes into one live file - because the losing command is rerun on the new state and refused.
/// </summary>
public sealed class BankPostgresTests(BankPostgres postgres) : IClassFixture<BankPostgres>
{
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 40).Select(i => new Guid($"9b7e0000-0000-4000-8000-{i:D12}"))];

    private static readonly Guid FileId = new("6f1e0000-0000-4000-8000-0000000000b1");

    /// <summary>A fixed script: company, pack, LHV, C, V (A confirmed by two people), SI-1, SI-2, PI-1, PM-1, S1, B30, a link, a file.</summary>
    private static (CommandContext Context, Command Command)[] Script(DateTimeOffset signedInAt)
    {
        var p = P with { SignedInAt = signedInAt };
        var q = Q with { SignedInAt = signedInAt };
        var r = R with { SignedInAt = signedInAt };
        return
        [
            (p, new Finance.CreateCompany(Ids[0], Company.Value, CompanyName, "12345678", Eur, "EE", new DateOnly(2026, 1, 1))),
            (p, new Finance.ApplyCountryPack(Ids[1], Localization.EE.EstonianLocalizationModule.PackCode)),
            (p, new CreateBankAccount(Ids[2], Lhv, LhvName, LhvIban, BankGl, null, LhvBic)),
            (p, new Sales.CreateCustomer(Ids[3], CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)),
            (q, new CreateVendor(Ids[4], VendorV, VendorName, Localization.EE.EstonianPostingGroups.Domestic, 14, BankAccounts: [new VendorBankAccount(IbanA, BicA)], VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic)),
            (p, new SetVendorCallbackPhone(Ids[5], VendorV, CallbackPhoneAsTyped)),
            (p, new RecordVendorBankAccountCallback(Ids[6], VendorV, 1, CallbackPhone, new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero), CallbackOutcome.Confirmed)),
            (r, new ConfirmVendorBankAccountChange(Ids[7], VendorV, 1)),
            (p, new Sales.PostSalesInvoice(Ids[8], CustomerC, Nov5, [Line(3m, 100.00m), Line(1m, 50.00m, "Travel")])),
            (p, new Sales.PostSalesInvoice(Ids[9], CustomerC, Nov5, [Line(1m, 100.00m)])),
            (p, new PostPurchaseInvoice(Ids[10], VendorV, "A-1001", Nov5, Nov5, [new PurchaseLine("Goods", 1m, 1000.00m, Purchases, Localization.EE.EstonianTaxCategories.Exempt)])),
            (p, new Payments.RecordMadePayment(Ids[11], VendorV, Nov20, BankGl, 1000.00m, Applications: [Apply("PI-1")])),
            (p, S1(Ids[12])),
            (p, new Payments.RecordReceivedPayment(Ids[13], CustomerC, Nov10, BankGl, 434.00m, Reference: "13", Applications: [Apply("SI-1")], BankEntryId: E1)),
            (p, new MatchBankEntryToPayment(Ids[14], E3, "PM-1")),
            (p, new CreatePaymentFile(Ids[15], FileId, Lhv, Nov20, [new PaymentFileLine("PM-1")])),
        ];
    }

    private static async Task<string> PlayAsync(IKernel kernel, DateTimeOffset signedInAt)
    {
        var outcomes = new List<object>();
        foreach (var (context, command) in Script(signedInAt))
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{command.GetType().Name}: {Json(result.Errors)}");
            outcomes.Add(new { events = result.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray(), result.JournalEntries, result.Numbers });
        }

        return Json(outcomes);
    }

    [Fact]
    public async Task Import_matching_and_payment_files_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory, clock.Now);
        var onPostgres = await PlayAsync(pg, clock.Now);

        Assert.Equal(inMemory, onPostgres);
        Assert.Contains("bank.payment-file-created", inMemory, StringComparison.Ordinal);
        Assert.Contains("bank.entry-matched", inMemory, StringComparison.Ordinal);
        foreach (var entry in new[] { E1, E2, E3, E4 })
        {
            var row = await pg.GetStateAsync(Tenant, BankStreams.Entry(Company, entry), Ct);
            Assert.Equal(Json(memory.State<BankEntryState>(BankStreams.Entry(Company, entry))), Json(row?.State));
        }
    }

    [Fact]
    public async Task Step_up_is_checked_on_postgres_too()
    {
        // [SCENARIO] B60 on the PostgreSQL kernel: its clock, not the caller's, decides.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var (context, command) in Script(clock.Now).Take(12))
        {
            Assert.True((await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct)).Succeeded);
        }

        var stale = await pg.ExecuteAsync(P with { SignedInAt = clock.Now.AddMinutes(-16) }, CommandPlan.Of(new CreatePaymentFile(Id(), FileId, Lhv, Nov20, [new PaymentFileLine("PM-1")])), Ct);

        Assert.False(stale.Committed);
        Assert.Contains(stale.Errors, e => e.Code == KernelErrorCodes.RecentSignInRequired);
    }

    private async Task<PostgresKernel> SeededAsync(int steps, FixedClock clock)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var (context, command) in Script(clock.Now).Take(steps))
        {
            var result = await pg.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{command.GetType().Name}: {Json(result.Errors)}");
        }

        return pg;
    }

    private static async Task<ExecutionResult[]> RaceAsync(PostgresKernel kernel, CommandContext context, Command first, Command second)
    {
        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(Command command) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            },
            Ct);
        return await Task.WhenAll(Racer(first), Racer(second));
    }

    [Fact]
    public async Task Two_imports_of_the_same_statement_racing_import_it_once()
    {
        // [INVARIANT] A statement id is imported at most once per bank account, also under concurrency: two uploads of
        // the same statement (two command ids).
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var pg = await SeededAsync(12, clock);

        var results = await RaceAsync(pg, P with { SignedInAt = clock.Now }, S1(), S1());

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == BankErrors.StatementDuplicate);
    }

    [Fact]
    public async Task Two_payments_racing_for_the_same_entry_match_it_once()
    {
        // [INVARIANT] An entry is matched to at most one payment, also under concurrency: one PR is recorded, the other refused.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var pg = await SeededAsync(13, clock);
        Payments.RecordReceivedPayment Confirm() => new(Id(), CustomerC, Nov10, BankGl, 434.00m, Reference: "13", BankEntryId: E1);

        var results = await RaceAsync(pg, P with { SignedInAt = clock.Now }, Confirm(), Confirm());

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == BankErrors.EntryNotOpen);
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, Payments.PaymentNumberSeries.Received, Ct));
    }

    [Fact]
    public async Task Two_payment_files_racing_for_the_same_payment_take_it_once()
    {
        // [INVARIANT] A payment is in at most one live file, also under concurrency.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        await using var pg = await SeededAsync(12, clock);
        CreatePaymentFile File() => new(Id(), Guid.NewGuid(), Lhv, Nov20, [new PaymentFileLine("PM-1")]);

        var results = await RaceAsync(pg, P with { SignedInAt = clock.Now }, File(), File());

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == BankErrors.FilePaymentInFile);
    }

    // --- the uncleared row under concurrency (ADR 0030, #403) --------------------------------------------------------

    private static Guid UnclearedId(int wave, int i) => new($"0b0b0000-0000-4000-8000-{wave:D4}{i:D8}");

    private static async Task<ExecutionResult[]> InParallelAsync(PostgresKernel pg, CommandContext context, IReadOnlyList<Command> commands)
    {
        using var barrier = new Barrier(commands.Count);
        return await Task.WhenAll(commands.Select(command => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            },
            Ct)));
    }

    /// <summary>
    /// The live <c>bank.account-uncleared</c> row on PostgreSQL equals the row rebuilt from the log, the in-memory
    /// kernel's row after the same commands one by one, and the open counts worked out by hand.
    /// </summary>
    private static async Task AssertUnclearedAsync(PostgresKernel pg, InMemoryKernel memory, string wave, int lhvOpen, int sebOpen)
    {
        var row = BankAccountFigures.Uncleared(Company);
        var live = await pg.GetStateAsync(Tenant, row, Ct);
        var rebuilt = KernelRebuild.SyncProjectionRows(pg.Catalog, await pg.ReadLogAsync(Ct), [BankAccountFigures.UnclearedCategory]);
        var expected = rebuilt.GetValueOrDefault(row);

        Assert.Equal(Json(new { expected.State, expected.Version }), Json(new { live?.State, Version = live?.Version ?? 0 }));
        Assert.Equal(Json(memory.Streams().GetValueOrDefault(row).State), Json(live?.State));
        var counts = (live?.State as BankUnclearedState)?.Accounts ?? [];
        Assert.Equal(
            (wave, lhvOpen, sebOpen),
            (wave, counts.SingleOrDefault(a => a.BankAccount == Lhv)?.Count ?? 0, counts.SingleOrDefault(a => a.BankAccount == "SEB")?.Count ?? 0));
    }

    [Fact]
    public async Task Parallel_matches_postings_unmatches_and_reversals_on_two_bank_accounts_keep_the_uncleared_row_exact()
    {
        // [INVARIANT] ADR 0030: bank.account-uncleared is one row per company that every command changing a bank entry
        // folds into. Statements of six lines on LHV and SEB; eight matches and four postings commit at the same time,
        // then four unmatches race two posting reversals. After each wave the live row is the row rebuilt from the log
        // (no lost update), the in-memory kernel's row, and the open counts by hand.
        var p = P with { SignedInAt = DateTimeOffset.UtcNow };
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);

        // Credits 11.00..16.00 on each account; the first four of each are received payments PR-1..PR-8 (LHV's first).
        BankStatementLine[] Lines(string prefix) => [.. Enumerable.Range(1, 6).Select(i => Credit(10.00m + i, bankRef: $"{prefix}{i}", iban: null))];
        var lhvLines = Lines("L");
        var sebLines = Lines("S");
        Command[] setup =
        [
            new Finance.CreateCompany(UnclearedId(0, 1), Company.Value, CompanyName, "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
            new Finance.ApplyCountryPack(UnclearedId(0, 2), Localization.EE.EstonianLocalizationModule.PackCode),
            new CreateBankAccount(UnclearedId(0, 3), Lhv, LhvName, LhvIban, BankGl, null, LhvBic),
            new Finance.CreateAccount(UnclearedId(0, 4), SecondBank, "Pank SEB", Finance.AccountCategory.Asset),
            new CreateBankAccount(UnclearedId(0, 5), "SEB", "SEB", SebIban, SecondBank, null, null),
            new Sales.CreateCustomer(UnclearedId(0, 6), CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
            .. Enumerable.Range(1, 4).Select(i => (Command)new Payments.RecordReceivedPayment(UnclearedId(1, i), CustomerC, Nov10, BankGl, 10.00m + i)),
            .. Enumerable.Range(1, 4).Select(i => (Command)new Payments.RecordReceivedPayment(UnclearedId(2, i), CustomerC, Nov10, SecondBank, 10.00m + i)),
            new ImportBankStatement(UnclearedId(3, 1), Lhv, LhvIban, "P-LHV", Nov1, Nov30, Eur, 0.00m, lhvLines.Sum(l => l.Amount), lhvLines),
            new ImportBankStatement(UnclearedId(3, 2), "SEB", SebIban, "P-SEB", Nov1, Nov30, Eur, 0.00m, sebLines.Sum(l => l.Amount), sebLines),
        ];
        foreach (var command in setup)
        {
            var inMemory = await memory.ExecuteAsync(p, CommandPlan.Of(command), Ct);
            Assert.True(inMemory.Committed && inMemory.Succeeded, $"{command.GetType().Name}: {Json(inMemory.Errors)}");
            var onPostgres = await pg.ExecuteAsync(p, CommandPlan.Of(command), Ct);
            Assert.True(onPostgres.Committed && onPostgres.Succeeded, $"{command.GetType().Name}: {Json(onPostgres.Errors)}");
        }

        await AssertUnclearedAsync(pg, memory, "after the imports", 6, 6);

        Guid Entry(string bank, string statement, int line) => EntryId(statement, line, bank);
        Command[] wave1 =
        [
            .. Enumerable.Range(1, 4).Select(i => (Command)new MatchBankEntryToPayment(UnclearedId(4, i), Entry(Lhv, "P-LHV", i), $"PR-{i}")),
            .. Enumerable.Range(1, 4).Select(i => (Command)new MatchBankEntryToPayment(UnclearedId(5, i), Entry("SEB", "P-SEB", i), $"PR-{4 + i}")),
            .. new[] { 5, 6 }.Select(i => (Command)new PostBankEntryToAccount(UnclearedId(6, i), Entry(Lhv, "P-LHV", i), [new BankEntryPostingLine(BankWebTestData.FinancialIncome)])),
            .. new[] { 5, 6 }.Select(i => (Command)new PostBankEntryToAccount(UnclearedId(7, i), Entry("SEB", "P-SEB", i), [new BankEntryPostingLine(BankWebTestData.FinancialIncome)])),
        ];
        Assert.All(await InParallelAsync(pg, p, wave1), r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        foreach (var command in wave1)
        {
            Assert.True((await memory.ExecuteAsync(p, CommandPlan.Of(command), Ct)).Succeeded);
        }

        await AssertUnclearedAsync(pg, memory, "after the matches and postings", 0, 0);

        // Wave 2: LHV lines 1-2 and SEB line 1 unmatched, SEB line 2 too, LHV line 5 and SEB line 6 reversed.
        Command[] wave2 =
        [
            new UnmatchBankEntry(UnclearedId(8, 1), Entry(Lhv, "P-LHV", 1)),
            new UnmatchBankEntry(UnclearedId(8, 2), Entry(Lhv, "P-LHV", 2)),
            new UnmatchBankEntry(UnclearedId(8, 3), Entry("SEB", "P-SEB", 1)),
            new UnmatchBankEntry(UnclearedId(8, 4), Entry("SEB", "P-SEB", 2)),
            new ReverseBankEntryPosting(UnclearedId(9, 1), Entry(Lhv, "P-LHV", 5), Nov30),
            new ReverseBankEntryPosting(UnclearedId(9, 2), Entry("SEB", "P-SEB", 6), Nov30),
        ];
        Assert.All(await InParallelAsync(pg, p, wave2), r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        foreach (var command in wave2)
        {
            Assert.True((await memory.ExecuteAsync(p, CommandPlan.Of(command), Ct)).Succeeded);
        }

        await AssertUnclearedAsync(pg, memory, "after the unmatches and reversals", 3, 3);
    }
}
