using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec e-invoicing N120 (review of #307, open question 46): a database whose poll-lease table was created before #307
/// (key <c>(tenant, company)</c>, no kind) is upgraded by <see cref="EInvoicePollLeaseSchema.MigrateAsync"/>, run again
/// and from two instances at once: its rows become inbound leases, the key is <c>(tenant, company, kind)</c>, and a
/// delivery-status lease is granted beside the inbound one. Needs Docker.
/// </summary>
public sealed class EInvoicePollLeaseUpgradeTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly DateTimeOffset T = new(2026, 11, 5, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Min = EInvoiceInboundWorker.MinimumPollInterval;
    private static readonly TimeSpan Lease = EInvoiceInboundWorker.PollLeaseDuration;
    private static readonly TenantId Tenant = new(Guid.NewGuid());
    private static readonly CompanyId Company = new(Guid.NewGuid());

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The table exactly as #290 created it, with one ended poll of <see cref="Company"/> that began at T.</summary>
    private const string Pre307 = """
        CREATE SCHEMA e_invoicing;
        CREATE TABLE e_invoicing.poll_lease (
            tenant uuid NOT NULL,
            company uuid NOT NULL,
            holder text NOT NULL,
            token uuid NULL,
            started timestamptz NOT NULL,
            expires timestamptz NULL,
            PRIMARY KEY (tenant, company)
        );
        """;

    private const string KeyColumns = """
        SELECT string_agg(a.attname, ',' ORDER BY k.ord)
        FROM pg_index i
        CROSS JOIN LATERAL unnest(i.indkey) WITH ORDINALITY AS k(attnum, ord)
        JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = k.attnum
        WHERE i.indrelid = 'e_invoicing.poll_lease'::regclass AND i.indisprimary
        """;

    private async Task<string> Pre307DatabaseAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using (var create = source.CreateCommand(Pre307))
        {
            await create.ExecuteNonQueryAsync(Ct);
        }

        await using var row = source.CreateCommand("INSERT INTO e_invoicing.poll_lease (tenant, company, holder, token, started, expires) VALUES ($1, $2, 'old-instance', NULL, $3, NULL)");
        row.Parameters.Add(new NpgsqlParameter { Value = Tenant.Value });
        row.Parameters.Add(new NpgsqlParameter { Value = Company.Value });
        row.Parameters.Add(new NpgsqlParameter { Value = T });
        await row.ExecuteNonQueryAsync(Ct);
        return database;
    }

    [Fact]
    public async Task N120_migrating_a_pre_307_table_twice_keeps_its_row_as_an_inbound_lease_and_keys_by_kind()
    {
        // [SCENARIO] N120: a local database from before #307, migrated on two startups in a row.
        var database = await Pre307DatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);

        await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);
        await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);

        await AssertUpgradedAsync(source);
    }

    [Fact]
    public async Task N120_two_instances_migrating_a_pre_307_table_at_once_upgrade_it_once()
    {
        // [SCENARIO] N120: two instances start at the same moment against the old table (each its own pool).
        var database = await Pre307DatabaseAsync();
        await using var sourceA = NpgsqlDataSource.Create(database);
        await using var sourceB = NpgsqlDataSource.Create(database);
        using var start = new Barrier(2);

        await Task.WhenAll(new[] { sourceA, sourceB }.Select(s => Task.Run(
            async () =>
            {
                start.SignalAndWait(Ct);
                await EInvoicePollLeaseSchema.MigrateAsync(s, Ct);
            },
            Ct)));

        await AssertUpgradedAsync(sourceA);
    }

    private static async Task AssertUpgradedAsync(NpgsqlDataSource source)
    {
        Assert.Equal("tenant,company,kind", await ScalarAsync(source, KeyColumns));
        Assert.Equal(1L, await ScalarAsync(source, "SELECT count(*) FROM e_invoicing.poll_lease"));
        Assert.Equal(EInvoicePollLeaseSchema.InboundKind, await ScalarAsync(source, "SELECT kind FROM e_invoicing.poll_lease"));

        // The old row still throttles inbound polls from T; a delivery-status lease is granted beside it.
        var clock = new ManualClock(T + TimeSpan.FromMinutes(1));
        var leases = new PostgresEInvoicePollLeases(source, clock);
        Assert.Equal(EInvoicePollDecision.Throttled, (await leases.TryBeginAsync(Tenant, Company, "new-instance", clock.Now, Min, Lease, Ct)).Decision);
        var status = await leases.TryBeginAsync(EInvoiceLeaseKind.DeliveryStatus, Tenant, Company, "new-instance", clock.Now, Min, Lease, Ct);
        Assert.Equal((EInvoicePollDecision.Granted, EInvoiceLeaseKind.DeliveryStatus, clock.Now), (status.Decision, status.Lease!.Kind, status.Lease.Started));
        Assert.Equal(2L, await ScalarAsync(source, "SELECT count(*) FROM e_invoicing.poll_lease"));
        Assert.Equal(
            EInvoicePollLeaseSchema.DeliveryStatusKind + "," + EInvoicePollLeaseSchema.InboundKind,
            await ScalarAsync(source, "SELECT string_agg(kind, ',' ORDER BY kind) FROM e_invoicing.poll_lease"));

        clock.Now = T + Min;
        Assert.Equal(EInvoicePollDecision.Granted, (await leases.TryBeginAsync(Tenant, Company, "new-instance", clock.Now, Min, Lease, Ct)).Decision);
    }

    private static async Task<object?> ScalarAsync(NpgsqlDataSource source, string sql)
    {
        await using var command = source.CreateCommand(sql);
        return await command.ExecuteScalarAsync(Ct);
    }

    private sealed class ManualClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
