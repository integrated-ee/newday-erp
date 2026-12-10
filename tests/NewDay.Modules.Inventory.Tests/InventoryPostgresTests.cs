using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Inventory.Tests.InventoryTestData;

namespace NewDay.Modules.Inventory.Tests;

/// <summary>One PostgreSQL 17 container for the inventory tests; every test makes its own database.</summary>
public sealed class InventoryPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// docs/specs/inventory.md §8 Concurrency (PostgreSQL), part A1: INV80, INV82–INV85, and the property that concurrent
/// postings on one hot bucket never take more than it held and are refused only <c>stock.insufficient</c> or
/// <c>stock.serial-*</c>, never a kernel conflict. Needs Docker (Testcontainers).
/// </summary>
public sealed class InventoryPostgresTests(InventoryPostgres postgres) : IClassFixture<InventoryPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<PostgresKernel> KernelAsync(params Command[] more)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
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
                _ => null,
            })
            .OfType<string>()];

    private static int Sequence(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], System.Globalization.CultureInfo.InvariantCulture);

    [Fact]
    public async Task INV80_two_issues_of_the_last_unit_exactly_one_commits_and_no_number_is_lost()
    {
        await using var pg = await KernelAsync();
        const int rounds = 12;
        for (var round = 0; round < rounds; round++)
        {
            await OkAsync(pg, Receipt(Nov(2), Main, RLine(W, 1m, 10m, A01)));
            var results = await Concurrently(pg, Issue(Nov(2), Main, ILine(W, 1m, A01)), Issue(Nov(2), Main, ILine(W, 1m, A01)));

            var winner = Assert.Single(results, r => r.Committed);
            Assert.Single(winner.Numbers);
            var loser = Assert.Single(results, r => !r.Committed);
            var error = Assert.Single(loser.Errors);
            Assert.Equal(("stock.insufficient", "lines[0].quantity"), (error.Code, error.Field));
            Assert.Equal(0m, NumberArg(error, "available"));
            Assert.Empty(loser.Numbers);
        }

        var numbers = await DocumentNumbersAsync(pg);
        Assert.Equal(Enumerable.Range(1, 2 * rounds), numbers.Select(Sequence).Order());
        var stock = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, W, Main));
        Assert.Equal((0m, 0.00m), (stock!.Quantity, stock.Value));
    }

    [Fact]
    public async Task INV82_the_same_serial_received_at_two_places_at_once_commits_once()
    {
        await using var pg = await KernelAsync();
        for (var round = 0; round < 8; round++)
        {
            var serial = $"SN-5{round}";
            var results = await Concurrently(pg,
                Receipt(Nov(2), Main, RLine(S, 1m, 300m, A01, serials: [serial])),
                Receipt(Nov(2), Shop, RLine(S, 1m, 300m, serials: [serial])));

            Assert.Single(results, r => r.Committed);
            var loser = Assert.Single(results, r => !r.Committed);
            Assert.Equal("stock.serial-in-stock", Assert.Single(loser.Errors).Code);
            Assert.Empty(loser.Numbers);

            var state = await StateAsync<StockSerialState>(pg, InventoryStreams.Serial(Company, S, serial));
            Assert.True(state!.InStock);
        }

        var main = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, S, Main));
        var shop = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, S, Shop));
        Assert.Equal(8m, (main?.Quantity ?? 0m) + (shop?.Quantity ?? 0m));
    }

    [Fact]
    public async Task INV83_issues_at_two_locations_both_commit_and_neither_reads_the_others_stock_stream()
    {
        await using var pg = await KernelAsync(Receipt(Nov(2), Main, RLine(W, 100m, 1m, A01)), Receipt(Nov(2), Shop, RLine(W, 100m, 1m)));
        var mainStream = InventoryStreams.Stock(Company, W, Main);
        var shopStream = InventoryStreams.Stock(Company, W, Shop);

        for (var round = 0; round < 15; round++)
        {
            var main = Issue(Nov(3), Main, ILine(W, 1m, A01));
            var shop = Issue(Nov(3), Shop, ILine(W, 1m));
            var results = await Concurrently(pg, main, shop);
            Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));

            var audits = await pg.FindAuditAsync(Ctx.Tenant, [main.CommandId, shop.CommandId], Ct);
            var mainReads = Assert.Single(audits, a => a.CommandId == main.CommandId).Reads.Select(r => r.Stream).ToArray();
            var shopReads = Assert.Single(audits, a => a.CommandId == shop.CommandId).Reads.Select(r => r.Stream).ToArray();
            Assert.Contains(mainStream, mainReads);
            Assert.DoesNotContain(shopStream, mainReads);
            Assert.Contains(shopStream, shopReads);
            Assert.DoesNotContain(mainStream, shopReads);
            Assert.DoesNotContain(mainReads, s => s.Category == mainStream.Category && s.Key.EndsWith(":" + Shop, StringComparison.Ordinal));
            Assert.DoesNotContain(shopReads, s => s.Category == mainStream.Category && s.Key.EndsWith(":" + Main, StringComparison.Ordinal));
        }

        Assert.Equal(85m, (await StateAsync<StockState>(pg, mainStream))!.Quantity);
        Assert.Equal(85m, (await StateAsync<StockState>(pg, shopStream))!.Quantity);
    }

    [Fact]
    public async Task INV84_an_update_of_tracking_and_the_first_receipt_cannot_both_win()
    {
        await using var pg = await KernelAsync();
        var outcomes = new List<string>();
        for (var round = 0; round < 10; round++)
        {
            var no = $"RACE{round}";
            await OkAsync(pg, Item(no, "Race item", "PCS"));
            var update = new UpdateItem(Id(), no, Tracking: ItemTracking.Lot);
            var receipt = Receipt(Nov(2), Shop, RLine(no, 1m, 1m));

            var results = await Concurrently(pg, update, receipt);
            var (u, r) = (results[0], results[1]);

            if (u.Committed)
            {
                Assert.False(r.Committed);
                Assert.Contains(r.Errors, e => e.Code == "stock.lot-required" && e.Field == "lines[0].lot");
                outcomes.Add("update");
            }
            else
            {
                Assert.True(r.Committed, $"One of the two must commit: {Json(u.Errors)} / {Json(r.Errors)}");
                Assert.Contains(u.Errors, e => e.Code == "item.locked-after-movements" && e.Field == "tracking");
                Assert.NotNull(await StateAsync<ItemMovedRow>(pg, InventoryStreams.ItemMoved(Company, no)));
                outcomes.Add("receipt");
            }
        }

        Assert.Equal(10, outcomes.Count);
    }

    [Fact]
    public async Task INV85_200_unpaced_issues_from_20_writers_take_exactly_the_150_on_hand()
    {
        await using var pg = await KernelAsync(Receipt(Nov(2), Main, RLine(W, 150m, 2.00m, A01)));

        var writers = Enumerable.Range(0, 20).Select(_ => Task.Run(async () =>
        {
            var results = new List<ExecutionResult>();
            for (var i = 0; i < 10; i++)
            {
                results.Add(await pg.ExecuteAsync(Ctx, CommandPlan.Of(Issue(Nov(3), Main, ILine(W, 1m, A01))), Ct));
            }

            return results;
        }, Ct));
        var all = (await Task.WhenAll(writers)).SelectMany(r => r).ToArray();

        Assert.Equal(150, all.Count(r => r.Committed));
        var refused = all.Where(r => !r.Committed).ToArray();
        Assert.Equal(50, refused.Length);
        Assert.All(refused, r => Assert.Equal("stock.insufficient", Assert.Single(r.Errors).Code));

        var stream = InventoryStreams.Stock(Company, W, Main);
        var stock = await StateAsync<StockState>(pg, stream);
        Assert.Equal((0m, 0.00m), (stock!.Quantity, stock.Value));

        // No bucket is negative at any commit: replay the movement rows in version order.
        var version = (await pg.GetStateAsync(Ctx.Tenant, stream, Ct))!.Version;
        Assert.Equal(151L, version);
        decimal running = 0;
        for (var v = 1; v <= version; v++)
        {
            var row = await StateAsync<StockMovementRow>(pg, InventoryStreams.Movement(Company, W, Main, v));
            running += row!.Lines.Sum(l => l.Quantity);
            Assert.True(running >= 0, $"After version {v} the bucket was {running}.");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Concurrent_issues_on_one_hot_bucket_never_take_more_than_it_held(int seed)
    {
        // The INV80–INV85 property over random interleavings: random holdings and random issue sizes.
        var random = new Random(seed);
        var held = random.Next(3, 12);
        await using var pg = await KernelAsync(Receipt(Nov(2), Main, RLine(W, held, 3.333333m, A01)));
        var issues = Enumerable.Range(0, random.Next(4, 12)).Select(_ => Issue(Nov(3), Main, ILine(W, random.Next(1, 4), A01))).ToArray();

        var results = await Concurrently(pg, issues);

        var taken = issues.Zip(results).Where(x => x.Second.Committed).Sum(x => x.First.Lines[0].Quantity);
        Assert.True(taken <= held, $"Took {taken} of {held}.");
        Assert.All(results.Where(r => !r.Committed), r => Assert.All(r.Errors, e => Assert.Equal("stock.insufficient", e.Code)));
        var stock = await StateAsync<StockState>(pg, InventoryStreams.Stock(Company, W, Main));
        Assert.Equal(held - taken, stock!.Quantity);
        Assert.True(stock.Quantity != 0 || stock.Value == 0m);
    }
}
