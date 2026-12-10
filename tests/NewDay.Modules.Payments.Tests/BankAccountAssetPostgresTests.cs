using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>A throwaway PostgreSQL 17 server for the bank-account tests (Testcontainers; needs Docker).</summary>
public sealed class BankAccountAssetPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec payments Y23 and refunds RF15 (#451) on the PostgreSQL kernel (needs Docker): an expense account as the bank
/// account is refused on simulate and on commit for all four commands that take one, nothing is written and no number is
/// drawn; the same commands on an asset account then commit with gapless numbers PR-1, PM-1, PR-2, PM-2.
/// </summary>
public sealed class BankAccountAssetPostgresTests(BankAccountAssetPostgres postgres) : IClassFixture<BankAccountAssetPostgres>
{
    private const string BankAccountNotAsset = "payment.bank-account-not-asset";

    private const string AssetAccount = "X-ASSET";

    private const string ExpenseAccount = "X-EXPENSE";

    private static readonly DateTimeOffset At = new(2026, 11, 25, 10, 0, 0, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Givens() =>
    [
        NewCompany(),
        ApplyPack(),
        NewCustomer(),
        NewVendor(),
        new CreateAccount(Id(), AssetAccount, "Test bank", AccountCategory.Asset),
        new CreateAccount(Id(), ExpenseAccount, "Test expense", AccountCategory.Expense),
    ];

    private static Command[] Commands(string bankAccount) =>
    [
        Receive(10.00m, bankAccount: bankAccount),
        new RecordMadePayment(Id(), VendorV, Nov10, bankAccount, 11.00m),
        VendorRefund(12.00m, bankAccount: bankAccount),
        CustomerRefund(13.00m, bankAccount: bankAccount),
    ];

    [Fact]
    public async Task Y23_an_expense_bank_account_is_refused_on_postgres_and_an_asset_one_commits_with_gapless_numbers()
    {
        // [SCENARIO] Y23, RF15; [INVARIANT] gapless numbers, simulate equals commit.
        var clock = new FixedClock(At);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var given in Givens())
        {
            var g = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(given), Ct);
            Assert.True(g.Committed, Json(g.Errors));
        }

        foreach (var command in Commands(ExpenseAccount))
        {
            var simulated = await pg.SimulateAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            var executed = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);

            foreach (var result in new[] { simulated, executed })
            {
                Assert.False(result.Committed);
                var error = Assert.Single(result.Errors, e => e.Code == BankAccountNotAsset);
                Assert.Equal("bankAccount", error.Field);
                Assert.Empty(result.Numbers);
                Assert.Empty(result.JournalEntries);
            }

            Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        }

        var numbers = new List<string>();
        foreach (var command in Commands(AssetAccount))
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, Json(result.Errors));
            numbers.AddRange(result.Numbers.Select(n => n.Value));
            Assert.Contains(result.JournalEntries.SelectMany(e => e.Lines), l => l.Account == AssetAccount);
        }

        Assert.Equal(new[] { "PR-1", "PM-1", "PR-2", "PM-2" }, numbers);
    }
}
