using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.A2.InventoryA2TestData;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests.A2;

/// <summary>
/// docs/specs/inventory.md §8 Concurrency (PostgreSQL), part A2: INV81 and INV83b, and the hot-bucket property with
/// transfers and bin moves in the mix: concurrent postings never take more than the bucket held and are refused only
/// <c>stock.insufficient</c>, never a kernel conflict. Needs Docker (Testcontainers); every test makes its own database.
/// </summary>
public sealed class InventoryA2PostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<PostgresKernel> KernelAsync(params Command[] more)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), A2Modules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(more))
        {
            await OkAsync(pg, command);
        }

        return pg;
    }

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static Task<ExecutionResult[]> Concurrently(PostgresKernel pg, params Command[] commands) =>
        Task.WhenAll(commands.Select(c => Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(c), Ct), Ct)));

    private static async Task<T?> StateAsync<T>(PostgresKernel pg, StreamId stream)
        where T : class =>
        (await pg.GetStateAsync(Ctx.Tenant, stream, Ct))?.State as T;

    private static async Task<string[]> DocumentNumbersAsync(PostgresKernel pg) =>
        [.. (await pg.ReadLogAsync(Ct)).Select(e => e.Event switch
            {
                StockReceiptPosted r => r.No,
                StockIssuePosted i => i.No,
                StockTransferPosted t => t.No,
                StockBinsMoved m => m.No,
                StockCountPosted c => c.No,
                _ => null,
            })
            .OfType<string>()];

    private static int Sequence(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<decimal> StockBalanceAsync(PostgresKernel pg, string item, string location) =>
        (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && l.Account == InventoryAccount && l.Stock == new StockRef(item, location))
            .Sum(l => l.Amount.Amount);

    [Fact]
    public async Task INV81_an_issue_and_a_transfer_of_the_last_unit_exactly_one_commits()
    {
        await using var pg = await KernelAsync();
        const int rounds = 12;
        var transfers = 0;
        for (var round = 0; round < rounds; round++)
        {
            await OkAsync(pg, Receipt(Nov(2), Main, RLine(W, 1m, 10m, A01)));
            var results = await Concurrently(pg, Issue(Nov(2), Main, ILine(W, 1m, A01)), Transfer(Nov(2), Main, Shop, TLine(W, 1m, fromBin: A01)));

            var winner = Assert.Single(results, r => r.Committed);
            Assert.Single(winner.Numbers);
            transfers += results[1].Committed ? 1 : 0;
            var loser = Assert.Single(results, r => !r.Committed);
            var error = Assert.Single(loser.Errors);
            Assert.Equal(("stock.insufficient", "lines[0].quantity"), (error.Code, error.Field));
            Assert.Equal(0m, NumberArg(error, "available"));
            Assert.Empty(loser.Numbers);
        }

        // No number is lost: the loser draws none.
        var numbers = await DocumentNumbersAsync(pg);
        Assert.Equal(Enumerable.Range(1, 2 * rounds), numbers.Select(Sequence).Order());

        var main = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, W, Main));
        Assert.Equal((0m, 0.00m), (main!.Quantity, main.Value));
        var shop = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, W, Shop));
        Assert.Equal((transfers, transfers * 10.00m), (shop?.Quantity ?? 0m, shop?.Value ?? 0m));
        Assert.Equal(0.00m, await StockBalanceAsync(pg, W, Main));
        Assert.Equal(transfers * 10.00m, await StockBalanceAsync(pg, W, Shop));
    }

    [Fact]
    public async Task INV81_two_transfers_of_the_last_serial_to_different_places_exactly_one_commits()
    {
        await using var pg = await KernelAsync(Receipt(Nov(2), Main, RLine(S, 1m, 300m, A01, serials: ["SN-7"])));

        var results = await Concurrently(pg,
            Transfer(Nov(3), Main, Shop, TLine(S, 1m, fromBin: A01, serials: ["SN-7"])),
            Move(Nov(3), Main, MLine(S, 1m, A01, A02, serials: ["SN-7"])));

        Assert.Single(results, r => r.Committed);
        var loser = Assert.Single(results, r => !r.Committed);
        Assert.All(loser.Errors, e => Assert.True(e.Code is "stock.insufficient" or "stock.serial-not-in-stock", e.Code));
        var serial = await StateAsync<StockSerialState>(pg, InventoryStreams.Serial(Company, S, "SN-7"));
        Assert.True(serial!.InStock);
    }

    [Fact]
    public async Task INV83b_on_PostgreSQL_the_transfer_in_sets_firstOfStream_only_and_the_directory_lists_each_stream_once()
    {
        await using var pg = await KernelAsync();

        var w = Assert.Single(Emitted<StockMovementPosted>(await OkAsync(pg, Receipt(Nov(2), Main, RLine(W, 1m, 1m, A01)))));
        var wShop = Assert.Single(Emitted<StockMovementPosted>(await OkAsync(pg, Receipt(Nov(2), Shop, RLine(W, 1m, 1m)))));
        var p = Assert.Single(Emitted<StockMovementPosted>(await OkAsync(pg, Receipt(Nov(3), Main, RLine(P, 2m, 1m, A01, lot: "L-1")))));
        var transfer = await OkAsync(pg, Transfer(Nov(3), Main, Shop, TLine(P, 1m, fromBin: A01, lot: "L-1")));

        Assert.Equal((1L, true, true), (w.Version, w.FirstOfStream, w.FirstOfItem));
        Assert.Equal((1L, true, false), (wShop.Version, wShop.FirstOfStream, wShop.FirstOfItem));
        Assert.Equal((1L, true, true), (p.Version, p.FirstOfStream, p.FirstOfItem));
        var @out = MovementOf(transfer, P, Main);
        var @in = MovementOf(transfer, P, Shop);
        Assert.Equal((2L, false, false), (@out.Version, @out.FirstOfStream, @out.FirstOfItem));
        Assert.Equal((1L, true, false), (@in.Version, @in.FirstOfStream, @in.FirstOfItem));

        // The committed log carries the same flags.
        var logged = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<StockMovementPosted>().Where(m => m.DocumentNo == "ST-4").ToArray();
        Assert.Equal(new[] { (Main, false, false), (Shop, true, false) }, logged.Select(m => (m.LocationCode, m.FirstOfStream, m.FirstOfItem)).OrderBy(m => m.LocationCode, StringComparer.Ordinal));

        var directory = await StateAsync<StockDirectoryRow>(pg, InventoryStreams.Directory(Company));
        Assert.Equal(new[] { (P, Main), (P, Shop), (W, Main), (W, Shop) }, directory!.Entries.Select(e => (e.ItemNo, e.LocationCode)).Order());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Concurrent_issues_transfers_and_bin_moves_on_one_hot_bucket_never_take_more_than_it_held(int seed)
    {
        var random = new Random(seed);
        var held = random.Next(3, 12);
        await using var pg = await KernelAsync(Receipt(Nov(2), Main, RLine(W, held, 3.333333m, A01)));
        var commands = Enumerable.Range(0, random.Next(5, 12)).Select(_ =>
        {
            var quantity = random.Next(1, 4);
            return (random.Next(3)) switch
            {
                0 => (Command)Issue(Nov(3), Main, ILine(W, quantity, A01)),
                1 => Transfer(Nov(3), Main, Shop, TLine(W, quantity, fromBin: A01)),
                _ => Move(Nov(3), Main, MLine(W, quantity, A01, A02)),
            };
        }).ToArray();

        var results = await Concurrently(pg, commands);

        decimal Taken(Command c) => c switch
        {
            PostStockIssue i => i.Lines[0].Quantity,
            PostStockTransfer t => t.Lines[0].Quantity,
            MoveStockBins m => m.Lines[0].Quantity,
            _ => 0m,
        };
        var taken = commands.Zip(results).Where(x => x.Second.Committed).Sum(x => Taken(x.First));
        Assert.True(taken <= held, $"Took {taken} of {held}.");
        Assert.All(results.Where(r => !r.Committed), r => Assert.All(r.Errors, e => Assert.Equal("stock.insufficient", e.Code)));

        var main = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, W, Main));
        var moved = commands.Zip(results).Where(x => x.Second.Committed && x.First is MoveStockBins).Sum(x => Taken(x.First));
        var transferred = commands.Zip(results).Where(x => x.Second.Committed && x.First is PostStockTransfer).Sum(x => Taken(x.First));
        Assert.Equal(held - taken, main!.Buckets.Where(b => b.Bin == A01).Sum(b => b.Quantity));
        Assert.Equal(moved, main.Buckets.Where(b => b.Bin == A02).Sum(b => b.Quantity));
        var shop = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, W, Shop));
        Assert.Equal(transferred, shop?.Quantity ?? 0m);

        // Inventory account = value on hand per stock reference, and value is conserved by transfers and moves.
        Assert.Equal(main.Value, await StockBalanceAsync(pg, W, Main));
        Assert.Equal(shop?.Value ?? 0m, await StockBalanceAsync(pg, W, Shop));
        Assert.True(main.Quantity != 0 || main.Value == 0m);
    }
}
