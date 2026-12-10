using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>
/// The review of PR #457 on PostgreSQL (needs Docker): <c>inventory.setup-warnings</c> through a real
/// <see cref="ReadScope"/> over the PostgreSQL kernel (not the in-memory paging probe), including behind a wrapped state
/// store as the host builds it, and failing loudly when no committed reads are reachable; and INV83 extended, a lot
/// receipt at MAIN racing a lot issue at SHOP.
/// </summary>
public sealed class InventoryPostgresReadTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>A company on pack 11 whose 1500 was renamed (INV19a), upgraded to the current pack, on PostgreSQL.</summary>
    private async Task<PostgresKernel> RenamedAndUpgradedAsync()
    {
        var older = new OlderEstonianPack();
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), [.. TestModules(), older], new PostgresKernelOptions(), Ct);
        await OkAsync(pg, NewCompany());
        await OkAsync(pg, ApplyPack());
        await OkAsync(pg, new UpdateAccount(Id(), InventoryAccount, Name: "Prepayments"));
        older.Active = false;
        var upgrade = await OkAsync(pg, ApplyPack());
        Assert.DoesNotContain(upgrade.Steps, s => s.Command is SetInventoryPostingSetup { ProductGroup: Goods });
        return pg;
    }

    private static async Task<InventorySetupWarningRow[]> WarningsAsync(PostgresKernel pg, ReadScope scope)
    {
        var query = Assert.Single(pg.Catalog.Queries, q => q.Name == InventoryReadNames.SetupWarnings);
        var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 50), Ct);
        return [.. page.Rows.Cast<InventorySetupWarningRow>()];
    }

    private static void AssertNotApplied(InventorySetupWarningRow[] rows)
    {
        var warning = Assert.Single(rows, w => w.Code == "inventory.setup-not-applied");
        Assert.Equal((Goods, InventoryAccount), (warning.Args["productGroup"], warning.Args["account"]));
    }

    [Fact]
    public async Task INV19a_on_postgres_the_setup_warnings_query_over_the_kernels_read_scope_shows_setup_not_applied()
    {
        await using var pg = await RenamedAndUpgradedAsync();
        var scope = new ReadScope(Ctx.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
        AssertNotApplied(await WarningsAsync(pg, scope));
    }

    [Fact]
    public async Task INV19a_on_postgres_the_warning_shows_behind_a_wrapped_state_store_when_the_host_services_have_the_kernel()
    {
        // The host hands reads a decorated state store; the committed reads come from its services.
        await using var pg = await RenamedAndUpgradedAsync();
        var scope = new ReadScope(Ctx.Tenant, Company, new WrappedStateStore(pg), new WrappedReadModels(pg.ReadModels), new ExplainService(pg.Catalog, pg))
        {
            Services = new KernelServices(pg),
        };
        AssertNotApplied(await WarningsAsync(pg, scope));
    }

    [Fact]
    public async Task The_setup_warnings_query_fails_loudly_rather_than_answering_empty_when_no_committed_reads_are_reachable()
    {
        // Neither the state store, the read models nor the services offer committed reads: an empty list would tell the
        // accountant that GOODS was set up when it was not.
        await using var pg = await RenamedAndUpgradedAsync();
        var scope = new ReadScope(Ctx.Tenant, Company, new WrappedStateStore(pg), new WrappedReadModels(pg.ReadModels), new ExplainService(pg.Catalog, pg));

        await Assert.ThrowsAnyAsync<Exception>(() => WarningsAsync(pg, scope));
    }

    [Fact]
    public async Task INV83_a_lot_receipt_at_MAIN_racing_a_lot_issue_at_SHOP_both_commit_without_reading_the_lot_rows_version()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Append(Receipt(Nov(2), Shop, RLine(P, 100m, 4.20m, lot: "L-1"))))
        {
            await OkAsync(pg, command);
        }

        var lot = InventoryStreams.Lot(Company, P, "L-1");
        for (var round = 0; round < 10; round++)
        {
            var receipt = Receipt(Nov(3), Main, RLine(P, 1m, 4.20m, A01, lot: "L-1"));
            var issue = Issue(Nov(3), Shop, ILine(P, 1m, lot: "L-1"));
            var results = await Task.WhenAll(new Command[] { receipt, issue }.Select(c => Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(c), Ct), Ct)));
            Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));

            var audit = Assert.Single(await pg.FindAuditAsync(Ctx.Tenant, [receipt.CommandId], Ct));
            Assert.DoesNotContain(audit.Reads, r => r.Kind == AuditReadKind.Version && r.Stream == lot);
        }

        var main = (await pg.GetStateAsync(Ctx.Tenant, InventoryStreams.Stock(Company, P, Main), Ct))?.State as StockState;
        var shop = (await pg.GetStateAsync(Ctx.Tenant, InventoryStreams.Stock(Company, P, Shop), Ct))?.State as StockState;
        Assert.Equal((10m, 90m), (main!.Quantity, shop!.Quantity));
    }

    /// <summary>A decorator that offers only <see cref="IStateStore"/>, as a host's instrumented store does.</summary>
    private sealed class WrappedStateStore(IStateStore inner) : IStateStore
    {
        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            inner.GetStateAsync(tenant, stream, cancellationToken);

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
    }

    /// <summary>A decorator that offers only <see cref="IReadModelStore"/>.</summary>
    private sealed class WrappedReadModels(IReadModelStore inner) : IReadModelStore
    {
        public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
            where TRow : class => inner.GetAsync<TRow>(model, key, cancellationToken);

        public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
            where TRow : class => inner.ListAsync<TRow>(model, after, limit, cancellationToken);

        public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) =>
            inner.StatusAsync(model, cancellationToken);
    }

    /// <summary>Host services that resolve the kernel under any interface it implements (IKernel, ICommittedReads, …).</summary>
    private sealed class KernelServices(object kernel) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType.IsInstanceOfType(kernel) ? kernel : null;
    }
}
