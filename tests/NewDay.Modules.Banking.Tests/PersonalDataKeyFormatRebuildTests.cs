using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Payments;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD99 (decision 13, review M2), PostgreSQL only (needs Docker): a
/// database whose list indexes were built before the key format changed (no fixed-format marks, <c>list_index.category</c>
/// without the key format version) rebuilds every index once at start, so the stored keys and the cursors the as-of reads
/// build agree again. Without it the bank account's latest statement as of a day is not found, because a descending read
/// below <c>␃2026-12-01␃</c> passes over every unmarked key.
/// </summary>
public sealed class PersonalDataKeyFormatRebuildTests(BankPostgres postgres) : IClassFixture<BankPostgres>
{
    private static readonly DateOnly Nov12 = new(2026, 11, 12);

    private static Command[] Script() =>
    [
        new Finance.CreateCompany(Id(), Company.Value, CompanyName, "12345678", Eur, "EE", new DateOnly(2026, 1, 1)),
        new Finance.ApplyCountryPack(Id(), Localization.EE.EstonianLocalizationModule.PackCode),
        new CreateBankAccount(Id(), Lhv, LhvName, LhvIban, BankGl, null, LhvBic),
        new Sales.CreateCustomer(Id(), CustomerC, CustomerName, Localization.EE.EstonianPostingGroups.Domestic, 14, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
        Si1(),
        new Sales.PostSalesInvoice(Id(), CustomerC, Nov12, [Line(1m, 100.00m)]),
        S1(),
    ];

    private static ReadScope Scope(PostgresKernel pg) => new(Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));

    private static async Task<object?> QueryAsync(string database, string sql)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<long> ScalarAsync(string database, string sql) =>
        Convert.ToInt64(await QueryAsync(database, sql), System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Every index with when it was built, in name order: unchanged when a start builds nothing.</summary>
    private static async Task<string> BuiltAtAsync(string database) =>
        (string)(await QueryAsync(database, "SELECT string_agg(name || '@' || built_at::text, ',' ORDER BY name) FROM list_index"))!;

    [Fact]
    public async Task PD99_indexes_built_in_the_old_key_format_are_rebuilt_once_at_start_and_the_as_of_reads_agree()
    {
        // [SCENARIO] PD99.
        var database = await postgres.CreateDatabaseAsync();
        await using (var first = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct))
        {
            foreach (var command in Script())
            {
                var result = await first.ExecuteAsync(P, CommandPlan.Of(command), Ct);
                Assert.True(result.Committed && result.Succeeded, $"{command.GetType().Name}: {Json(result.Errors)}");
            }
        }

        // Put the database back to the old format: what the indexes were built from loses the key format version, and the
        // stored keys and partitions lose their marks (the old helpers wrote the same text without them).
        await ScalarAsync(database, """
            UPDATE list_index SET category = regexp_replace(category, '\|keys:[0-9]+$', '');
            UPDATE list_index_entry SET sort_key = replace(sort_key, chr(3), ''), partition = replace(partition, chr(3), '');
            SELECT 0;
            """);
        Assert.Equal(0, await ScalarAsync(database, "SELECT count(*) FROM list_index_entry WHERE strpos(sort_key, chr(3)) > 0"));

        string built;
        await using (var second = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct))
        {
            built = await BuiltAtAsync(database);
        }

        // Once: a third start finds every index built at the current format and builds nothing (round 2 minor 1).
        await using var pg = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions(), Ct);
        Assert.Equal(built, await BuiltAtAsync(database));

        // Rebuilt once: every index records the key format, and the keys carry the marks again.
        Assert.Equal(0, await ScalarAsync(database, "SELECT count(*) FROM list_index WHERE category NOT LIKE '%|keys:%'"));
        Assert.True(await ScalarAsync(database, "SELECT count(*) FROM list_index_entry WHERE index_name = 'bank.statement-list' AND strpos(sort_key, chr(3)) > 0") > 0);
        Assert.True(await ScalarAsync(database, "SELECT count(*) FROM list_index_entry WHERE index_name = 'payments.open-item-list' AND strpos(sort_key, chr(3)) > 0") > 0);

        // The as-of reads give the right figures.
        var scope = Scope(pg);
        Assert.Equal(S1Id, (await BankAccountFigures.LatestStatementAsync(scope, Lhv, Nov30, Ct))?.StatementId);
        Assert.Null(await BankAccountFigures.LatestStatementAsync(scope, Lhv, Nov30.AddDays(-1), Ct));
        Assert.Equal(2, (await OpenAmounts.PostedAfterAsync(scope, Nov5.AddDays(-1), Ct)).Count);
        Assert.Single(await OpenAmounts.PostedAfterAsync(scope, Nov5, Ct));
        Assert.Empty(await OpenAmounts.PostedAfterAsync(scope, Nov12, Ct));
    }
}
