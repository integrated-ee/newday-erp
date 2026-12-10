using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Contracts;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/manufacturing.md MF155 over REST (the review of PR #533, erratum E85): on the real host with identity and the
/// PostgreSQL kernel, <c>GET /queries/lot.trace</c> backward from the output lot of an order that consumed 300 lots (5,000
/// in the performance run) is paged by <c>X-Next-After</c> and <c>after=</c> to the end, every request under 8 KB (the request line limit of the
/// usual servers and proxies), with no repeats or gaps; a changed cursor answers 400 with the typed
/// <c>trace.cursor-invalid</c>, never a 500 (the cursor of another company is in <c>TraceCursorTests</c>). Needs Docker.
/// </summary>
public sealed class LotTraceHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const int Lots = 5_000;
    private const int PerDocument = 500;
    private const int RequestLimit = 8 * 1024;
    private const string Scopes = "openid setup.admin customer.write sales.post";
    private const string Resin = "RESIN";
    private const string Table = "TABLE";
    private const string Plant = "PLANT";

    private static readonly DateOnly Nov2 = new(2026, 11, 2);

    private static string LotNo(int i) => $"Q-{i:0000}";

    private static CreateAccount Account(string no, string name) => new(Guid.NewGuid(), no, name, AccountCategory.Expense);

    /// <summary>
    /// The demo company with RESIN (lot, FIFO, GOODS) and TABLE (lot, FIFO, PRODUCTS), TABLE's BOM of RESIN 0.5, the
    /// manufacturing setups; <paramref name="lots"/> lots of RESIN (MF155: 5,000) received on stock receipts of up to 500
    /// lines, consumed by one TABLE order of twice as many on postings of up to 500 lines, and output as lot P-1. Returns
    /// the order number.
    /// </summary>
    private static async Task<string> GivenLotsAsync(PostgresKernel kernel, Guid company, int lots = Lots)
    {
        await GivenAsync(kernel, company, EstonianDemoCompany.Plan(company, 2026));
        await GivenAsync(
            kernel,
            company,
            Account("4051", "Materjali kasutuse hälve"),
            Account("4052", "Materjali hinna hälve"),
            Account("4053", "Tööjõu määra hälve"),
            Account("4054", "Tööjõu efektiivsuse hälve"),
            Account("4055", "Masinatöö määra hälve"),
            Account("4056", "Masinatöö efektiivsuse hälve"),
            Account("4057", "Üldkulude hälve"),
            Account("4058", "Allhanke hälve"),
            Account("4059", "Kuluvahe"),
            Account("4410", "Kapitaliseeritud tööjõud"),
            Account("4420", "Kapitaliseeritud masinatöö"),
            Account("4440", "Ebatavalised kaod"),
            Account("4450", "Kapitaliseeritud materjal"),
            new SetManufacturingPostingSetup(Guid.NewGuid(), "GOODS", "1520", "4051", "4052", "4053", "4054", "4055", "4056", "4057", "4058", "4059", "4440"),
            new SetManufacturingPostingSetup(Guid.NewGuid(), "PRODUCTS", "1520", "4051", "4052", "4053", "4054", "4055", "4056", "4057", "4058", "4059", "4440"),
            new SetManufacturingSettings(Guid.NewGuid(), "4410", "4420", CapitalisationAccount: "4450"),
            new CreateLocation(Guid.NewGuid(), Plant, "Plant"),
            new CreateItem(Guid.NewGuid(), Resin, "Resin", "KG", "GOODS", ItemTracking.Lot, CostingMethod.Fifo),
            new CreateItem(Guid.NewGuid(), Table, "Table", "PCS", "PRODUCTS", ItemTracking.Lot, CostingMethod.Fifo),
            new SaveBomVersion(Guid.NewGuid(), Table, "V1", new DateOnly(2026, 10, 1), [new BomLine(Resin, 0.5m, 0m)]),
            new CertifyBomVersion(Guid.NewGuid(), Table, "V1"));
        foreach (var chunk in Enumerable.Range(1, lots).Chunk(PerDocument))
        {
            await GivenAsync(kernel, company, new PostStockReceipt(
                Guid.NewGuid(), Nov2, Plant, [.. chunk.Select(i => new StockReceiptLine(Resin, 1m, 8.00m, Lot: LotNo(i)))]));
        }

        var created = await kernel.ExecuteAsync(Seed(company), CommandPlan.Of(new CreateProductionOrder(Guid.NewGuid(), Table, Plant, Nov2, 2m * lots)), Ct);
        Assert.True(created.Committed, KernelJson.Canonical(created.Errors));
        var order = Assert.Single(created.Numbers, n => n.Series == ProductionNumberSeries.Order).Value;
        await GivenAsync(kernel, company, new ReleaseProductionOrder(Guid.NewGuid(), order, Nov2));
        foreach (var chunk in Enumerable.Range(1, lots).Chunk(PerDocument))
        {
            await GivenAsync(kernel, company, new PostProductionConsumption(
                Guid.NewGuid(), order, Nov2, [.. chunk.Select(i => new ProductionConsumptionLine(1m, ComponentLineNo: 1, Lot: LotNo(i)))]));
        }

        await GivenAsync(kernel, company, new PostProductionOutput(Guid.NewGuid(), order, Nov2, [new ProductionOutputLine(1m, Lot: "P-1")]));
        return order;
    }

    private static string Path(string direction = "backward", int limit = 50) =>
        $"/queries/{InventoryTraceReadNames.Trace}?itemNo={Table}&lot=P-1&direction={direction}&limit={limit}";

    /// <summary>True in a performance run (environment variable <c>NEWDAY_PERFORMANCE=1</c>).</summary>
    public static bool PerformanceRun => Environment.GetEnvironmentVariable("NEWDAY_PERFORMANCE") == "1";

    [Fact]
    public async Task MF155_a_300_lot_trace_pages_over_rest_to_the_end_with_every_request_under_8_KB()
    {
        // [SCENARIO] MF155 over REST (E85). The request line depends on the cursor, not on the lot count: the 5,000-lot
        // cursor bound is proven in process (TraceCursorTests.E83_the_cursor_of_the_5000_lot_trace_stays_small), and
        // the full 5,000 lots over REST are the performance test below.
        await PagesToTheEndAsync(300);
    }

    [Fact(Skip = "Performance test: run with NEWDAY_PERFORMANCE=1 and --filter Category=Performance.", SkipUnless = nameof(PerformanceRun))]
    [Trait("Category", "Performance")]
    public async Task MF155_the_5000_lot_trace_pages_over_rest_to_the_end_with_every_request_under_8_KB()
    {
        // [SCENARIO] MF155 over REST (E85), at the spec's size: about 10 minutes, most of it seeding the 5,000 lots.
        await PagesToTheEndAsync(Lots);
    }

    /// <summary>
    /// Seeds <paramref name="lots"/> lots through one order into P-1, then reads backward from P-1 in pages of 50 by
    /// <c>X-Next-After</c> to the end: every request line under 8 KB (and the longest under 4 KB), every row once.
    /// </summary>
    private async Task PagesToTheEndAsync(int lots)
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: global::NewDay.Server.Distribution.Modules());
        var order = await GivenLotsAsync(KernelOf(host), Demo, lots);
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();

        var rows = new List<JsonObject>();
        var largestPath = 0;
        string? after = null;
        var pages = 0;
        for (; pages < 1_000; pages++)
        {
            var url = after is null ? Path() : Path() + "&after=" + Uri.EscapeDataString(after);
            largestPath = Math.Max(largestPath, url.Length);
            Assert.True($"GET {url} HTTP/1.1".Length <= RequestLimit, $"Page {pages + 1}'s request line is {url.Length} bytes.");
            using var response = await GetAsync(host, url, token, DemoId);
            var page = Arr(await OkBodyAsync(response, url));
            Assert.InRange(page.Count, 1, 50);
            rows.AddRange(page.Select(Obj));
            if (!response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next))
            {
                break;
            }

            after = Assert.Single(next);
        }

        // 1 output, then each consumption with its receipt, each row once, in pages of 50.
        Assert.Equal(1 + lots + lots, rows.Count);
        Assert.Equal((1 + lots + lots + 49) / 50, pages + 1);
        Assert.True(pages >= 2, $"The trace must span several pages to test the cursor: {pages + 1}.");
        Assert.Equal(rows.Count, rows.Select(r => Str(r["id"])).Distinct().Count());
        var output = Assert.Single(rows, r => (int)r["depth"]! == 1);
        Assert.Equal(("P-1", order), (Str(output["lot"]), Str(output["productionOrderNo"])));
        Assert.Equal(
            Enumerable.Range(1, lots).Select(LotNo),
            rows.Where(r => (int)r["depth"]! == 2).Select(r => Str(r["lot"])!).Order(StringComparer.Ordinal));
        Assert.Equal(lots, rows.Count(r => (int)r["depth"]! == 3));
        Assert.DoesNotContain(rows, r => r["repeat"]?.GetValue<bool>() == true || r["cycle"]?.GetValue<bool>() == true);
        Assert.True(largestPath < RequestLimit / 2, $"The longest request line is {largestPath} bytes; MF155 must page well within 8 KB.");
    }

    [Fact]
    public async Task E82_a_changed_cursor_answers_400_with_the_typed_cursor_invalid_not_a_500()
    {
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), modules: global::NewDay.Server.Distribution.Modules());
        await GivenLotsAsync(KernelOf(host), Demo, lots: 3);
        var token = (await host.SignInWebAsync(DevTenant.Accountant, Scopes)).RequireAccessToken();

        using var first = await GetAsync(host, Path(limit: 1), token, DemoId);
        await OkBodyAsync(first, Path(limit: 1));
        var cursor = Assert.Single(first.Headers.GetValues(ReadPaths.NextPageHeader));

        foreach (var bad in new[] { "garbage", cursor[..^4], cursor.Replace('.', '!'), "t1.0000000000000000." + new string('A', 2_000) })
        {
            var refused = await RefusedAsync(host, Path(limit: 1) + "&after=" + Uri.EscapeDataString(bad), token, DemoId, HttpStatusCode.BadRequest);
            Assert.Equal(("trace.cursor-invalid", "after"), (refused.Code, refused.Field));
        }
    }
}
