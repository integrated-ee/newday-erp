using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// MF226 on PostgreSQL 17 (Testcontainers; every test makes its own databases): <c>cost.settle-cycle</c> and a costing
/// worker batch on a member stream (SPENT/PLANT) run concurrently on two servers, round after round; both commit (one
/// reruns), and the result equals a serial run to the cent. Then replay. Needs Docker.
/// </summary>
public sealed class ManufacturingM3bPostgresTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const int Rounds = 3;

    private static readonly CommandContext Ctx = TestContexts.Default;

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

    /// <summary>G-CYC through step 4 on PostgreSQL, the workers drained after every step; returns GR-50.</summary>
    private static async Task<string> GCycAsync(PostgresKernel pg)
    {
        async Task<ExecutionResult> Go(Command c)
        {
            var result = await OkAsync(pg, c);
            await DrainAsync(pg);
            return result;
        }

        var po = No(await Go(Po(V1, Dec(1), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        await Go(IssuePo(po));
        var gr = No(await Go(Receive(po, Dec(1), RcLine(1, 100m, "S-1"))), "GR");
        var mo50 = OrderNo(await Go(CoOrder(Coating, 10m, Dec(1))));
        await Go(Release(mo50, Dec(1)));
        await Go(Consume(mo50, Dec(2), Comp(1, 100m, lot: "S-1")));
        await Go(Time(mo50, Dec(2), Op(10, 5m)));
        await Go(OutputLines(mo50, Dec(3), OutLine(1, 10m), OutLine(2, 80m, "SP-1")));
        var mo51 = OrderNo(await Go(CreateOrder(Solvent, 80m, Dec(3))));
        await Go(Release(mo51, Dec(3)));
        await Go(Consume(mo51, Dec(4), Comp(1, 80m, lot: "SP-1")));
        await Go(Time(mo51, Dec(4), Op(10, 1m)));
        await Go(Output(mo51, Dec(5), 80m, lot: "S-2"));
        var mo52 = OrderNo(await Go(CoOrder(Coating, 8m, Dec(5))));
        await Go(Release(mo52, Dec(5)));
        await Go(Consume(mo52, Dec(6), Comp(1, 80m, lot: "S-2")));
        await Go(Time(mo52, Dec(6), Op(10, 4m)));
        await Go(OutputLines(mo52, Dec(7), OutLine(1, 8m), OutLine(2, 64m, "SP-2")));
        return gr;
    }

    /// <summary>The values that must not depend on who won: balances per account, party and stock; the settled streams.</summary>
    private static async Task<string> ValuesAsync(PostgresKernel pg)
    {
        var journal = await pg.ReadJournalAsync(Ct);
        var states = await pg.StreamsAsync(Ct);
        return Json(new
        {
            balances = journal.SelectMany(e => e.Entry.Lines).Where(l => l.Ledger is null)
                .GroupBy(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account}|{l.Party}|{l.Stock}|{l.CostObject?.Id}"))
                .OrderBy(g => g.Key, StringComparer.Ordinal)
                .Select(g => new { key = g.Key, amount = g.Sum(l => l.Amount.Amount) })
                .Where(x => x.amount != 0m)
                .ToArray(),
            streams = states.Where(s => s.Key.Category == InventoryM3bStreams.CostCycleStreamCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => s.Value.State is CostCycleStreamState c ? new { c.ItemNo, c.Period, c.UnitCostFraction, c.ClosingValue, c.Rest } : null)
                .ToArray(),
            outputs = states.Where(s => s.Key.Category == ProductionStreams.CostCategory)
                .OrderBy(s => s.Key.ToString(), StringComparer.Ordinal)
                .Select(s => s.Value.State is ProductionCostState c ? c.Outputs.Select(o => new { o.ItemNo, o.Lot, o.Attributed.Total }).ToArray() : null)
                .ToArray(),
        });
    }

    /// <summary>One round: a late charge in December (the settlement goes stale) and an uncosted January issue of SPENT.</summary>
    private static async Task PrepareRoundAsync(PostgresKernel pg, string gr, int round)
    {
        await OkAsync(pg, ChargeInvoice(V4, $"V4-R{round}", Dec(20), gr, 1, 5.00m + round));
        await DrainAsync(pg);
        await OkAsync(pg, StockOut(Jan(4 + round), Plant, ILine(Spent, 1m, "SP-2")));
    }

    /// <summary>
    /// E76: rows dated after the period in every round: a January SOLVENT receipt, a COATING order consuming it and putting
    /// out COATING with a returned SPENT lot (a later-dated returned output), and a January issue of the returned lot.
    /// </summary>
    private static async Task PrepareLaterRoundAsync(PostgresKernel pg, string gr, int round)
    {
        await PrepareRoundAsync(pg, gr, round);
        var day = Jan(4 + round); // the base round's SPENT issue day: later rounds never backdate
        var po = No(await OkAsync(pg, Po(V1, day, Plant, PoLine(Solvent, 10m, 2.10m))), "PO");
        await OkAsync(pg, IssuePo(po));
        await OkAsync(pg, Receive(po, day, RcLine(1, 10m, $"S-J{round}")));
        var mo = OrderNo(await OkAsync(pg, CoOrder(Coating, 1m, day)));
        await OkAsync(pg, Release(mo, day));
        await DrainAsync(pg);
        await OkAsync(pg, Consume(mo, day, Comp(1, 10m, lot: $"S-J{round}")));
        await OkAsync(pg, OutputLines(mo, day, OutLine(1, 1m), OutLine(2, 8m, $"SP-J{round}")));
        await OkAsync(pg, StockOut(day, Plant, ILine(Spent, 2m, $"SP-J{round}")));
    }

    private async Task<(PostgresKernel Kernel, string Database, string Gr)> SetupAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(Givens13c()))
        {
            await OkAsync(pg, command);
        }

        await DrainAsync(pg);
        var gr = await GCycAsync(pg);
        await OkAsync(pg, Settle(Solvent, Dec26));
        await DrainAsync(pg);
        return (pg, database, gr);
    }

    [Fact]
    public async Task A_member_of_a_cycle_cannot_change_its_costing_method()
    {
        // #979, I-M6: simulated and executed, on PostgreSQL.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(Givens13c()))
        {
            await OkAsync(pg, command);
        }

        var before = (await pg.ReadLogAsync(Ct)).Count;
        var plan = CommandPlan.Of(new ChangeCostingMethod(Id(), Spent, Jan(1), CostingMethod.Fifo));
        foreach (var result in new[] { await pg.SimulateAsync(Ctx, plan, Ct), await pg.ExecuteAsync(Ctx, plan, Ct) })
        {
            Assert.False(result.Committed);
            Assert.Equal(("item.cycle-method", "to"), (Assert.Single(result.Errors).Code, result.Errors[0].Field));
        }

        Assert.Equal(before, (await pg.ReadLogAsync(Ct)).Count);
    }

    [Fact]
    public async Task The_read_of_changed_members_gives_the_same_on_PostgreSQL()
    {
        // #983. The change is refused now, so SPENT's cycle is taken off its stored graph row while it is made, and put back.
        var database = await postgres.CreateDatabaseAsync();
        await using var pg = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens().Concat(Givens13c()))
        {
            await OkAsync(pg, command);
        }

        await DrainAsync(pg);
        await GCycAsync(pg);
        await using var source = NpgsqlDataSource.Create(database);
        var graph = ManufacturingStreams.GraphItem(Company, Spent);
        await using var read = source.CreateCommand("SELECT state::text FROM stream WHERE category = $1 AND key = $2");
        read.Parameters.Add(new NpgsqlParameter { Value = graph.Category });
        read.Parameters.Add(new NpgsqlParameter { Value = graph.Key });
        var row = (string)(await read.ExecuteScalarAsync(Ct))!;
        async Task StoreAsync(string sql)
        {
            await using var write = source.CreateCommand($"UPDATE stream SET state = {sql} WHERE category = $1 AND key = $2");
            write.Parameters.Add(new NpgsqlParameter { Value = graph.Category });
            write.Parameters.Add(new NpgsqlParameter { Value = graph.Key });
            write.Parameters.Add(new NpgsqlParameter { Value = row });
            Assert.Equal(1, await write.ExecuteNonQueryAsync(Ct));
        }

        await StoreAsync("jsonb_set($3::jsonb, '{cycle}', 'null')");
        await OkAsync(pg, new ChangeCostingMethod(Id(), Spent, Jan(1), CostingMethod.Fifo));
        await StoreAsync("$3::jsonb");
        await DrainAsync(pg);
        await OkAsync(pg, Settle(Solvent, Dec26));

        var query = Assert.Single(pg.Catalog.Queries, q => q.Name == InventoryM3bReadNames.CycleChangedMembers);
        async Task<CycleChangedMemberRow> RowAsync()
        {
            var scope = new ReadScope(Ctx.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)) { Committed = pg };
            var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 50), Ct);
            return Assert.IsType<CycleChangedMemberRow>(Assert.Single(page.Rows));
        }

        await DrainAsync(pg);
        var settled = await RowAsync();
        Assert.Equal((Spent, Plant, Solvent, Jan(1), (decimal?)19.20m, false), (settled.ItemNo, settled.LocationCode, settled.CycleKey, settled.ChangedOn, settled.Difference, settled.CostPending));
        Assert.Equal(settled.AccountValue - settled.LayerValue, settled.Difference);

        await OkAsync(pg, StockOut(Jan(2), Plant, ILine(Spent, 24m, "SP-2")));
        var pending = await RowAsync();
        Assert.Equal(((decimal?)null, true), (pending.Difference, pending.CostPending));
    }

    [Fact]
    public async Task MF226_a_settlement_and_a_worker_batch_on_a_member_stream_concurrently_one_reruns_and_the_result_equals_a_serial_run()
    {
        // [SCENARIO] MF226
        var (serial, _, serialGr) = await SetupAsync();
        await using var s = serial;
        for (var round = 1; round <= Rounds; round++)
        {
            await PrepareRoundAsync(serial, serialGr, round);
            await OkAsync(serial, Settle(Solvent, Dec26));
            await OkAsync(serial, new AdjustCost(Id(), Spent, Plant));
            await DrainAsync(serial);
        }

        var expected = await ValuesAsync(serial);

        var (pg, database, gr) = await SetupAsync();
        await using var p = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        for (var round = 1; round <= Rounds; round++)
        {
            await PrepareRoundAsync(pg, gr, round);
            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(Settle(Solvent, Dec26)), Ct), Ct),
                Task.Run(() => other.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), Spent, Plant)), Ct), Ct));
            Assert.All(results, r => Assert.True(r.Committed, $"Both commit (one reruns): {Json(r.Errors)}"));
            await DrainAsync(pg);
        }

        Assert.Equal(expected, await ValuesAsync(pg));
        var journal = await pg.ReadJournalAsync(Ct);
        Assert.All(journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
        var cas = journal.Select(e => e.Entry.DocumentNo).OfType<string>().Where(n => n.StartsWith("CA-", StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Count();
        Assert.Equal(cas, (int)await pg.LastSequenceAsync(Company, CaSeries, Ct));
        var streams = await pg.StreamsAsync(Ct);
        string Canonical(IReadOnlyDictionary<StreamId, StreamSnapshot> all) =>
            Json(all.OrderBy(x => x.Key.ToString(), StringComparer.Ordinal).Select(x => new { Stream = x.Key.ToString(), x.Value.Version, x.Value.State }).ToArray());
        Assert.Equal(Canonical(streams), Canonical(await pg.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task E76_MF226_with_later_dated_returned_outputs_and_issues_the_concurrent_result_equals_a_serial_run()
    {
        // [SCENARIO] MF226, extended by the code review of #531 (erratum E76).
        var (serial, _, serialGr) = await SetupAsync();
        await using var s = serial;
        for (var round = 1; round <= Rounds; round++)
        {
            await PrepareLaterRoundAsync(serial, serialGr, round);
            await OkAsync(serial, Settle(Solvent, Dec26));
            await OkAsync(serial, new AdjustCost(Id(), Spent, Plant));
            await DrainAsync(serial);
        }

        var expected = await ValuesAsync(serial);

        var (pg, database, gr) = await SetupAsync();
        await using var p = pg;
        await using var other = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions(), Ct);
        for (var round = 1; round <= Rounds; round++)
        {
            await PrepareLaterRoundAsync(pg, gr, round);
            var results = await Task.WhenAll(
                Task.Run(() => pg.ExecuteAsync(Ctx, CommandPlan.Of(Settle(Solvent, Dec26)), Ct), Ct),
                Task.Run(() => other.ExecuteAsync(Ctx, CommandPlan.Of(new AdjustCost(Id(), Spent, Plant)), Ct), Ct));
            Assert.All(results, r => Assert.True(r.Committed, $"Both commit (one reruns): {Json(r.Errors)}"));
            await DrainAsync(pg);
        }

        Assert.Equal(expected, await ValuesAsync(pg));
        var journal = await pg.ReadJournalAsync(Ct);
        Assert.All(journal, e => Assert.Equal(0m, e.Entry.Lines.Where(l => l.Ledger is null).Sum(l => l.Amount.Amount)));
    }
}
