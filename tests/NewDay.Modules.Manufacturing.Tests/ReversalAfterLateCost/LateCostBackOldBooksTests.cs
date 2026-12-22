using System.Globalization;
using System.IO.Compression;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost;

/// <summary>
/// Found in the review of #911 (COST93): average goods that were brought back in books of before the fix, and a late cost after it. The
/// old rows do not say that a transfer or a return was reversed. Needs Docker.
/// </summary>
public sealed class LateCostBackOldBooksTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Fixture = "main-9902149-average-goods-back.json.gz";
    private const string Second = "WIDGET-2";

    private static readonly CommandContext Ctx = TestContexts.Default;

    /// <summary>
    /// What <see cref="Fixture"/> holds, written and costed by main at 9902149, before the fix. All 10 WIDGET to SHOP and back. Of
    /// 10 WIDGET-2, 4 shipped, 1 returned and 7 issued, so all are gone; 10 more received; then the return reversed.
    /// </summary>
    internal static Command[] History() =>
    [
        .. BoughtGoods(),
        Item(Second, "Widget 2", "PCS", Goods, CostingMethod.Average),
        Po(V1, Nov(2), Plant, PoLine(Second, 10m, 2.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(2), RcLine(1, 10m)),
        new PostStockTransfer(Id(), Nov(5), Plant, Shop, [new StockTransferLine(W, 10m)]), new ReverseStockDocument(Id(), "ST-3", Nov(6)),
        new CreateSalesOrder(Id(), C1, Nov(5), Plant, [new SalesOrderLineInput(Second, 4m, 100.00m)]), new ReleaseSalesOrder(Id(), "SO-1"),
        new PostSalesShipment(Id(), "SO-1", Nov(5), [new SalesShipmentLineInput(1, 4m)]),
        new PostSalesReturnReceipt(Id(), C1, Nov(6), [new SalesReturnReceiptLineInput("SH-1", 1, 1m)]),
        StockOut(Nov(7), Plant, ILine(Second, 7m)),
        Po(V1, Nov(8), Plant, PoLine(Second, 10m, 2.00m)), IssuePo("PO-6"), Receive("PO-6", Nov(8), RcLine(1, 10m)),
        new ReverseSalesReturnReceipt(Id(), "SRT-1", Nov(9)),
    ];

    [Fact]
    public async Task COST93_a_late_cost_after_the_upgrade_finds_what_was_brought_back_before_it()
    {
        // [SCENARIO] COST93. The takes of each receipt are its whole quantity before the line that brought goods back or took
        // them out again is reached.
        var database = await LoadAsync(postgres);
        await using var kernel = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        await CostAsync(kernel);
        var issues = await BalanceAsync(kernel, Adjustment);
        Assert.Equal((20.00m, 0m, 18.00m, 0m), await BooksAsync());

        await RunAsync(ChargeInvoice(V4, "F-1", Nov(10), "GR-5", 2, 5.00m));

        // Before the fix: PLANT 20.00, and 5.00 at SHOP, which has no stock.
        Assert.Equal((25.00m, 0m, 18.00m, 0m), await BooksAsync());

        await RunAsync(ChargeInvoice(V4, "F-2", Nov(10), "GR-6", 1, 5.00m));

        // 4 are with the customer (2.00), 6 of the 7 issued are of this receipt (3.00).
        Assert.Equal((25.00m, 0m, 18.00m, 2.00m), await BooksAsync());
        Assert.Equal(3.00m, await BalanceAsync(kernel, Adjustment) - issues);

        async Task<(decimal, decimal, decimal, decimal)> BooksAsync() =>
        (
            await BalanceAsync(kernel, InventoryAccount, new StockRef(W, Plant)), await BalanceAsync(kernel, InventoryAccount, new StockRef(W, Shop)),
            await BalanceAsync(kernel, InventoryAccount, new StockRef(Second, Plant)), await BalanceAsync(kernel, Cogs));

        async Task RunAsync(Command command)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, Json(result.Errors));
            await CostAsync(kernel);
        }
    }

    internal static async Task CostAsync(PostgresKernel kernel)
    {
        var (costing, production) = (new CostingWorker(kernel, kernel, Ctx.Tenant), new ProductionCostingWorker(kernel, kernel, Ctx.Tenant));
        var delivered = 0;
        for (var log = await kernel.ReadLogAsync(Ct); delivered < log.Count; log = await kernel.ReadLogAsync(Ct))
        {
            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    private static async Task<decimal> BalanceAsync(PostgresKernel kernel, string account, StockRef? stock = null) =>
        (await kernel.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == account && (stock is null || l.Stock == stock)).Sum(l => l.Amount.Amount);

    /// <summary>The fixture's database, loaded as COST91's (<see cref="LateCostBackPostgresTests"/>).</summary>
    internal static async Task<string> LoadAsync(ManufacturingPostgres postgres, string folder = "ReversalAfterLateCost", string fixture = Fixture)
    {
        await using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, folder, "Fixtures", fixture));
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var dump = (await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(gzip, cancellationToken: Ct))!;
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await KernelSchema.MigrateToAsync(source, int.Parse(dump["$schema"], CultureInfo.InvariantCulture), Ct);
        await using var connection = await source.OpenConnectionAsync(Ct);
        await using (var replica = new NpgsqlCommand("SET session_replication_role = replica", connection))
        {
            await replica.ExecuteNonQueryAsync(Ct);
        }

        foreach (var (table, rows) in dump.Where(t => !t.Key.StartsWith('$') && t.Key != "kernel_schema_version"))
        {
            await using var insert = new NpgsqlCommand($"DELETE FROM \"{table}\"; INSERT INTO \"{table}\" SELECT * FROM json_populate_recordset(null::\"{table}\", @rows::json)", connection);
            insert.Parameters.AddWithValue("rows", rows);
            await insert.ExecuteNonQueryAsync(Ct);
        }

        await using (var sequences = new NpgsqlCommand(
            """
            DO $$
            DECLARE c record;
            BEGIN
              FOR c IN SELECT table_name, column_name FROM information_schema.columns
                        WHERE table_schema = 'public' AND column_default LIKE 'nextval%' LOOP
                EXECUTE format('SELECT setval(pg_get_serial_sequence(%L, %L), coalesce((SELECT max(%I) FROM %I), 0) + 1, false)',
                               c.table_name, c.column_name, c.column_name, c.table_name);
              END LOOP;
            END $$;
            SET session_replication_role = origin;
            """, connection))
        {
            await sequences.ExecuteNonQueryAsync(Ct);
        }

        var keyStore = PostgresPersonalDataKeyStore.DefaultConnectionString(database);
        await PostgresPersonalDataKeyStore.CreateAsync(keyStore, Ct);
        await using var keys = NpgsqlDataSource.Create(keyStore);
        await using var key = keys.CreateCommand("INSERT INTO personal_data_key SELECT * FROM json_populate_recordset(null::personal_data_key, @rows::json)");
        key.Parameters.AddWithValue("rows", dump["$keys"]);
        await key.ExecuteNonQueryAsync(Ct);
        return database;
    }
}
