using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>One PostgreSQL 17 container for the orders tests; every test makes its own database.</summary>
public sealed class OrdersPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// docs/specs/orders.md §10 Concurrency (PostgreSQL), the O1 rows OR180–OR184, and the property over random interleavings:
/// a quantity bound, a GRNI value and a stock bucket are never exceeded at any commit, and losers are refused with a typed
/// order or stock error, never a kernel conflict. Needs Docker (Testcontainers).
/// </summary>
public sealed class OrdersPostgresTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>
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

    private static async Task<OrdersModel> ModelAsync(PostgresKernel pg) => OrdersModel.From((await pg.ReadLogAsync(Ct)).Select(e => e.Event));

    private static async Task<decimal> GrniAsync(PostgresKernel pg, Guid? vendor = null) =>
        (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && l.Account == Grni && (vendor is null || l.Party == Party(vendor.Value)))
            .Sum(l => l.Amount.Amount);

    /// <summary>GRNI = receipts not invoiced, per vendor and in total, the model re-deriving every take; quantities in bounds.</summary>
    private static async Task AssertGrniAsync(PostgresKernel pg)
    {
        var model = await ModelAsync(pg);
        model.AssertBounds();
        Assert.Equal(-model.NotInvoiced(), await GrniAsync(pg));
        Assert.Equal(-model.NotInvoiced(V1), await GrniAsync(pg, V1));
        Assert.Equal(-model.NotInvoiced(V2), await GrniAsync(pg, V2));
    }

    private static int Sequence(string no) => int.Parse(no[(no.LastIndexOf('-') + 1)..], CultureInfo.InvariantCulture);

    private static void TypedLoser(ExecutionResult loser, string code)
    {
        Assert.False(loser.Committed);
        Assert.Contains(loser.Errors, e => e.Code == code);
        Assert.All(loser.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A loser must get a typed refusal, not {e.Code}."));
        Assert.Empty(loser.Numbers);
    }

    // --- OR180 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR180_two_receipts_of_the_last_outstanding_quantity_exactly_one_commits_each_round()
    {
        await using var pg = await KernelAsync([.. GPo(), Or30()]);
        const int rounds = 10;
        var line2 = PoLine(W, 4m, 10.00m, Shop, DeptOf("OPS"), lineNo: 2);
        for (var round = 0; round < rounds; round++)
        {
            if (round > 0)
            {
                await OkAsync(pg, Change("PO-1", PoLine(W, 10m + (4m * round), 12.50m, lineNo: 1), line2));
            }

            var results = await Concurrently(pg, Receive("PO-1", Nov(5), RcLine(1, 4m, A01)), Receive("PO-1", Nov(5), RcLine(1, 4m, A02)));

            var winner = Assert.Single(results, r => r.Committed);
            Assert.Single(winner.Numbers);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "purchase.over-receipt");
            Assert.Equal(10m + (4m * round), NumberArg(Assert.Single(loser.Errors, e => e.Code == "purchase.over-receipt"), "received"));
        }

        var numbers = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PurchaseReceiptPosted>().Select(r => Sequence(r.No)).Order();
        Assert.Equal(Enumerable.Range(1, rounds + 1), numbers);
        await AssertGrniAsync(pg);
    }

    // --- OR181 --------------------------------------------------------------------------------------------------------

    /// <summary>A fresh issued order of W 4 at SHOP and its receipt, for one round; returns the receipt number.</summary>
    private static async Task<string> FreshReceiptAsync(PostgresKernel pg, Guid vendor, DateOnly date)
    {
        var order = No(await OkAsync(pg, vendor == V2 ? CreatePoIn(Usd, V2, Nov(1), Shop, PoLine(W, 4m, 10.00m)) : CreatePo(vendor, Nov(1), Shop, PoLine(W, 4m, 10.00m))));
        await OkAsync(pg, Issue(order));
        return No(await OkAsync(pg, Receive(order, date, RcLine(1, 4m))));
    }

    [Fact]
    public async Task OR181_two_invoices_of_the_same_receipt_line_exactly_one_commits_and_the_loser_draws_no_number()
    {
        await using var pg = await KernelAsync();
        const int rounds = 8;
        for (var round = 0; round < rounds; round++)
        {
            var receipt = await FreshReceiptAsync(pg, V1, Nov(2 + (2 * round)));
            var results = await Concurrently(pg,
                Invoice(V1, $"A-{round}", Nov(3 + (2 * round)), Matched(receipt, 1, 4m, 10.50m)),
                Invoice(V1, $"B-{round}", Nov(3 + (2 * round)), Matched(receipt, 1, 4m, 9.50m)));

            Assert.Single(results, r => r.Committed);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "purchase.receipt-over-invoiced");
            Assert.Equal(0m, NumberArg(Assert.Single(loser.Errors, e => e.Code == "purchase.receipt-over-invoiced"), "notInvoiced"));
        }

        var invoices = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PurchaseInvoicePosted>().Select(i => Sequence(i.No)).Order();
        Assert.Equal(Enumerable.Range(1, rounds), invoices);
        await AssertGrniAsync(pg);
        Assert.Equal(0m, await GrniAsync(pg));
    }

    // --- OR182 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR182_a_reversal_and_an_invoice_of_the_same_receipt_cannot_both_commit()
    {
        await using var pg = await KernelAsync();
        var outcomes = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < 10; round++)
        {
            var receipt = await FreshReceiptAsync(pg, V1, Nov(2 + (2 * round)));
            var results = await Concurrently(pg, ReverseReceipt(receipt, Nov(3 + (2 * round))), Invoice(V1, $"R-{round}", Nov(3 + (2 * round)), Matched(receipt, 1, 4m, 10.00m)));
            var (reversal, invoice) = (results[0], results[1]);

            if (reversal.Committed)
            {
                TypedLoser(invoice, "purchase.receipt-reversed");
                outcomes.Add("reversal");
            }
            else
            {
                Assert.True(invoice.Committed, $"One of the two must commit: {Json(reversal.Errors)} / {Json(invoice.Errors)}");
                Assert.Contains(reversal.Errors, e => e.Code == "purchase.receipt-invoiced");
                Assert.All(reversal.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), e.Code));
                outcomes.Add("invoice");
            }

            await AssertGrniAsync(pg);
        }

        Assert.NotEmpty(outcomes);
    }

    // --- OR183 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR183_a_quantity_change_and_a_receipt_cannot_both_overshoot()
    {
        await using var pg = await KernelAsync();
        for (var round = 0; round < 10; round++)
        {
            var order = No(await OkAsync(pg, CreatePo(V1, Nov(1), Shop, PoLine(W, 10m, 12.50m))));
            await OkAsync(pg, Issue(order));
            await OkAsync(pg, Receive(order, Nov(2 + (2 * round)), RcLine(1, 6m)));

            var results = await Concurrently(pg, Change(order, PoLine(W, 6m, 12.50m, Shop, lineNo: 1)), Receive(order, Nov(3 + (2 * round)), RcLine(1, 4m)));
            var (change, receipt) = (results[0], results[1]);

            if (change.Committed)
            {
                TypedLoser(receipt, "purchase.over-receipt");
                var error = Assert.Single(receipt.Errors, e => e.Code == "purchase.over-receipt");
                Assert.Equal((6m, 6m), (NumberArg(error, "ordered"), NumberArg(error, "received")));
            }
            else
            {
                Assert.True(receipt.Committed, $"One of the two must commit: {Json(change.Errors)} / {Json(receipt.Errors)}");
                var error = Assert.Single(change.Errors, e => e.Code == "purchase.order-quantity-below-received");
                Assert.Equal(10m, NumberArg(error, "received"));
            }

            var line = (await ModelAsync(pg)).Orders[order].Lines[1];
            Assert.True(line.Received <= line.Ordered, $"{order}: received {line.Received} of {line.Ordered}.");
        }
    }

    // --- OR184 --------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task OR184_close_and_receipt_either_close_wins_or_both_commit_receipt_first()
    {
        await using var pg = await KernelAsync();
        for (var round = 0; round < 10; round++)
        {
            var order = No(await OkAsync(pg, CreatePo(V1, Nov(1), Shop, PoLine(W, 10m, 12.50m))));
            await OkAsync(pg, Issue(order));

            var close = new ClosePurchaseOrder(Id(), order);
            var receive = Receive(order, Nov(2), RcLine(1, 4m));
            var results = await Concurrently(pg, close, receive);
            Assert.True(results[0].Committed, $"The close always commits: {Json(results[0].Errors)}");

            if (!results[1].Committed)
            {
                TypedLoser(results[1], "purchase.order-closed");
                continue;
            }

            // Both committed: the receipt came first, so the order closed with 4 received and 6 closed.
            var log = (await pg.ReadLogAsync(Ct)).Where(e => e.Stream == OrderStreams.PurchaseOrder(Company, order)).ToArray();
            var received = Array.FindIndex(log, e => e.Event is PurchaseOrderReceived);
            var closed = Array.FindIndex(log, e => e.Event is PurchaseOrderClosed);
            Assert.True(received >= 0 && received < closed, "The receipt must commit before the close.");
            var line = (await ModelAsync(pg)).Orders[order].Lines[1];
            Assert.Equal(4m, line.Received);
        }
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
            CreatePo(V1, Nov(1), Main, PoLine(W, 12m, 12.50m), PoLine(W, 8m, 3.333333m, Shop)),
            Issue("PO-1"),
            CreatePoIn(Usd, V2, Nov(1), Shop, PoLine(W, 10m, 3.00m)),
            Issue("PO-2"),
            Receive("PO-1", Nov(10), RcLine(1, 3m, A01), RcLine(2, 2m)),
            Receive("PO-2", Nov(10), RcLine(1, 4m)));

        for (var batch = 0; batch < 6; batch++)
        {
            var model = await ModelAsync(pg);
            var receipts = model.Receipts.Values.Where(r => r.ReversedOn is null).ToArray();
            var date = Nov(11 + batch);
            var commands = Enumerable.Range(0, random.Next(3, 7)).Select(k => random.Next(6) switch
            {
                0 => (Command)Receive("PO-1", date, RcLine(1, random.Next(1, 5), random.Next(2) == 0 ? A01 : A02)),
                1 => Receive("PO-2", date, RcLine(1, random.Next(1, 4))),
                2 when receipts.Length > 0 => InvoiceFor(model, receipts[random.Next(receipts.Length)], random, date, k),
                3 when receipts.Length > 0 => ReverseReceipt(receipts[random.Next(receipts.Length)].No, date),
                4 => StockIssue(date, Shop, IssueLine(W, random.Next(1, 4))),
                _ => Receive("PO-1", date, RcLine(2, random.Next(1, 4))),
            }).ToArray();

            var results = await Concurrently(pg, commands);

            foreach (var loser in results.Where(r => !r.Committed))
            {
                Assert.NotEmpty(loser.Errors);
                Assert.All(loser.Errors, e => Assert.True(
                    e.Code.StartsWith("purchase.", StringComparison.Ordinal) || e.Code.StartsWith("stock.", StringComparison.Ordinal) || e.Code.StartsWith("purchase-invoice.", StringComparison.Ordinal),
                    $"A loser must get a typed order or stock error, not {e.Code}."));
            }

            await AssertGrniAsync(pg);
            var shop = await pg.GetStateAsync(Ctx.Tenant, NewDay.Modules.Inventory.InventoryStreams.Stock(Company, W, Shop), Ct);
            var stock = shop?.State as NewDay.Modules.Inventory.StockState;
            Assert.True(stock is null || stock.Buckets.All(b => b.Quantity >= 0), "No stock bucket goes negative.");
        }
    }

    private static PostPurchaseInvoice InvoiceFor(OrdersModel model, OrdersModel.Receipt receipt, Random random, DateOnly date, int k)
    {
        var line = receipt.Lines.Values.ElementAt(random.Next(receipt.Lines.Count));
        var quantity = Math.Max(1m, Math.Min(line.Quantity, random.Next(1, 4)));
        var price = model.Orders[receipt.OrderNo].Lines[line.OrderLineNo].UnitPrice + random.Next(-1, 2);
        var matched = Matched(receipt.No, line.LineNo, quantity, Math.Max(0m, price));
        return receipt.Currency == Usd
            ? InvoiceIn(Usd, receipt.Vendor, $"P-{date.Day}-{k}", date, matched)
            : Invoice(receipt.Vendor, $"P-{date.Day}-{k}", date, matched);
    }
}
