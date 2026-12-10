using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.History.HistoryTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.History;

/// <summary>
/// Spec docs/specs/vat-returns-history.md decision 18, VH77e (the K10 pattern, PostgreSQL via Testcontainers; needs
/// Docker): a database whose history was written before the posting-month index existed gets the index built from the
/// event log the first time a kernel with the new catalog is used, with no manual step; the rows equal those of a fresh
/// kernel that committed the same events; the existing line rows are not rebuilt (byte-equal); and
/// <c>sync_projection</c> records <c>tax-returns.late-lines</c>.
/// </summary>
/// <remarks>
/// The "catalog without late-lines" is the database as a deployment before #495 left it: the history is committed, then
/// the index's rows and its fold record are removed (as in <c>FxBankAccountGlBackfillTests</c>), since the old catalog
/// is the same code without the category.
/// </remarks>
public sealed class LateLinesPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    /// <summary>
    /// Sales and purchases posted late, standalone credit memos and their reversals in the same and in later months,
    /// over 2025–2026 (VH77a, VH77b and VH77d (b) among them).
    /// </summary>
    private static Command[] History() =>
    [
        NewCompany() with { FiscalYearStart = D(2025, 1, 1) },
        new NewDay.Modules.Finance.OpenFiscalYear(Id(), D(2026, 1, 1)),
        new NewDay.Modules.Finance.OpenFiscalYear(Id(), D(2027, 1, 1)),
        ApplyPack(),
        .. Parties(),
        SaleDated(CustomerC, D(2025, 3, 4), D(2025, 1, 20), Services(1m, 300.00m)),
        Purchase(VendorV, "A-501", D(2025, 2, 10), D(2025, 4, 2), Bought(1m, 200.00m)),
        SaleDated(CustomerC, D(2026, 12, 4), D(2025, 6, 20), Services(1m, 500.00m)),
        Purchase(VendorW, "IE-95", D(2025, 6, 20), D(2026, 12, 4), Bought(1m, 100.00m, "4100", NewDay.Localization.EE.EstonianTaxCategories.ReverseChargePurchase, description: "Hosting")),
        new PostStandaloneSalesCreditMemo(Id(), CustomerC, D(2026, 12, 4), "MA-9", [Services(1m, 100.00m)], DocumentDate: D(2025, 6, 20)),
        new ReverseSalesCreditMemo(Id(), "SC-1", D(2027, 1, 5)),
        new PostStandaloneSalesCreditMemo(Id(), CustomerD, D(2026, 5, 6), "MA-10", [Services(1m, 40.00m)], DocumentDate: D(2026, 4, 28)),
        new ReverseSalesCreditMemo(Id(), "SC-2", D(2026, 5, 20)),
        Sale(CustomerD, D(2026, 6, 1), Services(1m, 90.00m)),
    ];

    private static async Task ExecAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
    }

    private static async Task<string[]> RowsAsync(string connectionString, params string[] categories)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var query = new NpgsqlCommand("SELECT category, key, version, state::text FROM stream WHERE category = ANY($1) ORDER BY category, key", connection)
        {
            Parameters = { new NpgsqlParameter { Value = categories } },
        };
        var rows = new List<string>();
        await using var reader = await query.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            rows.Add($"{reader.GetString(0)}|{reader.GetString(1)}|{reader.GetInt64(2)}|{(reader.IsDBNull(3) ? "" : reader.GetString(3))}");
        }

        return [.. rows];
    }

    /// <summary>The keys of the stored rows (plain text; the state holds personal data encrypted per database).</summary>
    private static string[] KeysOf(IEnumerable<string> rows) => [.. rows.Select(r => r.Split('|')[1])];

    /// <summary>
    /// The decrypted late-lines rows as (key, state JSON), read through the kernel's read path: the stored state's
    /// party name is encrypted with a key per database, so two databases are compared after decryption.
    /// </summary>
    private static async Task<string[]> DecryptedAsync(PostgresKernel kernel, IEnumerable<string> keys)
    {
        var rows = new List<string>();
        foreach (var key in keys)
        {
            var state = await kernel.GetStateAsync(Tenant, new StreamId(TaxReturnStreams.LateLinesCategory, key), Ct);
            rows.Add(key + "|" + Json(state?.State));
        }

        return [.. rows];
    }

    private static async Task<bool> FoldRecordedAsync(string connectionString, string category)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var query = new NpgsqlCommand("SELECT count(*) FROM sync_projection WHERE category = $1", connection) { Parameters = { new NpgsqlParameter { Value = category } } };
        return (long)(await query.ExecuteScalarAsync(Ct))! == 1;
    }

    [Fact]
    public async Task VH77e_the_index_is_built_from_the_log_on_first_use_and_equals_a_fresh_kernels()
    {
        // [SCENARIO] VH77e.
        var script = History();
        var upgraded = await postgres.CreateDatabaseAsync();
        var fresh = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(upgraded, CoreModules(), new PostgresKernelOptions(), Ct))
        {
            foreach (var command in script)
            {
                await ExecAsync(before, command);
            }
        }

        await using (var connection = new NpgsqlConnection(upgraded))
        {
            await connection.OpenAsync(Ct);
            await using var forget = new NpgsqlBatch(connection)
            {
                BatchCommands =
                {
                    new NpgsqlBatchCommand("DELETE FROM stream WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = TaxReturnStreams.LateLinesCategory } } },
                    new NpgsqlBatchCommand("DELETE FROM sync_projection WHERE category = $1") { Parameters = { new NpgsqlParameter { Value = TaxReturnStreams.LateLinesCategory } } },
                },
            };
            await forget.ExecuteNonQueryAsync(Ct);
        }

        Assert.Empty(await RowsAsync(upgraded, TaxReturnStreams.LateLinesCategory));
        var lineRowsBefore = await RowsAsync(upgraded, [.. TaxReturnStreams.LineCategories]);
        Assert.NotEmpty(lineRowsBefore);

        await using var freshKernel = await PostgresKernel.CreateAsync(fresh, CoreModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in script)
        {
            await ExecAsync(freshKernel, command);
        }

        await using var after = await PostgresKernel.CreateAsync(upgraded, CoreModules(), new PostgresKernelOptions(), Ct);
        var december = await after.GetStateAsync(Tenant, LateLinesStream(Company, M(2026, 12)), Ct);

        Assert.NotNull(december);
        var keys = KeysOf(await RowsAsync(fresh, TaxReturnStreams.LateLinesCategory));
        Assert.Contains(TaxReturnStreams.MonthKey(Company, M(2026, 12)), keys);
        Assert.Contains(TaxReturnStreams.MonthKey(Company, M(2027, 1)), keys);
        Assert.Contains(TaxReturnStreams.MonthKey(Company, M(2025, 3)), keys);
        Assert.Equal(keys, KeysOf(await RowsAsync(upgraded, TaxReturnStreams.LateLinesCategory)));
        Assert.Equal(await DecryptedAsync(freshKernel, keys), await DecryptedAsync(after, keys));
        Assert.Equal(lineRowsBefore, await RowsAsync(upgraded, [.. TaxReturnStreams.LineCategories]));
        Assert.True(await FoldRecordedAsync(upgraded, TaxReturnStreams.LateLinesCategory), "sync_projection must record tax-returns.late-lines.");

        // The December row is the one the in-memory kernel folds from the same commands (VH77a, VH77b, VH77d (b)).
        var memory = new InMemoryKernel(ModuleCatalog.Build(CoreModules()));
        foreach (var command in History())
        {
            Run(memory, command);
        }

        Assert.Equal(Json(memory.State<TaxLateLinesRow>(LateLinesStream(Company, M(2026, 12)))), Json(december.State));
        var lines = ((TaxLateLinesRow)december.State!).Lines;
        Assert.Equal(
            [(TaxLateLineKinds.Sale, 500.00m), (TaxLateLineKinds.ReverseCharge, 100.00m), (TaxLateLineKinds.Sale, -100.00m)],
            lines.Select(l => (l.Kind, l.Base)));
        Assert.All(lines, l => Assert.Equal(D(2025, 6, 20), l.TaxDate));
    }
}
