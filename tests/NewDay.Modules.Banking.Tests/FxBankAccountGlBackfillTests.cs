using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class FxBackfillPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec fx-payments-write-off FX25 on a database from before #372 (needs Docker): the G/L index of the bank accounts
/// (record projection <c>bank.account-gl</c>) did not exist when the bank accounts were created. On its first start with
/// the index registered, the PostgreSQL kernel folds it from the stored bank account versions (BuildOnFirstUseAsync), so a
/// bank amount on a USD account created before the deploy is refused like one created after it.
/// </summary>
public sealed class FxBankAccountGlBackfillTests(FxBackfillPostgres postgres) : IClassFixture<FxBackfillPostgres>
{
    private const string UsdAccount = "LHV-USD";

    [Fact]
    public async Task FX25_a_USD_bank_account_created_before_the_index_existed_is_found_after_the_next_start()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, AllModules(), cancellationToken: Ct))
        {
            foreach (var command in new Command[]
            {
                NewCompany(),
                ApplyPack(),
                new CreateCurrency(Id(), Usd, "US dollar", 2),
                new SetExchangeRate(Id(), Usd, Nov1, 0.92m),
                new CreateAccount(Id(), SecondBank, "LHV USD", AccountCategory.Asset),
                NewLhv(),
                NewLhv(code: UsdAccount, iban: SebIban, glAccount: SecondBank, currency: Usd, name: "LHV USD"),
                NewVendor(),
            })
            {
                var given = await before.ExecuteAsync(P, CommandPlan.Of(command), Ct);
                Assert.True(given.Committed && given.Succeeded, $"{command.GetType().Name}: {Json(given.Errors)}");
            }
        }

        // The database as a deploy before #372 left it: no rows of the index and no record that it was ever folded.
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(Ct);
            await using var forget = new NpgsqlBatch(connection)
            {
                BatchCommands =
                {
                    new NpgsqlBatchCommand("DELETE FROM stream WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = BankStreams.AccountGlCategory } } },
                    new NpgsqlBatchCommand("DELETE FROM sync_projection WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = BankStreams.AccountGlCategory } } },
                },
            };
            Assert.Equal(3, await forget.ExecuteNonQueryAsync(Ct)); // the two index rows (1020, 1021) and the fold record
        }

        await using var after = await PostgresKernel.CreateAsync(connectionString, AllModules(), cancellationToken: Ct);

        var row = (BankAccountGlState?)(await after.GetStateAsync(Tenant, BankStreams.AccountGl(Company, SecondBank), Ct))?.State;
        Assert.Equal([UsdAccount], row?.BankAccounts);
        Assert.Equal([Lhv], ((BankAccountGlState?)(await after.GetStateAsync(Tenant, BankStreams.AccountGl(Company, BankGl), Ct))?.State)?.BankAccounts);

        var refused = await after.ExecuteAsync(P, CommandPlan.Of(new RecordMadePayment(Id(), VendorV, Nov20, SecondBank, 1116.43m, Usd, BankAmount: 1003.91m)), Ct);

        Assert.False(refused.Succeeded);
        Assert.Contains(refused.Errors, e => e.Code == BankErrors.AccountNotBaseCurrency && e.Field == "bankAmount");
        Assert.Equal(0L, await after.LastSequenceAsync(Company, PaymentNumberSeries.Made, Ct));
    }
}
