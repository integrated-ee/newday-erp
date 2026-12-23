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
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalFits.ReversalFitsKit;

namespace NewDay.Modules.Manufacturing.Tests.ReversalFits;

/// <summary>
/// #922 on PostgreSQL (Testcontainers): the rule by the kernel's own count of names, the largest transfers go back, an old document
/// that is still too large waits for a raised limit (INV114), and books written before the change (INV115, INV116). Needs Docker.
/// <para>
/// <c>Fixtures/main-de9373e-documents.json.gz</c> is every table of a database (schema 21) that main at de9373e wrote: the givens
/// and <see cref="OldDocuments"/>. <c>Fixtures/main-de9373e-after-reversals.txt</c> is what the company held, and its trace rows,
/// after the same main also ran <see cref="Reversals"/> on it.
/// </para>
/// </summary>
public sealed class ReversalFitsPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    internal const string BooksFile = "main-de9373e-documents.json.gz";
    internal const string After = "main-de9373e-after-reversals.txt";
    private const int FixtureSchema = 21;

    private static readonly CommandContext Ctx = TestContexts.Default;

    internal static Task<PostgresKernel> OpenAsync(string database, int limit = Limit) =>
        PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow), MaxPlanFootprint = limit }, Ct);

    internal static async Task<ExecutionResult> OkAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    internal static async Task<string> HoldingsAsync(PostgresKernel kernel) =>
        Holdings(await kernel.StreamsAsync(Ct), (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry));

    private async Task<string> CompanyAsync(Doc doc)
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await OpenAsync(database, 1_000_000);
        foreach (var command in Givens().Concat(Before(doc)))
        {
            await OkAsync(kernel, command);
        }

        return database;
    }

    private static void AssertTooLarge(ExecutionResult result, int limit, string? command)
    {
        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((KernelErrorCodes.PlanTooLarge, null, "plan-footprint", null), (error.Code, error.Field, error.Rule, error.Suggestion));
        Assert.Equal(limit.ToString(CultureInfo.InvariantCulture), error.Args!["limit"]);
        Assert.Equal(command, error.Args["command"]);
    }

    [Theory]
    [InlineData(Kind.Receipt)]
    [InlineData(Kind.Transfer)]
    [InlineData(Kind.BinMove)]
    [InlineData(Kind.PurchaseReceipt)]
    [InlineData(Kind.SalesReturn)]
    [InlineData(Kind.Consumption)]
    [InlineData(Kind.Shipment)]
    [InlineData(Kind.PurchaseReturn)]
    [InlineData(Kind.CountSurplus)]
    public async Task INV110_the_smallest_limit_a_posting_fits_under_is_enough_for_its_reversal(Kind kind)
    {
        // [SCENARIO] INV110 by the kernel's own count: the smallest limit under which each of the two goes through. It is also the
        // number the other tests count; the kernel may read one name for an order's posting that its result does not list.
        var doc = new Doc(kind, new Ware(ItemTracking.Serial, CostingMethod.Standard), new Size(4, 2, 2), Bins: true) { More = [(new Ware(ItemTracking.Lot, CostingMethod.Fifo), new Size(2, 2, 3))] };
        var database = await CompanyAsync(doc);
        async Task<ExecutionResult> TryAsync(Command command, int limit)
        {
            await using var kernel = await OpenAsync(database, limit);
            return await kernel.SimulateAsync(Ctx, CommandPlan.Of(command), Ct);
        }

        async Task<(ExecutionResult Result, int Needed)> RunAsync(Command command)
        {
            await using var kernel = await OpenAsync(database, 1_000_000);
            var simulated = await kernel.SimulateAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(simulated.Succeeded, Json(simulated.Errors));
            var counted = Names(kernel.Catalog, await kernel.StreamsAsync(Ct), simulated).Count;
            var needed = (await TryAsync(command, counted)).Succeeded ? counted : counted + 1;
            Assert.True((await TryAsync(command, needed)).Succeeded, $"{ContractNameAttribute.Of(command.GetType())} needs more than the {counted} names counted and one.");
            AssertTooLarge(await TryAsync(command, needed - 1), needed - 1, ContractNameAttribute.Of(command.GetType()));
            return (await OkAsync(kernel, command), needed);
        }

        var (posted, posting) = await RunAsync(Posting(doc));
        var (_, reversal) = await RunAsync(Reversal(doc, posted));
        Assert.True(reversal <= posting, $"{doc}: {posting} names to post, {reversal} to reverse.");
    }

    [Theory]
    [InlineData(ItemTracking.Lot, 499, 1)]
    [InlineData(ItemTracking.Serial, 100, 14)]
    public async Task INV112_the_largest_transfers_go_back_under_the_default_limit(ItemTracking tracking, int items, int units)
    {
        // [SCENARIO] INV112 on PostgreSQL.
        var doc = new Doc(Kind.Transfer, new Ware(tracking, CostingMethod.Fifo), new Size(items, 1, units));
        await using var kernel = await OpenAsync(await CompanyAsync(doc));
        var (holdings, trace) = (await HoldingsAsync(kernel), TraceRows(await kernel.StreamsAsync(Ct)));

        await OkAsync(kernel, Reversal(doc, await OkAsync(kernel, Posting(doc))));

        Assert.Equal(holdings, await HoldingsAsync(kernel));
        Assert.Equal(trace, TraceRows(await kernel.StreamsAsync(Ct)));
    }

    [Fact]
    public async Task INV114_an_old_document_that_is_still_too_large_is_refused_with_nothing_written_and_goes_back_with_a_raised_limit()
    {
        // [SCENARIO] INV114: a transfer of 100 items with 2,000 serial numbers, posted when no limit held it.
        var doc = new Doc(Kind.Transfer, new Ware(ItemTracking.Serial, CostingMethod.Fifo), new Size(100, 1, 20));
        var database = await CompanyAsync(doc);
        string holdings;
        Command reversal;
        await using (var before = await OpenAsync(database, 1_000_000))
        {
            holdings = await HoldingsAsync(before);
            reversal = Reversal(doc, await OkAsync(before, Posting(doc)));
        }

        await using (var kernel = await OpenAsync(database))
        {
            var log = (await kernel.ReadLogAsync(Ct)).Count;
            var (moved, streams) = (await HoldingsAsync(kernel), (await kernel.StreamsAsync(Ct)).Count);
            AssertTooLarge(await kernel.SimulateAsync(Ctx, CommandPlan.Of(reversal), Ct), Limit, "stock.reverse");
            AssertTooLarge(await kernel.ExecuteAsync(Ctx, CommandPlan.Of(reversal), Ct), Limit, "stock.reverse");
            Assert.Equal(log, (await kernel.ReadLogAsync(Ct)).Count);
            Assert.Equal((moved, streams), (await HoldingsAsync(kernel), (await kernel.StreamsAsync(Ct)).Count));
        }

        // The highest the operator may set, and the same command again.
        await using var raised = await OpenAsync(database, 7_800);
        await OkAsync(raised, reversal);
        Assert.Equal(holdings, await HoldingsAsync(raised));
    }

    // --- books of before -----------------------------------------------------------------------------------------------------------

    /// <summary>Documents of every kind the change touches, then a new standard cost for BOARD (4.00 to 5.00) that revalues them.</summary>
    internal static Command[] OldDocuments() =>
    [
        new CreateLocation(Id(), Binned, "Binned", BinsRequired: true, Bins: [A1, A2]),
        // ST-1, and ST-2: a transfer of a lot, a serial number and plain goods.
        StockIn(Nov(2), Plant, RLine(R, 10m, 8.00m, "L-1"), new StockReceiptLine(Ctrl, 2m, 200.00m, Serials: ["C-1", "C-2"]), RLine(W, 10m, 2.00m)),
        new PostStockTransfer(Id(), Nov(3), Plant, Shop, [new StockTransferLine(R, 4m, Lot: "L-1"), new StockTransferLine(Ctrl, 1m, Serials: ["C-1"]), new StockTransferLine(W, 3m)]),
        // ST-3, and ST-4: a bin move of a lot and a serial number.
        StockIn(Nov(2), Binned, new StockReceiptLine(R, 5m, 8.00m, A1, "L-2"), new StockReceiptLine(Ctrl, 1m, 200.00m, A1, Serials: ["C-3"])),
        new MoveStockBins(Id(), Nov(3), Binned, [new StockBinMoveLine(R, 5m, A1, A2, "L-2"), new StockBinMoveLine(Ctrl, 1m, A1, A2, Serials: ["C-3"])]),
        // ST-5: a receipt of standard goods at another price. ST-6: an opening receipt whose standard value is rounded.
        StockIn(Nov(4), Shop, RLine(B, 100m, 4.50m)),
        new PostStockReceipt(Id(), Nov(4), SubV3, [RLine(Nut, 10m, 0.50m), RLine(B, 7m, 3.00m)], Opening: true),
        // GR-1: a purchase receipt of standard goods, plain, with a lot and with serial numbers.
        Po(V1, Nov(2), Plant, PoLine(B, 50m, 4.20m), PoLine(T, 5m, 60.00m), PoLine(Ms, 2m, 600.00m)),
        IssuePo("PO-1"),
        new PostPurchaseReceipt(Id(), "PO-1", Nov(5), [RcLine(1, 50m), RcLine(2, 5m, "T-1"), new PurchaseReceiptLineInput(3, 2m, Serials: ["M-1", "M-2"])]),
        // ST-7, SO-1, SH-1, and the customer's return of the standard goods.
        StockIn(Nov(5), Shop, RLine(T, 4m, 50.00m, "T-2"), RLine(B, 30m, 4.00m)),
        new CreateSalesOrder(Id(), C1, Nov(5), Shop, [new SalesOrderLineInput(B, 20m, 10.00m), new SalesOrderLineInput(T, 3m, 100.00m)]),
        new ReleaseSalesOrder(Id(), "SO-1"),
        new PostSalesShipment(Id(), "SO-1", Nov(6), [new SalesShipmentLineInput(1, 20m), new SalesShipmentLineInput(2, 3m, Lot: "T-2")]),
        new PostSalesReturnReceipt(Id(), C1, Nov(7), [new SalesReturnReceiptLineInput("SH-1", 1, 20m), new SalesReturnReceiptLineInput("SH-1", 2, 2m, Lot: "T-2")]),
        CostVersion(Std2027, Nov(10), "Standards 2027"),
        Set(Std2027, B, 5.00m),
        Activate(B, Std2027, Nov(10)),
    ];

    /// <summary>Every document of <see cref="OldDocuments"/> that can go back, reversed on 12 Nov.</summary>
    internal static Command[] Reversals(string returnNo) =>
    [
        new ReverseSalesReturnReceipt(Id(), returnNo, Nov(12)),
        new ReversePurchaseReceipt(Id(), "GR-1", Nov(12)),
        .. new[] { "ST-2", "ST-4", "ST-5", "ST-6" }.Select(no => new ReverseStockDocument(Id(), no, Nov(12))),
    ];

    internal static string ReturnNo(IEnumerable<RecordedEvent> log) => log.Select(e => e.Event).OfType<SalesReturnReceiptPosted>().Single().No;

    internal static string FixtureFile(string name) => Path.Combine(AppContext.BaseDirectory, "ReversalFits", "Fixtures", name);

    private static async Task<string> AfterAsync() => (await File.ReadAllTextAsync(FixtureFile(After), Ct)).ReplaceLineEndings("\n").Trim();

    internal static async Task<string> SnapshotAsync(PostgresKernel kernel) => await HoldingsAsync(kernel) + "\n" + TraceRows(await kernel.StreamsAsync(Ct));

    private async Task<string> DatabaseOfBeforeAsync()
    {
        await using var file = File.OpenRead(FixtureFile(BooksFile));
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var dump = (await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(gzip, cancellationToken: Ct))!;
        Assert.Equal(FixtureSchema.ToString(CultureInfo.InvariantCulture), dump["$schema"]);
        var database = await postgres.CreateDatabaseAsync();
        await using var source = NpgsqlDataSource.Create(database);
        await KernelSchema.MigrateToAsync(source, FixtureSchema, Ct);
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

    [Fact]
    public async Task INV116_documents_posted_before_the_change_go_back_as_they_did_and_a_replay_agrees()
    {
        // [SCENARIO] INV116: their lines do not carry the value, so it is read as before.
        await using var kernel = await OpenAsync(await DatabaseOfBeforeAsync());
        foreach (var command in Reversals(ReturnNo(await kernel.ReadLogAsync(Ct))))
        {
            await OkAsync(kernel, command);
        }

        Assert.Equal(await AfterAsync(), await SnapshotAsync(kernel));
        Assert.Equal(Holdings(await kernel.StreamsAsync(Ct), []), Holdings(await kernel.ReplayAsync(Ct), []));
        Assert.Equal(TraceRows(await kernel.StreamsAsync(Ct)), TraceRows(await kernel.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task INV115_documents_posted_after_the_change_go_back_to_the_same_cent_also_when_the_standard_changed_in_between()
    {
        // [SCENARIO] INV115: the same documents posted by the current code, whose lines carry the value they moved.
        await using var kernel = await OpenAsync(await postgres.CreateDatabaseAsync());
        foreach (var command in Givens().Concat(OldDocuments()))
        {
            await OkAsync(kernel, command);
        }

        foreach (var command in Reversals(ReturnNo(await kernel.ReadLogAsync(Ct))))
        {
            var before = await kernel.StreamsAsync(Ct);
            var result = await OkAsync(kernel, command);

            // Every standard item's own movements are its new one only: the received one is no longer read.
            if (command is not ReverseStockDocument { DocumentNo: "ST-2" or "ST-4" })
            {
                var movements = Names(kernel.Catalog, before, result).Where(n => n.StartsWith("inventory.movement", StringComparison.Ordinal)).ToArray();
                Assert.Equal(Emitted<StockMovementPosted>(result).Length, movements.Length);
            }
        }

        Assert.Equal(await AfterAsync(), await SnapshotAsync(kernel));
    }
}
