using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md §10 Concurrency (PostgreSQL), the O2 rows OR185–OR187, and the property over random interleavings
/// of shipments, invoices from shipments and shipment reversals: a quantity bound, an SNI value and a stock bucket are
/// never exceeded at any commit, and losers are refused with a typed order or stock error, never a kernel conflict.
/// Needs Docker (Testcontainers); every test makes its own database.
/// </summary>
public sealed class SalesPostgresTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<PostgresKernel> KernelAsync(params Command[] more)
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in SalesGivens().Concat(more))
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

    private static async Task<SalesOrdersModel> ModelAsync(PostgresKernel pg) => SalesOrdersModel.From((await pg.ReadLogAsync(Ct)).Select(e => e.Event));

    private static async Task<decimal> BalanceAsync(PostgresKernel pg, string account, PartyRef? party = null) =>
        (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && l.Account == account && (party is null || l.Party == party))
            .Sum(l => l.Amount.Amount);

    private static async Task<StockState?> StockAsync(PostgresKernel pg, string item, string location) =>
        (await pg.GetStateAsync(Ctx.Tenant, InventoryStreams.Stock(Company, item, location), Ct))?.State as StockState;

    /// <summary>SNI = shipments not invoiced per customer and in total, COGS = the takes, bounds, and inventory = value on hand.</summary>
    private static async Task AssertSniAsync(PostgresKernel pg)
    {
        var model = await ModelAsync(pg);
        model.AssertBounds();
        Assert.Equal(model.NotInvoiced(), await BalanceAsync(pg, Sni));
        Assert.Equal(model.NotInvoiced(C1), await BalanceAsync(pg, Sni, CustomerParty(C1)));
        Assert.Equal(model.NotInvoiced(C2), await BalanceAsync(pg, Sni, CustomerParty(C2)));
        Assert.Equal(model.Cogs, await BalanceAsync(pg, Cogs));
        await AssertInventoryAsync(pg);
    }

    /// <summary>Inventory = value on hand per item and location (W at MAIN and SHOP), no bucket below zero.</summary>
    private static async Task AssertInventoryAsync(PostgresKernel pg)
    {
        var lines = (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null && l.Account == InventoryAccount).ToArray();
        foreach (var location in new[] { Main, Shop })
        {
            var stock = await StockAsync(pg, W, location);
            Assert.Equal(stock?.Value ?? 0m, lines.Where(l => l.Stock == new StockRef(W, location)).Sum(l => l.Amount.Amount));
            Assert.True(stock is null || stock.Buckets.All(b => b.Quantity >= 0), $"W/{location}: a bucket went negative.");
        }
    }

    private static int Sequence(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    private static void TypedLoser(ExecutionResult loser, string code)
    {
        Assert.False(loser.Committed);
        Assert.Contains(loser.Errors, e => e.Code == code);
        Assert.All(loser.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A loser must get a typed refusal, not {e.Code}."));
        Assert.Empty(loser.Numbers);
    }

    // --- OR185 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR185_two_shipments_of_the_last_unit_exactly_one_commits_each_round()
    {
        await using var pg = await KernelAsync();
        const int rounds = 10;
        for (var round = 0; round < rounds; round++)
        {
            // W/MAIN A-01 holds exactly 1; SO-a and SO-b are each released for W 1.
            var date = Nov(2 + round);
            await OkAsync(pg, StockIn(date, Main, W, 1m, 12.50m, A01));
            var a = No(await OkAsync(pg, CreateSo(C1, date, Main, SoLine(W, 1m, 20.00m))));
            await OkAsync(pg, Release(a));
            var b = No(await OkAsync(pg, CreateSo(C2, date, Main, SoLine(W, 1m, 20.00m))));
            await OkAsync(pg, Release(b));

            var results = await Concurrently(pg, Ship(a, date, ShLine(1, 1m, A01)), Ship(b, date, ShLine(1, 1m, A01)));

            var winner = Assert.Single(results, r => r.Committed);
            Assert.Single(winner.Numbers);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "stock.insufficient");
            Assert.Equal(0m, NumberArg(Assert.Single(loser.Errors, e => e.Code == "stock.insufficient"), "available"));
            Assert.Equal(0m, (await StockAsync(pg, W, Main))!.Quantity);
        }

        var numbers = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<SalesShipmentPosted>().Select(s => Sequence(s.No)).Order();
        Assert.Equal(Enumerable.Range(1, rounds), numbers);
        await AssertSniAsync(pg);
        Assert.Equal(12.50m * rounds, await BalanceAsync(pg, Sni));
    }

    // --- OR186 --------------------------------------------------------------------------------------------------------

    /// <summary>A fresh released order of W 5 at SHOP and its shipment, for one round; returns the shipment number.</summary>
    private static async Task<string> FreshShipmentAsync(PostgresKernel pg, DateOnly date)
    {
        await OkAsync(pg, StockIn(date, Shop, W, 5m, 12.50m));
        var order = No(await OkAsync(pg, CreateSo(C1, date, Shop, SoLine(W, 5m, 20.00m))));
        await OkAsync(pg, Release(order));
        return No(await OkAsync(pg, Ship(order, date, ShLine(1, 5m))));
    }

    [Fact]
    public async Task OR186_two_invoices_of_the_same_shipment_line_exactly_one_commits_and_the_loser_draws_no_number()
    {
        await using var pg = await KernelAsync();
        const int rounds = 8;
        for (var round = 0; round < rounds; round++)
        {
            var date = Nov(2 + (2 * round));
            var shipment = await FreshShipmentAsync(pg, date);
            var results = await Concurrently(pg,
                SalesInvoice(C1, date.AddDays(1), FromShipment(shipment, 1, 5m, 21.00m)),
                SalesInvoice(C1, date.AddDays(1), FromShipment(shipment, 1, 5m, 19.00m)));

            Assert.Single(results, r => r.Committed);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "sales.shipment-over-invoiced");
            Assert.Equal(0m, NumberArg(Assert.Single(loser.Errors, e => e.Code == "sales.shipment-over-invoiced"), "notInvoiced"));
        }

        var invoices = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<SalesInvoicePosted>().Select(i => Sequence(i.No)).Order();
        Assert.Equal(Enumerable.Range(1, rounds), invoices);
        await AssertSniAsync(pg);
        Assert.Equal(0m, await BalanceAsync(pg, Sni));
    }

    [Fact]
    public async Task OR186_an_invoice_and_a_reversal_of_the_same_shipment_cannot_both_commit()
    {
        await using var pg = await KernelAsync();
        var outcomes = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < 10; round++)
        {
            var date = Nov(2 + (2 * round));
            var shipment = await FreshShipmentAsync(pg, date);
            var results = await Concurrently(pg, ReverseShipment(shipment, date.AddDays(1)), SalesInvoice(C1, date.AddDays(1), FromShipment(shipment, 1, 5m, 20.00m)));
            var (reversal, invoice) = (results[0], results[1]);

            if (reversal.Committed)
            {
                TypedLoser(invoice, "sales.shipment-reversed");
                outcomes.Add("reversal");
            }
            else
            {
                Assert.True(invoice.Committed, $"One of the two must commit: {Json(reversal.Errors)} / {Json(invoice.Errors)}");
                Assert.Contains(reversal.Errors, e => e.Code == "sales.shipment-invoiced");
                Assert.All(reversal.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), e.Code));
                outcomes.Add("invoice");
            }

            await AssertSniAsync(pg);
        }

        Assert.NotEmpty(outcomes);
    }

    // --- OR187 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR187_a_matched_invoice_and_a_stock_issue_both_commit_and_the_share_uses_the_on_hand_it_committed_on()
    {
        await using var pg = await KernelAsync();
        for (var round = 0; round < 10; round++)
        {
            // W/MAIN starts each round empty; the receipt brings 6 at 12.50 (75.00); the invoice is 6 × 13.00 (D 3.00).
            var date = Nov(2 + (2 * round));
            var order = No(await OkAsync(pg, CreatePo(V1, date, Main, PoLine(W, 6m, 12.50m))));
            await OkAsync(pg, Issue(order));
            var receipt = No(await OkAsync(pg, Receive(order, date, RcLine(1, 6m, A01))));

            var results = await Concurrently(pg,
                Invoice(V1, $"OR187-{round}", date.AddDays(1), Matched(receipt, 1, 6m, 13.00m)),
                StockIssue(date.AddDays(1), Main, IssueLine(W, 1m, A01)));

            Assert.True(results.All(r => r.Committed), $"Both commit: {Json(results.SelectMany(r => r.Errors))}");
            var invoiceNo = No(results[0]);

            // The share is round(3.00 × min(Q, 6) / 6, 2) with the Q of the state it committed on: 3.00 when the invoice
            // came first (Q 6), 2.50 when the issue did (Q 5). The stock stream's version order says which.
            var log = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            var share = Assert.Single(Assert.Single(log.OfType<PurchaseReceiptInvoiced>(), e => e.InvoiceNo == invoiceNo).Lines).Share;
            var movements = log.OfType<StockMovementPosted>().Where(m => m.ItemNo == W && m.LocationCode == Main).ToArray();
            var priceDifference = Assert.Single(movements, m => m.Kind == StockMovementKind.PriceDifference && m.DocumentNo == invoiceNo);
            var issue = Assert.Single(movements, m => m.Kind == StockMovementKind.Issue && m.DocumentNo == No(results[1]));
            Assert.Equal(issue.Version < priceDifference.Version ? 2.50m : 3.00m, share);
            Assert.Equal(share, Assert.Single(priceDifference.Lines).Value);

            // Inventory = value on hand after both commits.
            await AssertInventoryAsync(pg);
            var stock = await StockAsync(pg, W, Main);
            Assert.Equal(5m, stock!.Quantity);
            Assert.Equal(75.00m + share - (issue.Version < priceDifference.Version ? 12.50m : 13.00m), stock.Value);

            // Empty W/MAIN for the next round.
            await OkAsync(pg, StockIssue(date.AddDays(1), Main, IssueLine(W, 5m, A01)));
        }

        Assert.Equal(0m, (await StockAsync(pg, W, Main))!.Value);
    }

    // --- the property over random interleavings -------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task Random_interleavings_never_exceed_a_bound_and_losers_get_typed_order_or_stock_errors(int seed)
    {
        var random = new Random(seed);
        await using var pg = await KernelAsync(
            StockIn(Nov(2), Main, W, 6m, 12.50m, A01),
            StockIn(Nov(2), Shop, W, 6m, 3.333333m),
            CreateSo(C1, Nov(3), Main, SoLine(W, 8m, 20.00m), SoLine(W, 6m, 9.00m, Shop)),
            Release("SO-1"),
            CreateSo(C2, Nov(3), Main, SoLine(W, 8m, 20.00m), SoLine(W, 6m, 9.00m, Shop)),
            Release("SO-2"),
            Ship("SO-1", Nov(10), ShLine(1, 2m, A01), ShLine(2, 2m)));

        for (var batch = 0; batch < 6; batch++)
        {
            var model = await ModelAsync(pg);
            var shipments = model.Shipments.Values.Where(s => s.ReversedOn is null).ToArray();
            var date = Nov(11 + batch);
            var commands = Enumerable.Range(0, random.Next(3, 7)).Select(k => random.Next(7) switch
            {
                0 => (Command)Ship("SO-1", date, ShLine(1, random.Next(1, 4), A01)),
                1 => Ship("SO-2", date, ShLine(1, random.Next(1, 4), A01)),
                2 => Ship(random.Next(2) == 0 ? "SO-1" : "SO-2", date, ShLine(2, random.Next(1, 4))),
                3 when shipments.Length > 0 => InvoiceFor(shipments[random.Next(shipments.Length)], random, date),
                4 when shipments.Length > 0 => ReverseShipment(shipments[random.Next(shipments.Length)].No, date),
                5 => random.Next(2) == 0 ? StockIn(date, Shop, W, random.Next(1, 3), 10.00m) : StockIn(date, Main, W, random.Next(1, 3), 10.00m, A01),
                _ => StockIssue(date, Shop, IssueLine(W, random.Next(1, 3))),
            }).ToArray();

            var results = await Concurrently(pg, commands);

            foreach (var loser in results.Where(r => !r.Committed))
            {
                Assert.NotEmpty(loser.Errors);
                Assert.All(loser.Errors, e => Assert.True(
                    e.Code.StartsWith("sales.", StringComparison.Ordinal) || e.Code.StartsWith("stock.", StringComparison.Ordinal),
                    $"A loser must get a typed order or stock error, not {e.Code}."));
            }

            // After each batch: SNI = shipments not invoiced, COGS = the takes, and inventory = stock value per item
            // and location with no bucket below zero (AssertSniAsync ends with AssertInventoryAsync).
            await AssertSniAsync(pg);
        }
    }

    private static PostSalesInvoice InvoiceFor(SalesOrdersModel.Shipment shipment, Random random, DateOnly date)
    {
        var line = shipment.Lines.Values.ElementAt(random.Next(shipment.Lines.Count));
        var quantity = Math.Max(1m, Math.Min(line.Quantity, random.Next(1, 4)));
        return SalesInvoice(shipment.Customer, date, FromShipment(shipment.No, line.LineNo, quantity, 20.00m));
    }
}
