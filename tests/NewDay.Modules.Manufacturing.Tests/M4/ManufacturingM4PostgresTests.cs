using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M4Data;
using static NewDay.Modules.Manufacturing.Tests.M4PendingMembers;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// Section 16 on PostgreSQL 17 for M4 (Testcontainers; every test makes its own database): MF169, a subcontract receipt
/// and the order's close racing on the order stream, and replay of a subcontract history. Needs Docker.
/// </summary>
public sealed class ManufacturingM4PostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int Rounds = 3;

    private static readonly CommandContext Ctx = TestContexts.Default;

    private async Task<(PostgresKernel Kernel, string Database)> KernelAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(GStockM2()))
        {
            await OkAsync(pg, command);
        }

        return (pg, database);
    }

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task DrainAsync(PostgresKernel pg)
    {
        var costing = new CostingWorker(pg, pg, Ctx.Tenant);
        var production = new ProductionCostingWorker(pg, pg, Ctx.Tenant);
        var delivered = 0;
        for (var round = 1; ; round = NextRound(round))
        {
            var log = await pg.ReadLogAsync(Ct);
            if (delivered >= log.Count)
            {
                return;
            }

            for (; delivered < log.Count; delivered++)
            {
                await costing.HandleAsync(log[delivered], Ct);
                await production.HandleAsync(log[delivered], Ct);
            }
        }
    }

    /// <summary>A released order of TP 5 and an issued purchase order from V3 with its subcontract line on op 10.</summary>
    private static async Task<(string Order, string Po)> ReleasedWithPoAsync(PostgresKernel pg, DateOnly date)
    {
        var order = No(await OkAsync(pg, CreateOrder(Tp, 5m, date)), MoSeries);
        await OkAsync(pg, Release(order, date));
        var po = PoNo(await OkAsync(pg, SubcontractPo(V3, date, SubcontractLine(order, 10, 5m, 12.50m))));
        await OkAsync(pg, IssuePo(po));
        return (order, po);
    }

    private static string CanonicalStreams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    [Fact]
    public async Task MF169_a_subcontract_receipt_and_the_close_concurrently_either_the_receipt_then_the_close_or_the_close_and_the_receipt_refused()
    {
        // [SCENARIO] MF169
        var (pg, database) = await KernelAsync();
        await using var _ = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        var outcomes = new List<bool>();

        for (var round = 1; round <= Rounds; round++)
        {
            var date = Nov(5 + round);
            var (order, po) = await ReleasedWithPoAsync(pg, date);
            var grBefore = await pg.LastSequenceAsync(Company, GrSeries, Ct);

            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(Gr6(po, date, 5m)), Ct), Ct),
                Task.Run(() => other.ExecuteAsync(Ctx, CommandPlan.Of(CloseOrder(order, date)), Ct), Ct));
            var receipt = results[0];
            var close = results[1];

            // The close commits either way.
            Assert.True(close.Committed, $"The close commits in either order: {Json(close.Errors)}");
            await DrainAsync(pg);
            var journal = (await pg.ReadJournalAsync(Ct)).SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null).ToArray();
            var byOrder = journal.Where(l => l.CostObject == ProductionRef(order)).ToArray();
            var grni = journal.Where(l => l.Account == Grni && l.Party == Vendor(V3)).Sum(l => l.Amount.Amount);
            var log = await pg.ReadLogAsync(Ct);
            var orderState = (await pg.GetStateAsync(Ctx.Tenant, ProductionStreams.Order(Company, order), Ct))?.State as ProductionOrderState;
            Assert.Equal(ProductionOrderStatus.Closed, orderState!.Status);

            if (receipt.Committed)
            {
                // The receipt first, then the close: on the order stream the receipt's event comes before the close's.
                var received = log.Select((e, i) => (e, i)).Single(x => x.e.Event is ProductionSubcontractReceived r && r.OrderNo == order).i;
                var closed = log.Select((e, i) => (e, i)).Single(x => x.e.Event is ProductionOrderClosed c && c.OrderNo == order).i;
                Assert.True(received < closed, "The receipt committed first, so the close comes after it on the order stream.");
                Assert.Equal(5m, orderState.Operations.Single(o => o.OperationNo == 10).DoneOf());
                // The worker attributes it: no output, so the close sends the order's WIP to the variance accounts by element.
                Assert.Equal(62.50m, byOrder.Where(l => l.Account == SubcontractingVariance).Sum(l => l.Amount.Amount));
                var cost = (await pg.GetStateAsync(Ctx.Tenant, ProductionStreams.Cost(Company, order), Ct))?.State as ProductionCostState;
                Assert.Equal(62.50m, cost!.Charged);
            }
            else
            {
                Assert.Contains(receipt.Errors, e => e.Code == "production.order-closed");
                Assert.Empty(receipt.Numbers);
                Assert.Equal(grBefore, await pg.LastSequenceAsync(Company, GrSeries, Ct));
                Assert.DoesNotContain(log, e => e.Event is ProductionSubcontractReceived r && r.OrderNo == order);
                Assert.Equal(0m, orderState.Operations.Single(o => o.OperationNo == 10).DoneOf());
                Assert.Equal(0m, byOrder.Where(l => l.Account == SubcontractingVariance).Sum(l => l.Amount.Amount));
            }

            // Either way the order's WIP is 0 once the worker has caught up, and GRNI holds exactly the committed receipts.
            Assert.Equal(0m, byOrder.Where(l => l.Account == Wip).Sum(l => l.Amount.Amount));
            outcomes.Add(receipt.Committed);
            Assert.Equal(-62.50m * outcomes.Count(o => o), grni);
        }
    }

    [Fact]
    public async Task A_subcontract_history_replays_to_identical_state_on_PostgreSQL()
    {
        // "Replay" with subcontract receipts, a reversal, an invoice difference and a credit memo.
        var (pg, _) = await KernelAsync();
        await using var kernel = pg;
        var (order, po) = await ReleasedWithPoAsync(pg, Nov(6));
        var gr1 = GrNo(await OkAsync(pg, Gr6(po, Nov(7), 2m)));
        var gr2 = GrNo(await OkAsync(pg, Gr6(po, Nov(8), 3m, TpLot("TP-2"))));
        await OkAsync(pg, ReverseReceipt(gr1, Nov(9)));
        var pi = PiNo(await OkAsync(pg, SubInvoice(gr2, Nov(10), 3m, 13.00m)));
        await OkAsync(pg, CreditOf(pi, Nov(11)));
        await OkAsync(pg, Output(order, Nov(12), 3m, lot: "TP-2"));
        await DrainAsync(pg);

        Assert.Equal(CanonicalStreams(await pg.StreamsAsync(Ct)), CanonicalStreams(await pg.ReplayAsync(Ct)));
        var cost = (await pg.GetStateAsync(Ctx.Tenant, ProductionStreams.Cost(Company, order), Ct))?.State as ProductionCostState;
        Assert.Equal(37.50m, cost!.Charged);
    }
}
