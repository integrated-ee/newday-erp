using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>A throwaway PostgreSQL 17 server for the refund tests (Testcontainers; needs Docker).</summary>
public sealed class RefundPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Refunds on the PostgreSQL kernel (needs Docker), spec docs/specs/refunds.md invariants: the same refunds give the same
/// events, entries, numbers and items as in memory (RF1, RF6, RF20, RF10's unapply and reversal), and two refunds racing for
/// the same over-payment cannot both take it; the loser draws no number, so series PR stays gapless.
/// </summary>
public sealed class RefundPostgresTests(RefundPostgres postgres) : IClassFixture<RefundPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);

    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 30).Select(i => new Guid($"9b7e0000-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    /// <summary>Company, pack, C, V, USD; PI-1 1000.00 and PM-1 1200.00 (open +200.00); SI-1 and PR-1 500.00 (open -66.00); PI-2 1116.43 USD and PM-2 1200.00 USD as 1080.00.</summary>
    private static Command[] Givens() =>
    [
        new Finance.CreateCompany(Ids[0], Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
        new Finance.ApplyCountryPack(Ids[1], Localization.EE.EstonianLocalizationModule.PackCode),
        new Sales.CreateCustomer(Ids[2], CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
        PurchasesGiven.Vendor(VendorV, VendorName, Ids[3]),
        new Finance.CreateCurrency(Ids[4], Usd, "US dollar", 2),
        new Finance.SetExchangeRate(Ids[5], Usd, Nov1, 0.92m),
        new Finance.SetExchangeRate(Ids[6], Usd, Nov20, 0.95m),
        PurchasesGiven.Invoice("PI-1", VendorV, 1000.00m, Nov5, commandId: Ids[7]),
        Pay(1200.00m, commandId: Ids[8], applications: Apply("PI-1")),
        V1Invoice(commandId: Ids[9]),
        new RecordReceivedPayment(Ids[10], CustomerC, Nov10, Bank, 500.00m, Applications: [Apply("SI-1")]),
        PurchasesGiven.Invoice("PI-2", VendorV, 1116.43m, Nov5, Usd, Ids[11]),
        new RecordMadePayment(Ids[12], VendorV, Nov20, Bank, 1200.00m, Usd, null, [Apply("PI-2")], null, 1080.00m),
    ];

    private static Command[] Refunds() =>
    [
        VendorRefund(200.00m, commandId: Ids[20], applications: Apply("PM-1")),                     // RF1: PR-2
        VendorRefund(83.57m, Nov25, Usd, 76.00m, commandId: Ids[21], applications: Apply("PM-2")), // RF6: PR-3
        CustomerRefund(66.00m, commandId: Ids[22], applications: Apply("PR-1")),                     // RF20: PM-3
        new UnapplySettlement(Ids[23], Ids[20], Nov21),
        new ReversePayment(Ids[24], "PR-2", Nov21),
    ];

    [Fact]
    public async Task Refunds_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(inMemory, onPostgres);
        Assert.Contains("\"PR-3\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("\"PM-3\"", inMemory, StringComparison.Ordinal);
        Assert.Contains("vendor-refund", inMemory, StringComparison.Ordinal);
        Assert.Contains("customer-refund", inMemory, StringComparison.Ordinal);
        Assert.Contains("0.79", inMemory, StringComparison.Ordinal);

        foreach (var no in new[] { "PM-1", "PM-2", "PR-1", "PR-2", "PR-3", "PM-3" })
        {
            var row = await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, no), Ct);
            Assert.Equal(Json(memory.State<OpenItemState>(PaymentStreams.OpenItem(Company, no))), Json(row?.State));
        }

        var pm1 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "PM-1"), Ct))?.State;
        Assert.Equal(200.00m, pm1?.Remaining); // RF1 unapplied and its refund reversed: the over-payment is open again
    }

    [Fact]
    public async Task Two_refunds_racing_for_the_same_over_payment_cannot_both_take_it()
    {
        // [SCENARIO] Concurrency: two refunds of 200.00 applying PM-1 (open +200.00) at the same time. Only one fits; the
        // other is rerun on the new state, where PM-1 is closed, and refused settlement.item-closed (payments Y42, as the FX write-off race),
        // and it draws no number.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Givens().Take(9))
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer() => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(VendorRefund(200.00m, applications: Apply("PM-1", 200.00m))), Ct);
            },
            Ct);
        var results = await Task.WhenAll(Racer(), Racer());

        var winner = Assert.Single(results, r => r.Committed && r.Succeeded);
        Assert.Equal("PR-1", Assert.Single(winner.Numbers).Value);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == PaymentErrors.ItemClosed);
        var pm1 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "PM-1"), Ct))?.State;
        Assert.Equal(0m, pm1?.Remaining);

        // The loser drew no number: the next refund is PR-2.
        var next = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(VendorRefund(1.00m)), Ct);
        Assert.Equal("PR-2", Assert.Single(next.Numbers).Value);
    }

    private static async Task<string> PlayAsync(IKernel kernel)
    {
        var steps = new List<object>();
        foreach (var command in Givens().Concat(Refunds()))
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
            steps.Add(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
        }

        return Json(steps);
    }
}
