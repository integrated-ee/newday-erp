using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class PaymentsPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Payments on the PostgreSQL kernel (needs Docker): the same commands give the same events, entries, numbers and
/// items as in memory (Y11, Y50, Y54); and two settlements racing for the same invoice cannot both take what only
/// one of them can have (the read-set check reruns the loser, which is then refused).
/// </summary>
public sealed class PaymentsPostgresTests(PaymentsPostgres postgres) : IClassFixture<PaymentsPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    // Fixed ids, so both kernels get exactly the same commands.
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 20).Select(i => new Guid($"9a7e0000-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Script() =>
    [
        new Finance.CreateCompany(Ids[0], Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
        new Finance.ApplyCountryPack(Ids[1], Localization.EE.EstonianLocalizationModule.PackCode),
        new Sales.CreateCustomer(Ids[2], CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
        new Finance.CreateCurrency(Ids[3], Usd, "US dollar", 2),
        new Finance.SetExchangeRate(Ids[4], Usd, Nov1, 0.92m),
        new Finance.SetExchangeRate(Ids[5], Usd, Nov20, 0.95m),
        V1Invoice(commandId: Ids[6]),                                                                   // SI-1 434.00 EUR
        new Sales.PostSalesInvoice(Ids[7], CustomerC, Nov5, [Line(1m, 100.00m)], Currency: Usd),           // SI-2 124.00 USD
        new RecordReceivedPayment(Ids[8], CustomerC, Nov10, Bank, 434.00m, Reference: "13", Applications: [Apply("SI-1")]), // Y11
        new RecordReceivedPayment(Ids[9], CustomerC, Nov20, Bank, 124.00m, Usd, Applications: [Apply("SI-2")]),             // Y50
        new UnapplySettlement(Ids[10], Ids[9], Nov21),                                                     // Y54
    ];

    [Fact]
    public async Task Payments_settlements_and_exchange_differences_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(inMemory, onPostgres);
        // The comparison must not be between two empty outcomes.
        Assert.Contains("\"PR-2\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("payments.settlement-unapplied", inMemory, StringComparison.Ordinal);
        Assert.Contains("3.72", inMemory, StringComparison.Ordinal);

        foreach (var no in new[] { "SI-1", "SI-2", "PR-1", "PR-2" })
        {
            var row = await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, no), Ct);
            Assert.Equal(Json(memory.State<OpenItemState>(PaymentStreams.OpenItem(Company, no))), Json(row?.State));
        }

        var si2 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "SI-2"), Ct))?.State;
        Assert.Equal((124.00m, 114.08m), (si2?.Remaining, si2?.RemainingAccounting));
    }

    [Fact]
    public async Task Two_payments_racing_for_the_last_434_of_SI_1_cannot_both_take_300()
    {
        // [SCENARIO] Concurrency: PR-1 and PR-2 (300.00 each, unapplied) are applied to SI-1 at the same time. Only
        // one settlement fits; the other is rerun on the new state and refused settlement.amount-exceeds-open.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Script().Take(3).Append(V1Invoice()).Append(Receive(300.00m)).Append(Receive(300.00m)))
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        // Both applications wait at a barrier and are released together, so they really decide on the same state.
        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(string paymentNo) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(ApplyPaymentTo(paymentNo, Nov12, Apply("SI-1", 300.00m))), Ct);
            },
            Ct);
        var results = await Task.WhenAll(Racer("PR-1"), Racer("PR-2"));

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == PaymentErrors.AmountExceedsOpen);
        var si1 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "SI-1"), Ct))?.State;
        Assert.Equal(134.00m, si1?.Remaining);
    }

    [Fact]
    public async Task A_page_of_party_balances_is_read_in_one_go_and_agrees_on_both_kernels()
    {
        // ADR 0011 item 12: the customer and vendor lists read a page's balances with one grouped query. Both kernels
        // give each party its ledger balance (SI-1 paid, SI-2 open in USD), and a party without lines is left out.
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Script().Take(10))
        {
            Assert.True((await memory.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Succeeded);
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Succeeded);
        }

        PartyRef[] parties = [C, Sales.SalesStreams.Party(CustomerD)];
        var inMemory = await ((IKernelHistory)memory).SummarizePartyBalancesAsync(TestContexts.Default.Tenant, Company, parties, Ct);
        var onPostgres = await ((IKernelHistory)pg).SummarizePartyBalancesAsync(TestContexts.Default.Tenant, Company, parties, Ct);

        Assert.Equal(
            Json(inMemory.OrderBy(b => b.Key.ToString(), StringComparer.Ordinal).Select(b => new { Party = b.Key.ToString(), b.Value }).ToArray()),
            Json(onPostgres.OrderBy(b => b.Key.ToString(), StringComparer.Ordinal).Select(b => new { Party = b.Key.ToString(), b.Value }).ToArray()));
        Assert.Equal(Balance(memory, Receivables, C), Assert.Single(onPostgres, b => b.Key == C).Value);
        Assert.DoesNotContain(onPostgres, b => b.Key == parties[1]);

        var scope = new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
        var page = await scope.BalancesAsync(parties, Ct);
        Assert.Equal((onPostgres[C], 0m), (page[C], page[parties[1]]));
        Assert.Equal(await scope.BalanceAsync(C, Ct), page[C]);
    }

    [Fact]
    public async Task Concurrent_payments_get_gapless_numbers_PR_1_to_PR_20()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Script().Take(3))
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Succeeded);
        }

        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ =>
            Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Receive(1.00m)), Ct), Ct)));

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        Assert.Equal(
            Enumerable.Range(1, 20).Select(i => $"PR-{i}").ToArray(),
            results.Select(r => Assert.Single(r.Numbers).Value).OrderBy(n => int.Parse(n[3..], System.Globalization.CultureInfo.InvariantCulture)).ToArray());
    }

    // --- open amounts under concurrency (ADR 0030, #403) ------------------------------------------------------------

    private static Guid OpenAmountsId(int wave, int i) => new($"0a0a0000-0000-4000-8000-{wave:D4}{i:D8}");

    /// <summary>The row as JSON with its version.</summary>
    private static string Row(object? state, long version) => Json(new { state, version });

    private static async Task<ExecutionResult[]> InParallelAsync(PostgresKernel pg, IReadOnlyList<Command> commands)
    {
        using var barrier = new Barrier(commands.Count);
        return await Task.WhenAll(commands.Select(command => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            },
            Ct)));
    }

    /// <summary>
    /// The live <c>payments.open-amounts</c> row on PostgreSQL equals the row rebuilt from the log and the in-memory
    /// kernel's row after the same commands one by one.
    /// </summary>
    private static async Task AssertOpenAmountsAsync(PostgresKernel pg, InMemoryKernel memory, string wave)
    {
        var row = OpenAmounts.Row(Company);
        var live = await pg.GetStateAsync(TestContexts.Default.Tenant, row, Ct);
        Assert.NotNull(live);
        var rebuilt = KernelRebuild.SyncProjectionRows(pg.Catalog, await pg.ReadLogAsync(Ct), [OpenAmounts.Category]);
        Assert.True(rebuilt.TryGetValue(row, out var expected), $"{wave}: the rebuild has no open-amounts row.");

        Assert.Equal(Row(expected.State, expected.Version), Row(live.State, live.Version));
        var inMemory = memory.Streams()[row];
        Assert.Equal(Json(inMemory.State), Json(live.State));
    }

    [Fact]
    public async Task Parallel_payments_unapplications_and_reversals_on_different_items_keep_the_open_amounts_row_exact()
    {
        // [INVARIANT] ADR 0030: payments.open-amounts is one row per company that every open-item command of the company
        // folds into. Ten receipts and four made payments on different invoices commit at the same time; then four
        // unapplications race two new applications; then four reversals race each other. After each wave the live row is
        // the row rebuilt from the log (no lost update) and the in-memory kernel's row for the same commands.
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);

        // Ten sales invoices SI-1..SI-10 of 124.00 due 10..19 Nov, four bills PI-1..PI-4 of 200.00 + 10 * i.
        Command[] setup =
        [
            NewCompany(OpenAmountsId(0, 1)),
            ApplyPack(OpenAmountsId(0, 2)),
            NewCustomer(commandId: OpenAmountsId(0, 3)),
            PurchasesGiven.Vendor(VendorV, VendorName),
            .. Enumerable.Range(1, 10).Select(i => (Command)new Sales.PostSalesInvoice(
                OpenAmountsId(1, i), CustomerC, Nov1, [Line(1m, 100.00m)], DueDate: new DateOnly(2026, 11, 9 + i))),
            .. Enumerable.Range(1, 4).Select(i => PurchasesGiven.Invoice($"PI-{i}", VendorV, 200.00m + (10 * i), Nov5, commandId: OpenAmountsId(2, i))),
        ];
        foreach (var command in setup)
        {
            Assert.True((await memory.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Succeeded, ContractNameAttribute.Of(command.GetType()));
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        // Wave 1: receipt i pays SI-i fully, partly (i odd: 100.00) or more (i = 10: 150.00, a credit is left); each
        // bill gets a payment of 150.00.
        var receipts = Enumerable.Range(1, 10).Select(i => (Command)new RecordReceivedPayment(
            OpenAmountsId(3, i), CustomerC, Nov20, Bank, i == 10 ? 150.00m : i % 2 == 1 ? 100.00m : 124.00m, null, null, [Apply($"SI-{i}")])).ToArray();
        var made = Enumerable.Range(1, 4).Select(i => (Command)new RecordMadePayment(
            OpenAmountsId(4, i), VendorV, Nov20, Bank, 150.00m, null, null, [Apply($"PI-{i}")])).ToArray();
        Command[] wave1 = [.. receipts, .. made];
        var results1 = await InParallelAsync(pg, wave1);
        Assert.All(results1, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        var pgNumbers = wave1.Zip(results1).ToDictionary(x => x.First.CommandId, x => Assert.Single(x.Second.Numbers).Value);
        var memoryNumbers = new Dictionary<Guid, string>();
        foreach (var command in wave1)
        {
            var result = await memory.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Succeeded, Json(result.Errors));
            memoryNumbers[command.CommandId] = Assert.Single(result.Numbers).Value;
        }

        await AssertOpenAmountsAsync(pg, memory, "after the payments");

        // Wave 2: unapply receipts 1-4 and made payments 1-2 while receipts 5 and 7 (partly paid SI-5, SI-7) get
        // another 24.00 each, applied from new receipts.
        Command[] wave2 =
        [
            .. Enumerable.Range(1, 4).Select(i => (Command)new UnapplySettlement(OpenAmountsId(5, i), OpenAmountsId(3, i), Nov21)),
            .. Enumerable.Range(1, 2).Select(i => (Command)new UnapplySettlement(OpenAmountsId(6, i), OpenAmountsId(4, i), Nov21)),
            new RecordReceivedPayment(OpenAmountsId(7, 5), CustomerC, Nov21, Bank, 24.00m, null, null, [Apply("SI-5")]),
            new RecordReceivedPayment(OpenAmountsId(7, 7), CustomerC, Nov21, Bank, 24.00m, null, null, [Apply("SI-7")]),
        ];
        var results2 = await InParallelAsync(pg, wave2);
        Assert.All(results2, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        foreach (var command in wave2)
        {
            Assert.True((await memory.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Succeeded);
        }

        await AssertOpenAmountsAsync(pg, memory, "after the unapplications");

        // Wave 3: the four unapplied receipts are reversed at the same time (each kernel by its own numbers).
        var reversed = Enumerable.Range(1, 4).Select(i => OpenAmountsId(3, i)).ToArray();
        var results3 = await InParallelAsync(pg, [.. reversed.Select((id, i) => (Command)new ReversePayment(OpenAmountsId(8, i), pgNumbers[id], Nov21))]);
        Assert.All(results3, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        foreach (var (id, i) in reversed.Select((id, i) => (id, i)))
        {
            var result = await memory.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new ReversePayment(OpenAmountsId(8, i), memoryNumbers[id], Nov21)), Ct);
            Assert.True(result.Succeeded, Json(result.Errors));
        }

        await AssertOpenAmountsAsync(pg, memory, "after the reversals");

        // What the row must say, worked out by hand: owed receivables are SI-1..SI-4 (unapplied, 124.00 each) and SI-9
        // (24.00 left); SI-5 and SI-7 were paid off by the second receipts, the even ones and SI-10 in wave 1. Receipt 10
        // left a credit of 26.00 (receipts 1-4 were unapplied and then reversed: no credit). Owed payables are PI-1 and
        // PI-2 (unapplied: 210.00, 220.00) and PI-3, PI-4 (80.00, 90.00 left); PM-1 and PM-2 are 150.00 credits each.
        var state = Assert.IsType<OpenAmountsState>(memory.Streams()[OpenAmounts.Row(Company)].State);
        foreach (var (side, count, owed, credits) in new[] { (OpenItemSide.Receivables, 5, 520.00m, 26.00m), (OpenItemSide.Payables, 4, 600.00m, 300.00m) })
        {
            var dates = state.Dates.Where(d => d.Side == side).ToArray();
            Assert.Equal((side, count, owed, credits), (side, dates.Sum(d => d.OwedCount), dates.Sum(d => d.Owed), Math.Abs(dates.Sum(d => d.Credits))));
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
