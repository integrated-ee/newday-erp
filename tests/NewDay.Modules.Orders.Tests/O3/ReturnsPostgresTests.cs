using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.ReturnsTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/orders.md "Streams, numbering, concurrency" and the PostgreSQL property, for the O3 documents: a return
/// reads and writes the receipt or shipment stream it returns against, and a vendor credit the return stream it matches,
/// so two returns of the last returnable quantity, two credits of one return line, and a return racing the reversal of
/// its document each reach the read-set check, and the loser reruns into a typed refusal, never a kernel conflict.
/// GRNI = receipts not invoiced − returns not credited and SNI = shipments not invoiced hold at every commit. Needs Docker
/// (Testcontainers); every test makes its own database.
/// </summary>
public sealed class ReturnsPostgresTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>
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

    private static async Task<decimal> BalanceAsync(PostgresKernel pg, string account, PartyRef? party = null) =>
        (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines)
            .Where(l => l.Ledger is null && l.Account == account && (party is null || l.Party == party))
            .Sum(l => l.Amount.Amount);

    /// <summary>GRNI = −(receipts not invoiced − returns not credited) and SNI = shipments not invoiced, per party and in total; bounds.</summary>
    private static async Task AssertBalancesAsync(PostgresKernel pg)
    {
        var events = (await pg.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
        var purchase = OrdersModel.From(events);
        purchase.AssertBounds();
        Assert.Equal(-purchase.NotInvoiced(), await BalanceAsync(pg, Grni));
        Assert.Equal(-purchase.NotInvoiced(V1), await BalanceAsync(pg, Grni, Party(V1)));
        var sales = SalesOrdersModel.From(events);
        sales.AssertBounds();
        Assert.Equal(sales.NotInvoiced(), await BalanceAsync(pg, Sni));
        Assert.Equal(sales.NotInvoiced(C1), await BalanceAsync(pg, Sni, CustomerParty(C1)));
        Assert.Equal(sales.Cogs, await BalanceAsync(pg, Cogs));
    }

    private static void TypedLoser(ExecutionResult loser, string code)
    {
        Assert.False(loser.Committed);
        Assert.Contains(loser.Errors, e => e.Code == code);
        NoKernelError(loser);
        Assert.Empty(loser.Numbers);
    }

    private static void NoKernelError(ExecutionResult loser) =>
        Assert.All(loser.Errors, e => Assert.False(e.Code.StartsWith("kernel.", StringComparison.Ordinal), $"A loser must get a typed refusal, not {e.Code}."));

    /// <summary>A fresh issued order of W <paramref name="quantity"/> at SHOP from V1 and its receipt; returns the receipt number.</summary>
    private static async Task<string> FreshReceiptAsync(PostgresKernel pg, DateOnly date, decimal quantity)
    {
        var order = No(await OkAsync(pg, CreatePo(V1, date, Shop, PoLine(W, quantity, 12.50m))));
        await OkAsync(pg, Issue(order));
        return No(await OkAsync(pg, Receive(order, date, RcLine(1, quantity))));
    }

    /// <summary>A fresh released order of W 2 at SHOP for C1 and its shipment; returns the shipment number.</summary>
    private static async Task<string> FreshShipmentAsync(PostgresKernel pg, DateOnly date)
    {
        var order = No(await OkAsync(pg, CreateSo(C1, date, Shop, SoLine(W, 2m, 20.00m))));
        await OkAsync(pg, Release(order));
        return No(await OkAsync(pg, Ship(order, date, ShLine(1, 2m))));
    }

    [Fact]
    public async Task Two_returns_of_the_last_received_quantity_exactly_one_commits_each_round()
    {
        // W/SHOP holds 20 more, so only the receipt line's bound can refuse the loser.
        await using var pg = await KernelAsync(StockIn(Nov(1), Shop, W, 20m, 10.00m));
        for (var round = 0; round < 8; round++)
        {
            var date = Nov(2 + round);
            var receipt = await FreshReceiptAsync(pg, date, 2m);

            var results = await Concurrently(pg, ReturnToVendor(V1, date, PrtLine(receipt, 1, 2m)), ReturnToVendor(V1, date, PrtLine(receipt, 1, 2m)));

            Assert.Single(Assert.Single(results, r => r.Committed).Numbers);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "purchase.over-return");
            Assert.Equal(2m, NumberArg(Assert.Single(loser.Errors, e => e.Code == "purchase.over-return"), "returned"));
            await AssertBalancesAsync(pg);
        }
    }

    [Fact]
    public async Task Two_vendor_credits_of_the_same_return_line_exactly_one_commits_and_the_loser_draws_no_number()
    {
        await using var pg = await KernelAsync(StockIn(Nov(1), Shop, W, 20m, 10.00m));
        for (var round = 0; round < 6; round++)
        {
            var date = Nov(2 + (2 * round));
            var receipt = await FreshReceiptAsync(pg, date, 2m);
            await OkAsync(pg, Invoice(V1, $"I-{round}", date, Matched(receipt, 1, 2m, 13.00m)));
            var returned = No(await OkAsync(pg, ReturnToVendor(V1, date, PrtLine(receipt, 1, 2m))));

            var results = await Concurrently(pg,
                VendorCredit(V1, $"CA-{round}", date.AddDays(1), ForReturn(returned, 1, 2m, 13.00m)),
                VendorCredit(V1, $"CB-{round}", date.AddDays(1), ForReturn(returned, 1, 2m, 13.00m)));

            Assert.Single(results, r => r.Committed);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "purchase.return-over-credited");
            Assert.Equal(0m, NumberArg(Assert.Single(loser.Errors, e => e.Code == "purchase.return-over-credited"), "notCredited"));
            await AssertBalancesAsync(pg);
        }
    }

    [Fact]
    public async Task A_return_and_the_reversal_of_its_receipt_one_commits_and_the_other_is_refused()
    {
        await using var pg = await KernelAsync(StockIn(Nov(1), Shop, W, 20m, 10.00m));
        var outcomes = new HashSet<string>(StringComparer.Ordinal);
        for (var round = 0; round < 8; round++)
        {
            var date = Nov(2 + round);
            var receipt = await FreshReceiptAsync(pg, date, 2m);

            var results = await Concurrently(pg, ReverseReceipt(receipt, date), ReturnToVendor(V1, date, PrtLine(receipt, 1, 1m)));
            var (reversal, returned) = (results[0], results[1]);

            Assert.True(reversal.Committed != returned.Committed, $"Exactly one must commit: {Json(reversal.Errors)} / {Json(returned.Errors)}");
            if (reversal.Committed)
            {
                Assert.NotEmpty(returned.Errors);
                Assert.All(returned.Errors, e => Assert.StartsWith("purchase.", e.Code, StringComparison.Ordinal));
                Assert.Empty(returned.Numbers);
                outcomes.Add("reversal");
            }
            else
            {
                Assert.Contains(reversal.Errors, e => e.Code == "purchase.receipt-returned");
                NoKernelError(reversal);
                outcomes.Add("return");
            }

            await AssertBalancesAsync(pg);
        }

        Assert.NotEmpty(outcomes);
    }

    [Fact]
    public async Task Two_returns_of_the_last_shipped_quantity_exactly_one_commits_each_round()
    {
        await using var pg = await KernelAsync(StockIn(Nov(1), Shop, W, 40m, 10.00m));
        for (var round = 0; round < 8; round++)
        {
            var date = Nov(2 + round);
            var shipment = await FreshShipmentAsync(pg, date);

            var results = await Concurrently(pg, ReturnFromCustomer(C1, date, SrtLine(shipment, 1, 2m)), ReturnFromCustomer(C1, date, SrtLine(shipment, 1, 2m)));

            Assert.Single(Assert.Single(results, r => r.Committed).Numbers);
            var loser = Assert.Single(results, r => !r.Committed);
            TypedLoser(loser, "sales.over-return");
            await AssertBalancesAsync(pg);
        }
    }

    [Fact]
    public async Task A_return_receipt_and_the_reversal_of_its_shipment_one_commits_and_the_other_is_refused()
    {
        await using var pg = await KernelAsync(StockIn(Nov(1), Shop, W, 40m, 10.00m));
        for (var round = 0; round < 8; round++)
        {
            var date = Nov(2 + round);
            var shipment = await FreshShipmentAsync(pg, date);

            var results = await Concurrently(pg, ReverseShipment(shipment, date), ReturnFromCustomer(C1, date, SrtLine(shipment, 1, 1m)));
            var (reversal, returned) = (results[0], results[1]);

            Assert.True(reversal.Committed != returned.Committed, $"Exactly one must commit: {Json(reversal.Errors)} / {Json(returned.Errors)}");
            if (reversal.Committed)
            {
                Assert.NotEmpty(returned.Errors);
                Assert.All(returned.Errors, e => Assert.StartsWith("sales.", e.Code, StringComparison.Ordinal));
                Assert.Empty(returned.Numbers);
            }
            else
            {
                Assert.Contains(reversal.Errors, e => e.Code == "sales.shipment-returned");
                NoKernelError(reversal);
            }

            await AssertBalancesAsync(pg);
        }
    }
}
