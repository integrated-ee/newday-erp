using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md on PostgreSQL: ES18 and ES29b, and the stores of the register copy and of the
/// waiting sends doing there what they do in memory. The tables come with the migration that creates the poll leases
/// ("Existing data and tests"). Each instance is its own data source over one database. Needs Docker.
/// </summary>
public sealed class ChannelSeamPostgresTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private async Task<string> MigratedAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var owner = NpgsqlDataSource.Create(database);
        await EInvoicePollLeaseSchema.MigrateAsync(owner, Ct);
        return database;
    }

    [Fact]
    public async Task The_migration_of_the_poll_leases_creates_the_tables_and_can_run_again()
    {
        // [SCENARIO] "Existing data": receiver, receiver_sync and send_wait. A second run, as every deployment does, keeps
        // what is in them.
        var database = await MigratedAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await using (var tables = source.CreateCommand("select table_name from information_schema.tables where table_schema = 'e_invoicing'"))
        {
            var names = new List<string>();
            await using var reader = await tables.ExecuteReaderAsync(Ct);
            while (await reader.ReadAsync(Ct))
            {
                names.Add(reader.GetString(0));
            }

            Assert.Superset(new HashSet<string>(["poll_lease", "receiver", "receiver_sync", "send_wait"]), new HashSet<string>(names));
        }

        var row = WaitStoreChecks.Row(Tenant, "SI-1");
        await new PostgresEInvoiceWaitStore(source).SaveAsync(row, Ct);
        await new PostgresEInvoiceReceiverStore(source).ReplaceAsync("fake", "test", ["10000001"], Start, Ct);

        await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);

        Assert.Equal([row], await new PostgresEInvoiceWaitStore(source).ListAsync(Tenant, Ct));
        Assert.True(await new PostgresEInvoiceReceiverStore(source).ContainsAsync("fake", "test", "10000001", Ct));
    }

    [Fact]
    public async Task ES18_two_instances_that_sync_at_once_ask_the_operator_once()
    {
        // [SCENARIO] ES18
        var database = await MigratedAsync();
        await using var first = NpgsqlDataSource.Create(database);
        await using var second = NpgsqlDataSource.Create(database);

        await ReceiverStoreChecks.OnlyOneSyncsAsync(new PostgresEInvoiceReceiverStore(first), new PostgresEInvoiceReceiverStore(second));
    }

    [Fact]
    public async Task The_register_store_does_on_postgres_what_it_does_in_memory()
    {
        var database = await MigratedAsync();
        await using var source = NpgsqlDataSource.Create(database);

        await ReceiverStoreChecks.ContractAsync(new PostgresEInvoiceReceiverStore(source));
    }

    [Fact]
    public async Task A_replaced_copy_is_never_seen_half_way()
    {
        // [INVARIANT] "One transaction replaces the copy" (decision 6): while one instance replaces the list again and
        // again, 10000001 is on every list, so a reader on another instance always finds it, and a full copy's count.
        var database = await MigratedAsync();
        await using var writing = NpgsqlDataSource.Create(database);
        await using var reading = NpgsqlDataSource.Create(database);
        var writer = new PostgresEInvoiceReceiverStore(writing);
        var reader = new PostgresEInvoiceReceiverStore(reading);
        string[] small = ["10000001", "10000002"];
        string[] large = ["10000001", .. Enumerable.Range(20_000_000, 2_000).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture))];
        await writer.ReplaceAsync("fake", "live", small, Start, Ct);

        var replacing = Task.Run(
            async () =>
            {
                for (var i = 1; i <= 20; i++)
                {
                    await writer.ReplaceAsync("fake", "live", i % 2 == 0 ? small : large, Start.AddMinutes(i), Ct);
                }
            },
            Ct);
        var reads = 0;
        do
        {
            Assert.True(await reader.ContainsAsync("fake", "live", "10000001", Ct), "A number on both lists disappeared while the copy was replaced.");
            Assert.Contains((await reader.StatusAsync("fake", "live", Ct)).Count, new[] { small.Length, large.Length });
            reads++;
        }
        while (!replacing.IsCompleted);

        await replacing;
        Assert.True(reads > 1, "Test setup: the reads must overlap the replacements.");
    }

    [Fact]
    public async Task ES29b_the_same_stream_and_version_of_two_tenants_wait_apart()
    {
        // [SCENARIO] ES29b, with the rest of the store's contract.
        var database = await MigratedAsync();
        await using var source = NpgsqlDataSource.Create(database);

        await WaitStoreChecks.ContractAsync(new PostgresEInvoiceWaitStore(source));
    }

    [Fact]
    public async Task A_row_is_kept_whatever_the_operators_answer_contains()
    {
        // [INVARIANT] No blocking: the last error is text from outside. PostgreSQL cannot store a NUL character; a row that
        // could not be saved for one would stop the subscriber at that event for ever.
        var database = await MigratedAsync();
        await using var source = NpgsqlDataSource.Create(database);
        var store = new PostgresEInvoiceWaitStore(source);
        var row = WaitStoreChecks.Row(Tenant, "SI-1") with { LastError = "bad gateway\0 – õäöü" };

        await store.SaveAsync(row, Ct);

        var saved = Assert.Single(await store.ListAsync(Tenant, Ct));
        Assert.Equal(row with { LastError = saved.LastError }, saved);
        Assert.StartsWith("bad gateway", saved.LastError, StringComparison.Ordinal);
        Assert.EndsWith("– õäöü", saved.LastError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Waiting_rows_survive_the_server_and_another_instance_goes_on_with_them()
    {
        // [SCENARIO] "The rows survive a restart" (decision 11) with the real store: SI-1's request waits; another instance,
        // with its own connections, worker and pause, sends it in its first round and the row is gone for both.
        var database = await MigratedAsync();
        await using var first = NpgsqlDataSource.Create(database);
        await using var second = NpgsqlDataSource.Create(database);
        var clock = new TestClock(Start);
        var kernel = SeamKit.NewCompanyKernel(clock, SetUp(), SeamKit.Customer(SeamKit.Buyer1, "Beta AS", "10000001", country: SeamKit.Home), SeamKit.InvoiceTo(SeamKit.Buyer1), Send());
        var channel = new SeamChannel(clock);
        channel.GoDown();
        var before = new SendRig(kernel, clock, channel, waiting: new PostgresEInvoiceWaitStore(first), receivers: new PostgresEInvoiceReceiverStore(first));
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await before.DeliverAsync(SeamKit.Request(kernel))).Kind);

        channel.ComeUp();
        clock.Advance(TimeSpan.FromMinutes(2));
        var after = new SendRig(kernel, clock, channel, waiting: new PostgresEInvoiceWaitStore(second), receivers: new PostgresEInvoiceReceiverStore(second));

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await after.RoundAsync()).Kind);
        Assert.Empty(await before.RowsAsync());
    }
}

/// <summary>What every <see cref="IEInvoiceWaitStore"/> does, in memory and on PostgreSQL.</summary>
public static class WaitStoreChecks
{
    public static EInvoiceWaiting Row(TenantId tenant, string number, long version = 1) =>
        new(tenant, Outbound(number), version, Start, Start.AddMinutes(1), 1, "connection refused");

    public static async Task ContractAsync(IEInvoiceWaitStore store)
    {
        var tenantB = TenantWorkerIdsTests.TenantB;
        Assert.Empty(await store.ListAsync(Tenant, Ct));

        // The earliest due first, whatever the order they were saved in.
        var late = Row(Tenant, "SI-1") with { NextAt = Start.AddMinutes(15), Failures = 5 };
        var early = Row(Tenant, "SI-2") with { FirstFailureAt = Start.AddMinutes(3), NextAt = Start.AddMinutes(4) };
        var middle = Row(Tenant, "SI-2", version: 4) with { FirstFailureAt = Start.AddMinutes(2), NextAt = Start.AddMinutes(8), Failures = 3, LastError = "timeout after 120 s" };
        foreach (var row in new[] { late, early, middle })
        {
            await store.SaveAsync(row, Ct);
        }

        Assert.Equal([early, middle, late], await store.ListAsync(Tenant, Ct));

        // Another tenant's row of the same stream and version is another row.
        var other = Row(tenantB, "SI-1") with { FirstFailureAt = Start.AddHours(1), NextAt = Start.AddHours(2), Failures = 2, LastError = "their error" };
        await store.SaveAsync(other, Ct);
        Assert.Equal([other], await store.ListAsync(tenantB, Ct));
        Assert.Equal([early, middle, late], await store.ListAsync(Tenant, Ct));

        // A row says which environment it was made for (ES29k).
        var test = Row(Tenant, "SI-7") with { NextAt = Start.AddHours(3), Environment = "test" };
        await store.AddAsync(test, Ct);
        Assert.Equal([early, middle, late, test], await store.ListAsync(Tenant, Ct));
        await store.SaveAsync(test with { Failures = 2 }, Ct);
        Assert.Equal([early, middle, late, test with { Failures = 2 }], await store.ListAsync(Tenant, Ct));
        await store.RemoveAsync(Tenant, test.Stream, test.Version, Ct);

        // That the channel has answered (ES29p2) is learned when the row is added again or saved, and never forgotten.
        var asked = Row(Tenant, "SI-8") with { NextAt = Start.AddHours(4) };
        foreach (var learn in new Func<EInvoiceWaiting, CancellationToken, Task>[] { store.AddAsync, store.SaveAsync })
        {
            await store.AddAsync(asked, Ct);
            Assert.Equal([early, middle, late, asked], await store.ListAsync(Tenant, Ct));
            await learn(asked with { Answered = true }, Ct);
            Assert.Equal([early, middle, late, asked with { Answered = true }], await store.ListAsync(Tenant, Ct));
            await store.AddAsync(asked, Ct);
            await store.SaveAsync(asked with { Failures = 2 }, Ct);
            Assert.Equal([early, middle, late, asked with { Answered = true, Failures = 2 }], await store.ListAsync(Tenant, Ct));
            await store.RemoveAsync(Tenant, asked.Stream, asked.Version, Ct);
        }

        // Saved again, a row changes in place and keeps its first failure.
        await store.SaveAsync(late with { FirstFailureAt = Start.AddHours(5), NextAt = Start.AddMinutes(2), Failures = 6, LastError = "again" }, Ct);
        var changed = late with { NextAt = Start.AddMinutes(2), Failures = 6, LastError = "again" };
        Assert.Equal([changed, early, middle], await store.ListAsync(Tenant, Ct));
        Assert.Equal([other], await store.ListAsync(tenantB, Ct));

        // Removing touches one row; removing it again is nothing.
        await store.RemoveAsync(Tenant, late.Stream, late.Version, Ct);
        await store.RemoveAsync(Tenant, late.Stream, late.Version, Ct);
        Assert.Equal([early, middle], await store.ListAsync(Tenant, Ct));
        Assert.Equal([other], await store.ListAsync(tenantB, Ct));
        await store.RemoveAsync(Tenant, early.Stream, early.Version, Ct);
        Assert.Equal([middle], await store.ListAsync(Tenant, Ct));

        // A row that is saved after it was removed starts again.
        await store.SaveAsync(late with { FirstFailureAt = Start.AddHours(9) }, Ct);
        Assert.Contains(late with { FirstFailureAt = Start.AddHours(9) }, await store.ListAsync(Tenant, Ct));
    }
}
