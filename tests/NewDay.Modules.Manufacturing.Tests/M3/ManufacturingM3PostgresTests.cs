using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// MF168 on PostgreSQL 17 (Testcontainers; the test makes its own database): G-TIMBER and MF123's charge, every hop's
/// worker run, then every event redelivered twice to fresh workers. Needs Docker.
/// </summary>
public sealed partial class ManufacturingM3PostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static async Task<ExecutionResult> OkAsync(PostgresKernel pg, Command command)
    {
        var result = await pg.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task<T?> StateAsync<T>(PostgresKernel pg, StreamId stream)
        where T : class => (await pg.GetStateAsync(Ctx.Tenant, stream, Ct))?.State as T;

    /// <summary>Delivers the log from <paramref name="from"/> to both workers, re-reading it until nothing new is left.</summary>
    private static async Task DrainAsync(PostgresKernel pg, CostingWorker costing, ProductionCostingWorker production, int from = 0)
    {
        var delivered = from;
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

    private static (CostingWorker Costing, ProductionCostingWorker Production) Workers(PostgresKernel pg) =>
        (new CostingWorker(pg, pg, Ctx.Tenant), new ProductionCostingWorker(pg, pg, Ctx.Tenant));

    /// <summary>The journal (CA numbers masked) and the stock, cost, layer, inbox and production cost streams.</summary>
    private static async Task<string> FingerprintAsync(PostgresKernel pg)
    {
        string[] categories =
        [
            InventoryStreams.StockCategory, InventoryStreams.CostCategory, InventoryM2Streams.CostLayerCategory, InventoryM2Streams.CostInboxCategory,
            ProductionStreams.CostCategory,
        ];
        var journal = await pg.ReadJournalAsync(Ct);
        var states = await pg.StreamsAsync(Ct);
        return CaNumber().Replace(
            KernelJson.Canonical(new
            {
                journal = journal.Select(e => KernelJson.Canonical(new { e.Entry.PostingDate, e.Entry.Lines })).Order(StringComparer.Ordinal).ToArray(),
                states = states.Where(s => categories.Contains(s.Key.Category)).OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                    .Select(s => new { stream = s.Key.ToString(), s.Value.State }).ToArray(),
            }),
            "CA-#");
    }

    private static string CanonicalStreams(IReadOnlyDictionary<StreamId, StreamSnapshot> streams) =>
        Json(streams.OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => new { Stream = s.Key.ToString(), s.Value.Version, s.Value.State }).ToArray());

    [GeneratedRegex(@"CA-\d+")]
    private static partial Regex CaNumber();

    private static async Task<int> CaCountAsync(PostgresKernel pg) =>
        (await pg.ReadJournalAsync(Ct)).Select(e => e.Entry.DocumentNo).OfType<string>().Count(n => n.StartsWith("CA-", StringComparison.Ordinal));

    [Fact]
    public async Task MF168_redelivering_every_hops_events_twice_to_fresh_workers_changes_no_cent()
    {
        // [SCENARIO] MF168
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(GStockM2()).Concat(TimberGivens()))
        {
            await OkAsync(pg, command);
        }

        var (costing, production) = Workers(pg);
        await DrainAsync(pg, costing, production);
        var docs = await TimberAsync(async c =>
        {
            var result = await OkAsync(pg, c);
            await DrainAsync(pg, costing, production);
            return result;
        });
        await OkAsync(pg, ChargeInvoice(V4, "V4-21", Nov(20), docs.Gr20, 1, 355.00m));
        await DrainAsync(pg, costing, production);

        // MF123's values reached every hop.
        var mo20 = (await StateAsync<ProductionCostState>(pg, ProductionStreams.Cost(Company, docs.Mo20)))!;
        Assert.Equal(new[] { 800.00m, 900.00m, 800.00m, 750.00m, 300.00m }, Grades.Select(g => mo20.Outputs.Single(o => o.ItemNo == g && !o.Reversed).Attributed.Total).ToArray());
        var mo21 = (await StateAsync<ProductionCostState>(pg, ProductionStreams.Cost(Company, docs.Mo21!)))!;
        Assert.Equal(990.00m, Assert.Single(mo21.Outputs).Attributed.Total);
        var expected = await FingerprintAsync(pg);
        var ca = await CaCountAsync(pg);
        var log = (await pg.ReadLogAsync(Ct)).Count;

        for (var round = 0; round < 2; round++)
        {
            var (freshCosting, freshProduction) = Workers(pg);
            await DrainAsync(pg, freshCosting, freshProduction);
        }

        Assert.Equal(expected, await FingerprintAsync(pg));
        Assert.Equal(ca, await CaCountAsync(pg));
        Assert.Equal(ca, (int)await pg.LastSequenceAsync(Company, CaSeries, Ct));
        // Duplicates and stale batches commit nothing new that carries money.
        var journal = await pg.ReadJournalAsync(Ct);
        Assert.All(journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        Assert.True((await pg.ReadLogAsync(Ct)).Count >= log);
        var streams = await pg.StreamsAsync(Ct);
        foreach (var inbox in streams.Where(s => s.Key.Category == InventoryM2Streams.CostInboxCategory).Select(s => s.Value.State).OfType<CostInboxState>())
        {
            Assert.True(inbox.Applied == inbox.Counter, $"{inbox.Target} applied {inbox.Applied} of {inbox.Counter} notices.");
        }

        Assert.Equal(CanonicalStreams(streams), CanonicalStreams(await pg.ReplayAsync(Ct)));
    }
}
