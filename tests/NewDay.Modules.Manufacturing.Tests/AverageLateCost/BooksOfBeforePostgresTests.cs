using System.IO.Compression;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// Books that main wrote before #911 and #923, and that go on with this code. Each file has 12 random bookings of WIDGET (average) on top of
/// <see cref="Widgets"/>: received, moved, issued, shipped, consumed, returned and reversed at PLANT, SHOP and STORE, with late costs; in the odd files
/// the last 4 are not costed. The files are from the reviewer of #923.
/// </summary>
public sealed class BooksOfBeforePostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly string[] Places = [Plant, Shop, Store];

    public static TheoryData<int> Files => [.. Enumerable.Range(0, 8)];

    private static async Task<string[]> DocumentsAsync(string path)
    {
        await using var file = File.OpenRead(Path.Combine(AppContext.BaseDirectory, path));
        await using var gzip = new GZipStream(file, CompressionMode.Decompress);
        var dump = await JsonSerializer.DeserializeAsync<Dictionary<string, string>>(gzip, cancellationToken: Ct);
        return JsonSerializer.Deserialize<string[]>(dump!["$numbers"])!;
    }

    [Theory]
    [MemberData(nameof(Files))]
    public async Task On_PostgreSQL_books_of_before_go_on_the_same_however_fast_costing_runs(int seed)
    {
        // [SCENARIO] COST108, for random books. 14 more bookings, costed after each or only now and then: the same balances, a replay
        // rebuilds the state and every event again changes nothing. Each location's account is its pool, but for what main left between them
        // in a book it had costed whole: 14.81 at PLANT in book 2 (account 117.04, pool 102.23). That stays, to the cent.
        var path = Path.Combine("AverageLateCost", "Fixtures", $"before-911-books-{seed}.json.gz");
        var documents = await DocumentsAsync(path);
        var results = new List<string[]>();
        foreach (var stops in new[] { false, true })
        {
            var database = await LoadAsync(postgres, path);
            await using var server = await Server.StartAsync(database);
            decimal[] left = [seed == 2 ? 14.81m : 0m, 0m, 0m];
            if (seed % 2 == 0)
            {
                Assert.Equal(left, await ApartAsync(server));
            }

            if (!stops)
            {
                var was = (await server.Kernel.ReadLogAsync(Ct)).Count;
                await server.CostAsync();
                if (seed % 2 == 0)
                {
                    // Costed whole before: every event again writes nothing.
                    Assert.Equal(was, (await server.Kernel.ReadLogAsync(Ct)).Count);
                }
            }

            var (bookings, pauses) = (new Random(seed), new Random(seed + 100));
            var committed = 0;
            for (var i = 0; i < 40 && committed < 14; i++)
            {
                var result = await server.Kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(await NextAsync(server, bookings, documents, i)), Ct);
                committed += result.Committed ? 1 : 0;
                if (!stops || pauses.Next(4) == 0)
                {
                    await server.CostAsync();
                }
            }

            Assert.Equal(14, committed);
            await server.CostAsync();
            var journal = await server.JournalAsync();
            Assert.Equal(left, await ApartAsync(server));
            results.Add(Balances(journal));
            await AssertSettledAsync(server, database);
        }

        Assert.Equal(results[0], results[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task The_bookings_of_book_2_from_the_start_never_leave_a_difference(bool behind)
    {
        // Main put them 14.81 apart at the fifth booking: the freight of GR-6 at SHOP counted the transfer sent back as goods taken out of
        // GR-6 and moved its share to PLANT's account, and no notice told PLANT's pool.
        var h = NewHarness(Widgets());
        Command[] bookings =
        [
            Freight(Nov(2), "F-1", 20.05m), Po(V1, Nov(29), Shop, PoLine(W, 4m, 4.95m)), IssuePo("PO-5"), Receive("PO-5", Nov(29), RcLine(1, 4m)), Move(Plant, Shop, Nov(29), 4m),
            Undo("ST-3", Nov(29)), Freight(Nov(29), "F-2", 13.33m), ChargeInvoice(V4, "F-3", Nov(29), "GR-6", 1, 14.81m), ChargeCredit(V4, "C-4", Nov(29), Receipt, 1, 20.05m),
            Issue(Dec(5), 4m), Move(Plant, Store, Dec(5), 4m), Freight(Dec(5), "F-5", 10.35m), Undo("ST-4", Dec(6)), Undo("ST-5", Dec(7)),
        ];
        if (behind)
        {
            h.StopCosting();
        }

        foreach (var booking in bookings)
        {
            h.Run(booking);
            if (!behind)
            {
                Assert.All(Places, location => Assert.Equal(
                    (booking, location, StockBalance(h.Kernel, InventoryAccount, W, location)),
                    (booking, location, h.Kernel.State<CostState>(InventoryStreams.Cost(Company, W, location))?.PoolValue ?? 0m)));
            }
        }

        h.StartCosting();

        // Everything is back where it was received: 10 of GR-5 with 23.68 of freight, 4 of GR-6 with 14.81.
        Assert.Equal([103.68m, 34.61m, 0m], Places.Select(location => StockBalance(h.Kernel, InventoryAccount, W, location)));
        await AverageLateCostKit.AssertSettledAsync(h, (W, Plant), (W, Shop), (W, Store));
    }

    /// <summary>Each location's account less its pool.</summary>
    private static async Task<decimal[]> ApartAsync(Server server)
    {
        var (journal, apart) = (await server.JournalAsync(), new List<decimal>());
        foreach (var location in Places)
        {
            var state = await server.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Get<CostState>(InventoryStreams.Cost(Company, W, location)), Ct);
            apart.Add(Sum(journal, InventoryAccount, new StockRef(W, location)) - (state?.PoolValue ?? 0m));
        }

        return [.. apart];
    }

    /// <summary>The next booking. It depends on what was booked, never on costing; one that is not possible is refused in both runs.</summary>
    private static async Task<Command> NextAsync(Server server, Random random, string[] documents, int n)
    {
        var date = Dec(12).AddDays(n / 4);
        var (from, kind, pick) = (random.Next(3), random.Next(8), random.Next(1, 1_000));
        var stock = await server.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Get<StockState>(InventoryStreams.Stock(Company, W, Places[from])), Ct);
        var quantity = Math.Clamp(pick % 4, 1m, Math.Max(1m, stock?.Quantity ?? 0m));
        return kind switch
        {
            0 or 1 or 2 => Freight(date, $"G-{n}", pick / 50m),
            3 or 4 => Move(Places[from], Places[(from + 1 + (pick % 2)) % 3], date, quantity),
            5 => Issue(date, quantity, Places[from]),
            6 => StockIn(date, Places[from], RLine(W, quantity, 9.00m)),
            _ => documents[pick % documents.Length] is var no && no.StartsWith("ST-", StringComparison.Ordinal) ? Undo(no, date) : Issue(date, 1m, Places[from]),
        };
    }
}
