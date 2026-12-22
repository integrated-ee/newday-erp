using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using Npgsql;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 11 as decided on 22 Dec 2026: the store adds a row only for an event that
/// has none (<see cref="IEInvoiceWaitStore.AddAsync"/>), in memory and on PostgreSQL, and on PostgreSQL it says which tenants a
/// round has to go to. The rest of the store is in <see cref="WaitStoreChecks"/>. Needs Docker.
/// </summary>
public sealed class SendWaitStoreTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private static readonly TenantId TenantB = TenantWorkerIdsTests.TenantB;

    private async Task<NpgsqlDataSource> MigratedAsync()
    {
        var source = NpgsqlDataSource.Create(await postgres.CreateDatabaseAsync());
        await EInvoicePollLeaseSchema.MigrateAsync(source, Ct);
        return source;
    }

    [Fact]
    public Task In_memory_a_row_that_is_there_is_not_added_again() => AddingAsync(new InMemoryEInvoiceWaitStore());

    [Fact]
    public async Task On_postgres_a_row_that_is_there_is_not_added_again()
    {
        await using var source = await MigratedAsync();
        await AddingAsync(new PostgresEInvoiceWaitStore(source));
    }

    private static async Task AddingAsync(IEInvoiceWaitStore store)
    {
        var row = WaitStoreChecks.Row(Tenant, "SI-1") with { Failures = 4, NextAt = Start.AddMinutes(8), LastError = "timeout after 120 s" };
        await store.AddAsync(row, Ct);
        Assert.Equal([row], await store.ListAsync(Tenant, Ct));

        // The same event again: nothing changes. Another version, and the same event of another tenant, are other rows.
        await store.AddAsync(row with { FirstFailureAt = Start.AddHours(1), NextAt = Start.AddHours(1), Failures = 1, LastError = "bad gateway" }, Ct);
        Assert.Equal([row], await store.ListAsync(Tenant, Ct));
        var later = row with { Version = 2, NextAt = Start.AddMinutes(9) };
        var other = row with { Tenant = TenantB, Failures = 1, LastError = "their error" };
        await store.AddAsync(later, Ct);
        await store.AddAsync(other, Ct);
        Assert.Equal([row, later], await store.ListAsync(Tenant, Ct));
        Assert.Equal([other], await store.ListAsync(TenantB, Ct));

        // Once the row is gone the event may wait again, from the beginning.
        await store.RemoveAsync(Tenant, row.Stream, row.Version, Ct);
        await store.AddAsync(row with { FirstFailureAt = Start.AddHours(1), Failures = 1 }, Ct);
        Assert.Contains(row with { FirstFailureAt = Start.AddHours(1), Failures = 1 }, await store.ListAsync(Tenant, Ct));
        Assert.Equal([other], await store.ListAsync(TenantB, Ct));
    }

    [Fact]
    public async Task On_postgres_an_event_that_two_instances_add_at_once_has_one_row()
    {
        // [INVARIANT] One row per event: the old instance is still at an event that the new one was given again.
        await using var source = await MigratedAsync();
        var store = new PostgresEInvoiceWaitStore(source);
        var row = WaitStoreChecks.Row(Tenant, "SI-1");

        await Task.WhenAll(Enumerable.Range(1, 8).Select(i => Task.Run(() => store.AddAsync(row with { NextAt = Start.AddMinutes(i) }, Ct), Ct)));

        Assert.Equal(row.Stream, Assert.Single(await store.ListAsync(Tenant, Ct)).Stream);
    }

    [Fact]
    public async Task On_postgres_the_tenant_whose_send_is_due_longest_comes_first()
    {
        // [SCENARIO] Decision 11, "a round for each tenant": only tenants that have a row, each once, and none is behind the
        // same other one for ever.
        await using var source = await MigratedAsync();
        var store = new PostgresEInvoiceWaitStore(source);
        Assert.Empty(await store.TenantsAsync(Ct));
        await store.AddAsync(WaitStoreChecks.Row(Tenant, "SI-1") with { NextAt = Start.AddMinutes(9) }, Ct);
        await store.AddAsync(WaitStoreChecks.Row(Tenant, "SI-2") with { NextAt = Start.AddMinutes(2) }, Ct);
        await store.AddAsync(WaitStoreChecks.Row(TenantB, "SI-1") with { NextAt = Start.AddMinutes(5) }, Ct);
        Assert.Equal([Tenant, TenantB], await store.TenantsAsync(Ct));

        await store.SaveAsync(WaitStoreChecks.Row(Tenant, "SI-2") with { NextAt = Start.AddMinutes(12), Failures = 2 }, Ct);
        Assert.Equal([TenantB, Tenant], await store.TenantsAsync(Ct));

        await store.RemoveAsync(TenantB, WaitStoreChecks.Row(TenantB, "SI-1").Stream, 1, Ct);
        Assert.Equal([Tenant], await store.TenantsAsync(Ct));
    }
}
