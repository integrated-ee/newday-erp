using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class FxWriteOffPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec fx-payments-write-off on the PostgreSQL kernel (needs Docker): a card payment with a bank amount, payment-time and
/// standalone write-offs and their unapplication give the same events, entries, numbers and items as in memory; and a
/// write-off racing a payment for the same 0.02 remainder commits once (the read-set check reruns the loser, which is then
/// refused because the item is closed).
/// </summary>
public sealed class FxWriteOffPostgresTests(FxWriteOffPostgres postgres) : IClassFixture<FxWriteOffPostgres>
{
    private static readonly DateTimeOffset At = new(2026, 11, 20, 10, 0, 0, TimeSpan.Zero);

    // Fixed ids, so both kernels get exactly the same commands.
    private static readonly Guid[] Ids = [.. Enumerable.Range(1, 30).Select(i => new Guid($"f0e2a000-0000-4000-8000-{i:D12}"))];

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Givens() =>
    [
        new Finance.CreateCompany(Ids[0], Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
        new Finance.ApplyCountryPack(Ids[1], Localization.EE.EstonianLocalizationModule.PackCode),
        new Sales.CreateCustomer(Ids[2], CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
        PurchasesGiven.Vendor(VendorV, VendorName, Ids[3]),
        new Finance.CreateCurrency(Ids[4], Usd, "US dollar", 2),
        new Finance.SetExchangeRate(Ids[5], Usd, Nov1, 0.92m),
        new Finance.SetExchangeRate(Ids[6], Usd, Nov20, 0.95m),
        new SetPaymentSetup(Ids[7], WriteOffTolerance: 1.00m, WriteOffGainsAccount: WriteOffGains, WriteOffLossesAccount: WriteOffLosses),
    ];

    private static Command[] Script() =>
    [
        .. Givens(),
        PurchasesGiven.Invoice("PI-1", VendorV, 1116.43m, Nov5, Usd, Ids[8]),                                   // PI-1 1116.43 USD
        PayUsd(1116.43m, 1003.91m, commandId: Ids[9], applications: [Apply("PI-1")]),                          // FX1
        V1Invoice(commandId: Ids[10]),                                                                          // SI-1 434.00
        new RecordReceivedPayment(Ids[11], CustomerC, Nov10, Bank, 433.98m, Applications: [ApplyAndWriteOff("SI-1")]), // WO20
        new UnapplySettlement(Ids[12], Ids[11], Nov11),                                                         // WO24
        new ApplyPayment(Ids[13], "PR-1", Nov12, [Apply("SI-1")]),                                              // SI-1 open 0.02
        WriteOff("SI-1", Nov12, commandId: Ids[14]),                                                            // WO2
        new UnapplySettlement(Ids[15], Ids[14], Nov13),                                                         // WO10
    ];

    [Fact]
    public async Task Card_payments_and_write_offs_agree_on_postgres_and_in_memory()
    {
        var clock = new FixedClock(At);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(inMemory, onPostgres);
        // The comparison must not be between two empty or refused outcomes.
        Assert.Contains("1003.91", inMemory, StringComparison.Ordinal);
        Assert.Contains("23.21", inMemory, StringComparison.Ordinal);
        Assert.Contains(WriteOffLosses, inMemory, StringComparison.Ordinal);
        Assert.Contains(Reason, inMemory, StringComparison.Ordinal);

        foreach (var no in new[] { "PI-1", "PM-1", "SI-1", "PR-1" })
        {
            var row = await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, no), Ct);
            Assert.Equal(Json(memory.State<OpenItemState>(PaymentStreams.OpenItem(Company, no))), Json(row?.State));
        }

        var si1 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "SI-1"), Ct))?.State;
        Assert.Equal((0.02m, 0.02m), (si1?.Remaining, si1?.RemainingAccounting));
        var pm1 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "PM-1"), Ct))?.State;
        Assert.Equal((1116.43m, 1003.91m), (pm1?.Item.Amount, pm1?.Item.AmountAccounting));
    }

    [Fact]
    public async Task A_write_off_and_a_payment_racing_for_the_same_0_02_commit_once()
    {
        // SI-1 434.00 with 433.98 applied: 0.02 open. A write-off of SI-1 and a 0.02 payment applying SI-1 start together;
        // only one can close it, the other is rerun on the new state and refused settlement.item-closed.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Givens().Append(V1Invoice()).Append(ReceiveFor(433.98m, Apply("SI-1"))))
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        using var barrier = new Barrier(2);
        Task<ExecutionResult> Racer(Command command) => Task.Run(
            () =>
            {
                barrier.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            },
            Ct);
        var results = await Task.WhenAll(Racer(WriteOff("SI-1", Nov12)), Racer(Receive(0.02m, postingDate: Nov12, applications: [Apply("SI-1")])));

        Assert.Single(results, r => r.Committed && r.Succeeded);
        var loser = Assert.Single(results, r => !r.Succeeded);
        Assert.Contains(loser.Errors, e => e.Code == PaymentErrors.ItemClosed);
        var si1 = (OpenItemState?)(await pg.GetStateAsync(TestContexts.Default.Tenant, PaymentStreams.OpenItem(Company, "SI-1"), Ct))?.State;
        Assert.Equal((0m, 0m), (si1?.Remaining, si1?.RemainingAccounting));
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
