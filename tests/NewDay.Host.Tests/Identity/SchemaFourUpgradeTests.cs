using System.Text.Json;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewInvoice = NewDay.Modules.Sales.PostSalesInvoice;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Review M2 and m6 on PR #271 (ADR 0015 items 3, 4 and 12), as changed by ADR 0024 decision 9 (spec personal-data
/// decision 10 and PD45): a company database at kernel schema 3 (from before list indexes, and so from before #51) that
/// holds customers, invoices and recorded schedule runs is no longer upgraded: its texts were written unsealed and no
/// migration seals them, so the next kernel start refuses it with <see cref="PersonalDataMigrationException"/> and
/// leaves it as it was (recreate dev and demo databases). An empty schema 3 database is still upgraded: the old read
/// model <c>schedule.runs</c> goes, and the lists (customers, invoices, a customer's invoices, the run history per
/// company and per schedule) show what is committed after the upgrade at once. Needs Docker.
/// </summary>
/// <remarks>
/// The schema 3 database is the one this kernel writes, taken back to schema 3 the way the code before #256 left it:
/// no list index tables, no <c>schedule.run-row</c> rows, the runs in <c>schedule.runs</c>, version 3. The stream rows
/// of every other category are the same in both schemas (their folds did not change).
/// </remarks>
public sealed class SchemaFourUpgradeTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly Guid Saeveski = new("00000000-0000-4000-8000-0000000271c1");
    private static readonly Guid Aknad = new("00000000-0000-4000-8000-0000000271c2");
    private static readonly Guid Vendor = new("00000000-0000-4000-8000-0000000271f1");
    private static readonly DateTimeOffset Monday = new(2026, 11, 2, 16, 0, 0, TimeSpan.Zero);
    private const string Nightly = "nightly-rates";
    private const string Weekly = "weekly-rates";

    private static IModule[] Modules() =>
        [
            new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(),
            new EuLocalizationModule(), new EstonianLocalizationModule(), new SchedulerModule(),
        ];

    private static CommandContext Scheduler => new(new TenantId(DevTenant.TenantId), new CompanyId(Demo), ScheduleRunner.SystemActor);

    private static CreateSchedule Schedule(string code) => new(
        Guid.NewGuid(),
        code,
        "Exchange rates " + code,
        [new ScheduledStep("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""))],
        new Recurrence("0 16 * * *", "UTC"));

    private static PostPurchaseInvoice Bill(string vendorNo, DateOnly date) =>
        new(Guid.NewGuid(), Vendor, vendorNo, date, date, [new PurchaseLine("Paper", 1m, 10m, EstonianAccounts.Purchases, EstonianTaxCategories.Standard)]);

    private static RecordScheduleRun Run(string code, int day) =>
        new(Guid.NewGuid(), code, Monday.AddDays(day), ScheduleRunOutcome.Refused, null, [ScheduleRunError.Of(new TypedError("currency.not-found", "No such currency."))]);

    private static async Task RecordRunsAsync(PostgresKernel kernel, params RecordScheduleRun[] runs)
    {
        foreach (var run in runs)
        {
            var result = await kernel.ExecuteAsync(Scheduler, CommandPlan.Of(run), Ct);
            Assert.True(result.Committed, "Test setup: the run record must commit; got " + KernelJson.Canonical(result.Errors));
        }
    }

    private static async Task<List<TRow>> AllAsync<TRow>(PostgresKernel kernel, string query, IReadOnlyDictionary<string, string>? filters = null)
    {
        // The lists read the kernel's state store only; the read models and explain are not touched.
        var surface = new InMemoryKernel(Modules());
        var scope = new ReadScope(new TenantId(DevTenant.TenantId), new CompanyId(Demo), kernel, surface, new ExplainService(kernel.Catalog, kernel));
        var definition = Assert.Single(kernel.Catalog.Queries, q => q.Name == query);
        var rows = new List<TRow>();
        string? after = null;
        for (var guard = 0; guard < 100; guard++)
        {
            var page = await definition.Read(scope, new QueryRequest(filters ?? new Dictionary<string, string>(), after, 2), Ct);
            rows.AddRange(page.Rows.Cast<TRow>());
            if (page.Next is null)
            {
                return rows;
            }

            after = page.Next;
        }

        throw new InvalidOperationException(query + " did not end.");
    }

    private static async Task ExecuteSqlAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<long> CountAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Every stream row (event streams, records, synchronous projection rows) but the scheduler's run rows, which schema 3
    /// did not have, as text in key order.
    /// </summary>
    private static async Task<List<string>> StreamRowsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT category, key, version, coalesce(state::text, 'null') FROM stream WHERE category <> 'schedule.run-row' ORDER BY category COLLATE \"C\", key COLLATE \"C\"", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0) + "|" + reader.GetString(1) + "|" + reader.GetInt64(2) + "|" + reader.GetString(3));
        }

        return rows;
    }

    /// <summary>
    /// Takes the database back to schema 3 as the code before #256 left it (see the remarks); with
    /// <paramref name="runRows"/>, the old read model <c>schedule.runs</c> holds two rows, as it did once runs were recorded.
    /// </summary>
    private static Task DowngradeToSchemaThreeAsync(string connectionString, bool runRows = true) => ExecuteSqlAsync(connectionString, """
        DROP TABLE list_index_entry;
        DROP TABLE list_index;
        DROP TABLE sync_projection;
        DELETE FROM stream WHERE category = 'schedule.run-row';
        INSERT INTO read_model (name, version, tx_id, position, error, updated_at)
            VALUES ('schedule.runs', 3, '0'::xid8, 0, NULL, now());
        DELETE FROM kernel_schema_version;
        INSERT INTO kernel_schema_version (version) VALUES (3);
        """ + (runRows ? """

        INSERT INTO read_model_row (model, key, data)
            VALUES ('schedule.runs', 'old-key-1', '{"id":"x"}'), ('schedule.runs', 'old-key-2', '{"id":"y"}');
        """ : ""));

    [Fact]
    public async Task M2_a_schema_3_company_database_with_data_is_refused_at_start_and_left_as_it_was()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var before = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct))
        {
            await GivenAsync(before, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(
                before,
                Demo,
                Customer(Saeveski, "Kõrve Saeveski OÜ", "10002711"),
                Customer(Aknad, "Aknad ja Uksed AS", "10002712"),
                new NewInvoice(Guid.NewGuid(), Saeveski, Nov5, [Line(1m, 100m)]),
                new NewInvoice(Guid.NewGuid(), Aknad, Nov5.AddDays(1), [Line(2m, 100m)]),
                new NewInvoice(Guid.NewGuid(), Saeveski, Nov5.AddDays(2), [Line(3m, 100m)]),
                Schedule(Nightly),
                Schedule(Weekly),
                new CreateVendor(Guid.NewGuid(), Vendor, "Kontoritarbed OÜ", EstonianPostingGroups.Domestic, 14, "10002713", "EE100002713", "Pärnu mnt 10, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
                Bill("A-1", Nov5),
                Bill("A-2", Nov5.AddDays(1)),
                new RecordReceivedPayment(Guid.NewGuid(), Saeveski, Nov5.AddDays(5), EstonianAccounts.Bank, 124.00m, null, null, [new PaymentApplication("SI-1", null)]));
            await RecordRunsAsync(before, Run(Nightly, 0), Run(Weekly, 0), Run(Nightly, 1), Run(Nightly, 2));
        }

        // The database holds committed data of every kind the upgrade used to fold: records, documents and the
        // synchronous projections of payment references (payments) and vendor document numbers (purchasing).
        var streamsBefore = await StreamRowsAsync(connectionString);
        Assert.Contains(streamsBefore, r => r.StartsWith(PaymentStreams.ReferenceCategory + "|", StringComparison.Ordinal));
        Assert.Contains(streamsBefore, r => r.StartsWith(PurchaseStreams.VendorInvoiceNoCategory + "|", StringComparison.Ordinal));
        await DowngradeToSchemaThreeAsync(connectionString);
        Assert.Equal(2L, await CountAsync(connectionString, "SELECT count(*) FROM read_model_row WHERE model = 'schedule.runs'"));

        // [SCENARIO] PD45 (ADR 0024 decision 9): no migration seals texts written before #51, and there is no switch
        // that turns sealing off, so the start is refused - every time, not only the first.
        await Assert.ThrowsAsync<PersonalDataMigrationException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct));
        await Assert.ThrowsAsync<PersonalDataMigrationException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct));

        // Refused, not half-upgraded: still schema 3, no list index tables, the old read model and every stream row as
        // they were.
        Assert.Equal(3L, await CountAsync(connectionString, "SELECT max(version) FROM kernel_schema_version"));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM information_schema.tables WHERE table_name IN ('list_index', 'list_index_entry', 'sync_projection')"));
        Assert.Equal(2L, await CountAsync(connectionString, "SELECT count(*) FROM read_model_row WHERE model = 'schedule.runs'"));
        Assert.Equal(streamsBefore, await StreamRowsAsync(connectionString));
    }

    [Fact]
    public async Task M2_an_empty_schema_3_database_is_upgraded_and_lists_what_is_committed_after_it_at_once()
    {
        // [SCENARIO] PD45, the empty half: a schema 3 database without committed data is upgraded by the next start.
        // The old read model schedule.runs goes; the lists, list indexes and the run-row projection work from the
        // first commit after the upgrade.
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var fresh = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct))
        {
        }

        await DowngradeToSchemaThreeAsync(connectionString, runRows: false);

        await using var after = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct);

        Assert.Equal((long)KernelSchema.CurrentVersion, await CountAsync(connectionString, "SELECT max(version) FROM kernel_schema_version"));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM read_model_row WHERE model = 'schedule.runs'"));
        Assert.Equal(0L, await CountAsync(connectionString, "SELECT count(*) FROM read_model WHERE name = 'schedule.runs'"));
        Assert.Empty(await AllAsync<CustomerListRow>(after, SalesReadNames.CustomerList));
        Assert.Empty(await AllAsync<ScheduleRunRow>(after, ScheduleReadNames.RunList));

        await GivenAsync(after, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            after,
            Demo,
            Customer(Saeveski, "Kõrve Saeveski OÜ", "10002711"),
            Customer(Aknad, "Aknad ja Uksed AS", "10002712"),
            new NewInvoice(Guid.NewGuid(), Saeveski, Nov5, [Line(1m, 100m)]),
            new NewInvoice(Guid.NewGuid(), Aknad, Nov5.AddDays(1), [Line(2m, 100m)]),
            new NewInvoice(Guid.NewGuid(), Saeveski, Nov5.AddDays(2), [Line(3m, 100m)]),
            Schedule(Nightly),
            Schedule(Weekly));
        await RecordRunsAsync(after, Run(Nightly, 0), Run(Weekly, 0), Run(Nightly, 1), Run(Nightly, 2));

        var customers = await AllAsync<CustomerListRow>(after, SalesReadNames.CustomerList);
        var invoices = await AllAsync<SalesInvoiceListRow>(after, SalesReadNames.InvoiceList);
        var saeveski = await AllAsync<SalesInvoiceListRow>(after, SalesReadNames.InvoiceList, new Dictionary<string, string> { ["customerId"] = Saeveski.ToString("D") });
        var runs = await AllAsync<ScheduleRunRow>(after, ScheduleReadNames.RunList);
        var nightly = await AllAsync<ScheduleRunRow>(after, ScheduleReadNames.RunList, new Dictionary<string, string> { ["schedule"] = Nightly });

        Assert.Equal(["Aknad ja Uksed AS", "Kõrve Saeveski OÜ"], customers.Select(c => c.Name)); // name prefixes "AKN" < "KÕR"
        Assert.Equal(["SI-3", "SI-2", "SI-1"], invoices.Select(i => i.Number));
        Assert.Equal(["SI-3", "SI-1"], saeveski.Select(i => i.Number));
        Assert.Equal(
            [(Nightly, Monday.AddDays(2)), (Nightly, Monday.AddDays(1)), (Weekly, Monday), (Nightly, Monday)],
            runs.Select(r => (r.Schedule, r.Occurrence)));
        Assert.Equal(4, runs.Count);
        Assert.Equal([Monday.AddDays(2), Monday.AddDays(1), Monday], nightly.Select(r => r.Occurrence));
        Assert.All(runs, r => Assert.Equal("refused", r.Outcome));

        // Later commits keep the lists: a new run and a new invoice show at once.
        await RecordRunsAsync(after, Run(Weekly, 7));
        await GivenAsync(after, Demo, new NewInvoice(Guid.NewGuid(), Aknad, Nov5.AddDays(3), [Line(1m, 10m)]));

        Assert.Equal(Monday.AddDays(7), (await AllAsync<ScheduleRunRow>(after, ScheduleReadNames.RunList))[0].Occurrence);
        Assert.Equal([Monday.AddDays(7), Monday], (await AllAsync<ScheduleRunRow>(after, ScheduleReadNames.RunList, new Dictionary<string, string> { ["schedule"] = Weekly })).Select(r => r.Occurrence));
        Assert.Equal("SI-4", (await AllAsync<SalesInvoiceListRow>(after, SalesReadNames.InvoiceList))[0].Number);

        // A second start finds nothing to build and lists the same.
        await using var again = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct);
        Assert.Equal(5, (await AllAsync<ScheduleRunRow>(again, ScheduleReadNames.RunList)).Count);
    }
}
