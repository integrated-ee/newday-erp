using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using Npgsql;
using static NewDay.Modules.Manufacturing.Tests.AverageLateCost.AverageLateCostKit;
using static NewDay.Modules.Manufacturing.Tests.CycData;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackPostgresTests;

namespace NewDay.Modules.Manufacturing.Tests.AverageLateCost;

/// <summary>
/// COST135 (review of #923): SOLVENT, average, gets a late cost at a second location and then becomes a member of a cycle. The settlement
/// takes each location's value from its lines, so it must see what the late cost changed on lines that were costed already.
/// </summary>
public sealed class CycleMemberLateCostTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    /// <summary>What happens to the 20 of the 100 SOLVENT (2.00 each, freight 10.00) that were moved to L1.</summary>
    public enum Way
    {
        /// <summary>10 issued at L1 in November.</summary>
        Issued,

        /// <summary>All moved on to L2 in November.</summary>
        MovedOn,

        /// <summary>10 moved on to L2 in November, the other 10 stay at L1.</summary>
        HalfMovedOn,

        /// <summary>Moved and 5 issued in December; 5 moved back to PLANT when SOLVENT was a member.</summary>
        InThePeriod,

        /// <summary>Moved in December, and the transfer reversed when SOLVENT was a member.</summary>
        SentBack,

        /// <summary>As <see cref="SentBack"/>, and L1 has 10 of its own at 3.00.</summary>
        SentBackFromStock,

        /// <summary>As <see cref="SentBackFromStock"/>, and 5 were issued at L1 in between.</summary>
        IssuedAndSentBack,

        /// <summary>Moved and 5 issued in December; the other 15 moved back, so that L1 is empty.</summary>
        IssuedAndMovedBack,

        /// <summary>Moved in December in two transfers of 10, one of them reversed.</summary>
        OneOfTwoSentBack,

        /// <summary>Moved in November, and the transfer reversed in December when SOLVENT was a member.</summary>
        SentBackNextMonth,

        /// <summary>Moved in November, 4 issued in January before December was settled.</summary>
        IssuedAfter,

        /// <summary>Moved in November, the transfer reversed in January before December was settled.</summary>
        SentBackAfter,
    }

    public static TheoryData<Way, bool> Cases => new(Enum.GetValues<Way>().SelectMany(w => new[] { (w, false), (w, true) }));

    /// <summary>Books the case in memory. The log has the commands, and null where item costing stops (false) or starts (true).</summary>
    private static (ManufacturingHarness H, List<(Command? Command, bool Costing)> Log) Book(Way way, bool behind)
    {
        var log = new List<(Command?, bool)>();
        var h = CycHarness(new CycGivens(WithSolventBom: false), LateCostRule(2, Nov(1)));
        ExecutionResult Go(Command c)
        {
            log.Add((c, false));
            return h.Run(c);
        }

        var december = way is Way.InThePeriod or Way.SentBack or Way.SentBackFromStock or Way.IssuedAndSentBack or Way.IssuedAndMovedBack or Way.OneOfTwoSentBack;
        DateOnly Day(int day) => december ? Dec(1) : Nov(day);
        PostStockTransfer Moved(string from, string to, DateOnly date, decimal quantity) => new(Id(), date, from, to, [new StockTransferLine(Solvent, quantity, Lot: "S-1")]);
        PostStockIssue Out(DateOnly date, decimal quantity) => StockOut(date, L1, new StockIssueLine(Solvent, quantity, Lot: "S-1"));

        var po = No(Go(Po(V1, Day(2), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        Go(IssuePo(po));
        var receipt = No(Go(Receive(po, Day(2), RcLine(1, 100m, "S-1"))), "GR");
        if (way is Way.SentBackFromStock or Way.IssuedAndSentBack)
        {
            var own = No(Go(Po(V1, Nov(2), L1, PoLine(Solvent, 10m, 3.00m))), "PO");
            Go(IssuePo(own));
            Go(Receive(own, Nov(2), RcLine(1, 10m, "S-1")));
        }

        if (behind)
        {
            h.StopCosting();
            log.Add((null, false));
        }

        if (way == Way.OneOfTwoSentBack)
        {
            Go(Moved(Plant, L1, Dec(1), 10m));
        }

        var transfer = No(Go(Moved(Plant, L1, Day(5), way == Way.OneOfTwoSentBack ? 10m : 20m)), "ST");
        if (way is Way.Issued or Way.InThePeriod or Way.IssuedAndSentBack or Way.IssuedAndMovedBack)
        {
            Go(Out(Day(6), way == Way.Issued ? 10m : 5m));
        }
        else if (way is Way.MovedOn or Way.HalfMovedOn)
        {
            Go(Moved(L1, L2, Nov(6), way == Way.MovedOn ? 20m : 10m));
        }

        Go(ChargeInvoice(V4, "F-1", Day(5), receipt, 1, 10.00m));
        h.StartCosting();
        log.Add((null, true));

        foreach (var command in SolventBom(new CycGivens(SolventBomFrom: Dec(1))))
        {
            Go(command);
        }

        var coating = OrderNo(Go(CoOrder(Coating, 8m, Dec(1))));
        Go(Release(coating, Dec(1)));
        Go(Consume(coating, Dec(2), Comp(1, 80m, lot: "S-1")));
        Go(OutputLines(coating, Dec(3), OutLine(1, 8m), OutLine(2, 64m, "SP-1")));
        var solvent = OrderNo(Go(CreateOrder(Solvent, 64m, Dec(3))));
        Go(Release(solvent, Dec(3)));
        Go(Consume(solvent, Dec(4), Comp(1, 64m, lot: "SP-1")));
        Go(Output(solvent, Dec(5), 64m, lot: "S-2"));
        switch (way)
        {
            case Way.InThePeriod:
                Go(Moved(L1, Plant, Dec(6), 5m));
                break;
            case Way.IssuedAndMovedBack:
                Go(Moved(L1, Plant, Dec(6), 15m));
                break;
            case Way.SentBack or Way.SentBackFromStock or Way.IssuedAndSentBack or Way.OneOfTwoSentBack or Way.SentBackNextMonth:
                Go(Undo(transfer, Dec(6)));
                break;
            case Way.IssuedAfter:
                Go(Out(new DateOnly(2027, 1, 4), 4m));
                break;
            case Way.SentBackAfter:
                Go(Undo(transfer, new DateOnly(2027, 1, 4)));
                break;
        }

        return (h, log);
    }

    private static readonly (string Item, string Location)[] Places = [(Solvent, Plant), (Solvent, L1), (Solvent, L2), (Spent, Plant)];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task COST135_the_settlement_of_a_new_member_sees_what_a_late_cost_changed(Way way, bool behind)
    {
        // [SCENARIO] COST135
        var (h, _) = Book(way, behind);
        h.Run(Settle(Solvent, Dec26));
        h.Quiesce();

        foreach (var (item, location) in Places)
        {
            var (quantity, value) = await PoolAsync(h.Kernel, item, location);
            Assert.Equal((item, location, value), (item, location, Inv(h.Kernel, item, location)));
            if (way is not (Way.IssuedAfter or Way.SentBackAfter) && CycleStreamOf(h.Kernel, item, location, Dec26) is { } row)
            {
                Assert.Equal((item, location, quantity, value), (item, location, row.ClosingQuantity, row.ClosingValue));
            }

            // Rounding only: nothing of the goods' value is written off.
            Assert.InRange(CycleStreamOf(h.Kernel, item, location, Dec26)?.Rest ?? 0m, -0.02m, 0.02m);
        }

        if (way == Way.Issued)
        {
            // 20 moved at 2.00 and 2.00 of freight, half of it gone; PLANT has 80 of the 100 and 8.00 of the freight.
            Assert.Equal((21.00m, 21.00m, 168.00m), (CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.StartValue, CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.ClosingValue, CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.StartValue));
        }

        if (way == Way.HalfMovedOn)
        {
            // 10 at each location, 2.10 each with their part of the freight.
            Assert.Equal((21.00m, 21.00m), (CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.ClosingValue, CycleStreamOf(h.Kernel, Solvent, L2, Dec26)!.ClosingValue));
        }

        if (way == Way.IssuedAndSentBack)
        {
            // 5 of L1's own 10 at 3.00 were issued; the 20 that came and went gave them nothing of their cost.
            Assert.Equal(15.00m, CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.ClosingValue);
        }

        if (way == Way.SentBackFromStock)
        {
            // L1 has its own 10 at 3.00 again, as if nothing had been moved.
            Assert.Equal(30.00m, CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.ClosingValue);
        }

        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(Way.Issued)]
    [InlineData(Way.MovedOn)]
    [InlineData(Way.HalfMovedOn)]
    [InlineData(Way.InThePeriod)]
    [InlineData(Way.SentBack)]
    [InlineData(Way.SentBackFromStock)]
    [InlineData(Way.IssuedAndSentBack)]
    [InlineData(Way.IssuedAndMovedBack)]
    [InlineData(Way.OneOfTwoSentBack)]
    [InlineData(Way.SentBackNextMonth)]
    [InlineData(Way.IssuedAfter)]
    [InlineData(Way.SentBackAfter)]
    public void COST135_the_balances_do_not_depend_on_how_fast_costing_ran(Way way)
    {
        // [SCENARIO] COST135
        string[] Settled(bool behind)
        {
            var (h, _) = Book(way, behind);
            h.Run(Settle(Solvent, Dec26));
            h.Quiesce();
            return Balances(JournalOf(h));
        }

        Assert.Equal(Settled(false), Settled(true));
    }

    [Theory]
    [InlineData(Way.Issued, false)]
    [InlineData(Way.Issued, true)]
    [InlineData(Way.HalfMovedOn, false)]
    [InlineData(Way.InThePeriod, false)]
    [InlineData(Way.SentBack, false)]
    [InlineData(Way.SentBackNextMonth, true)]
    [InlineData(Way.OneOfTwoSentBack, true)]
    public async Task On_PostgreSQL_COST135_has_the_balances_of_the_company_in_memory(Way way, bool behind)
    {
        // [SCENARIO] COST135 on PostgreSQL
        var (h, log) = Book(way, behind);
        h.Run(Settle(Solvent, Dec26));
        h.Quiesce();

        await using var server = await Server.StartAsync(await postgres.CreateDatabaseAsync());
        await server.RunAsync([.. Givens(), .. Givens13c(new CycGivens(WithSolventBom: false)), LateCostRule(2, Nov(1))]);
        var costing = true;
        foreach (var (command, starts) in log)
        {
            costing = command is null ? starts : costing;
            if (command is not null)
            {
                await server.PostAsync(command);
            }

            if (costing)
            {
                await server.CostAsync();
            }
        }

        await server.PostAsync(Settle(Solvent, Dec26));
        await server.CostAsync();
        Assert.Equal(Balances(JournalOf(h)), Balances(await server.JournalAsync()));
    }

    private const string OldFingerprint = "written by the code of before";

    private static Command[] CloseNovemberAndDecember() => [new ClosePeriod(Id(), Nov(1)), new ClosePeriod(Id(), Dec(1))];

    private static StockIssueLine FromPlant => new(Solvent, 5m, Lot: "S-2");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task COST137_a_closed_month_with_another_fingerprint_stays_as_it_was_settled(bool wrongClosing)
    {
        // [SCENARIO] COST137: December was settled by the code of before, so its fingerprint is not the one worked out now; with wrongClosing also
        // the closing values it gave (#995). January is the first open month.
        var (h, _) = Book(Way.Issued, behind: false);
        h.Run(Settle(Solvent, Dec26));
        h.Quiesce();
        foreach (var close in CloseNovemberAndDecember())
        {
            h.Run(close);
        }

        // PLANT had 80 for 168.00; 80 went out and 64 came back from the cycle at the same cost: 64 of 80 at 2.10. L1 has 10 at 2.10.
        Assert.Equal((134.40m, 21.00m), (CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.ClosingValue, CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.ClosingValue));
        var name = InventoryM3bStreams.CostCycle(Company, Solvent, Dec26);
        h.Kernel.SeedRecord(name, h.Kernel.State<CostCycleState>(name)! with { Fingerprint = OldFingerprint });
        if (wrongClosing)
        {
            foreach (var (location, value) in new[] { (Plant, 136.00m), (L1, 22.00m) })
            {
                h.Kernel.SeedRecord(InventoryM3bStreams.CostCycleStream(Company, Solvent, location, Dec26), CycleStreamOf(h.Kernel, Solvent, location, Dec26)! with { ClosingValue = value });
            }
        }

        var closing = (Plant: CycleStreamOf(h.Kernel, Solvent, Plant, Dec26), L1: CycleStreamOf(h.Kernel, Solvent, L1, Dec26));
        var december = Json(h.Kernel.State<CostCycleState>(name)!);
        var entries = h.Kernel.Journal.Count;
        Assert.Empty(await h.Costing.SettleCyclesAsync(Jan(5), Ct));
        Assert.Equal(PeriodErrorCodes.Closed, h.Refuse(Settle(Solvent, Dec26)).Errors[0].Code);
        Assert.Equal(entries, h.Kernel.Journal.Count);

        h.Run(StockOut(Jan(4), Plant, FromPlant));
        entries = h.Kernel.Journal.Count;
        var attempt = Assert.Single(await h.Costing.SettleCyclesAsync(Feb(5), Ct));
        Assert.Equal((Jan27, CostBatchOutcome.Committed), (attempt.Period, attempt.Outcome));
        h.Quiesce();
        Assert.Empty(await h.Costing.SettleCyclesAsync(Feb(5), Ct));

        Assert.Equal(december, Json(h.Kernel.State<CostCycleState>(name)!));
        Assert.Equal(Json(new[] { closing.Plant, closing.L1 }), Json(new[] { CycleStreamOf(h.Kernel, Solvent, Plant, Dec26), CycleStreamOf(h.Kernel, Solvent, L1, Dec26) }));
        Assert.All(h.Kernel.Journal.Skip(entries), e => Assert.True(e.Entry.PostingDate >= Jan(1), $"An entry of {e.Entry.PostingDate}."));
        Assert.Equal((closing.Plant!.ClosingValue, closing.L1!.ClosingValue), (CycleStreamOf(h.Kernel, Solvent, Plant, Jan27)!.StartValue, CycleStreamOf(h.Kernel, Solvent, L1, Jan27)!.StartValue));

        // What the old closing value was wrong by stays: the settlement neither books it nor drops it.
        var rest = wrongClosing ? (1.60m, 1.00m) : (0m, 0m);
        Assert.Equal(rest, (CycleStreamOf(h.Kernel, Solvent, Plant, Jan27)!.ClosingValue - Inv(h.Kernel, Solvent), CycleStreamOf(h.Kernel, Solvent, L1, Jan27)!.ClosingValue - Inv(h.Kernel, Solvent, L1)));
        h.Run(new ClosePeriod(Id(), Jan(1)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task On_PostgreSQL_COST137_a_closed_month_with_another_fingerprint_stays_as_it_was_settled(bool wrongClosing)
    {
        // [SCENARIO] COST137 on PostgreSQL
        var (_, log) = Book(Way.Issued, behind: false);
        var database = await postgres.CreateDatabaseAsync();
        await using (var old = await Server.StartAsync(database))
        {
            await old.RunAsync([.. Givens(), .. Givens13c(new CycGivens(WithSolventBom: false)), LateCostRule(2, Nov(1)), .. log.Select(l => l.Command).OfType<Command>(), Settle(Solvent, Dec26), .. CloseNovemberAndDecember()]);
        }

        await using (var source = NpgsqlDataSource.Create(database))
        {
            await using var fingerprint = source.CreateCommand($"UPDATE stream SET state = jsonb_set(state, '{{fingerprint}}', '\"{OldFingerprint}\"') WHERE state ? 'fingerprint' AND state->>'period' = '{Dec26}'");
            Assert.Equal(1, await fingerprint.ExecuteNonQueryAsync(Ct));
            await using var closing = source.CreateCommand(
                $"UPDATE stream SET state = jsonb_set(state, '{{closingValue}}', CASE state->>'locationCode' WHEN 'L1' THEN '22.00'::jsonb ELSE '136.00'::jsonb END) WHERE state ? 'closingValue' AND state->>'period' = '{Dec26}' AND state->>'itemNo' = '{Solvent}'");
            Assert.True(!wrongClosing || await closing.ExecuteNonQueryAsync(Ct) == 2);
        }

        await using var server = await Server.StartAsync(database);
        var worker = new CostingWorker(server.Kernel, server.Kernel, TestContexts.Default.Tenant);
        Task<IReadOnlyList<CycleSettlementAttempt>> PassAsync(DateOnly today) => PeriodEndAsync(server, worker, today);
        Task<T?> ReadAsync<T>(StreamId name) where T : class => server.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Get<T>(name), Ct);
        static StreamId Row(string location, string period) => InventoryM3bStreams.CostCycleStream(Company, Solvent, location, period);

        var before = (Plant: await ReadAsync<CostCycleStreamState>(Row(Plant, Dec26)), L1: await ReadAsync<CostCycleStreamState>(Row(L1, Dec26)));
        Assert.Empty(await PassAsync(Jan(5)));
        await server.PostAsync(StockOut(Jan(4), Plant, FromPlant));
        await server.CostAsync();
        var entries = (await server.JournalAsync()).Length;
        var attempt = Assert.Single(await PassAsync(Feb(5)));
        Assert.Equal((Jan27, CostBatchOutcome.Committed), (attempt.Period, attempt.Outcome));
        await server.CostAsync();
        Assert.Empty(await PassAsync(Feb(5)));

        Assert.Equal(OldFingerprint, (await ReadAsync<CostCycleState>(InventoryM3bStreams.CostCycle(Company, Solvent, Dec26)))!.Fingerprint);
        Assert.Equal(Json(new[] { before.Plant, before.L1 }), Json(new[] { await ReadAsync<CostCycleStreamState>(Row(Plant, Dec26)), await ReadAsync<CostCycleStreamState>(Row(L1, Dec26)) }));
        Assert.All((await server.JournalAsync()).Skip(entries), e => Assert.True(e.PostingDate >= Jan(1), $"An entry of {e.PostingDate}."));
        Assert.Equal((before.Plant!.ClosingValue, before.L1!.ClosingValue), ((await ReadAsync<CostCycleStreamState>(Row(Plant, Jan27)))!.StartValue, (await ReadAsync<CostCycleStreamState>(Row(L1, Jan27)))!.StartValue));
        await server.PostAsync(new ClosePeriod(Id(), Jan(1)));
    }

    /// <summary>The worker sees every event again, then runs its period-end pass.</summary>
    private static async Task<IReadOnlyList<CycleSettlementAttempt>> PeriodEndAsync(Server server, CostingWorker worker, DateOnly today)
    {
        foreach (var e in await server.Kernel.ReadLogAsync(Ct))
        {
            await worker.HandleAsync(e, Ct);
        }

        return await worker.SettleCyclesAsync(today, Ct);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("closed")]
    public async Task On_PostgreSQL_COST138_what_the_code_of_before_wrote_off_comes_back_in_an_open_month_only(string month)
    {
        // [SCENARIO] COST138: the code of before settled December of COST135's "sent back" without the freight, and wrote the 40.00 of the 20
        // that came back from L1 off to the adjustment account.
        await using var server = await Server.StartAsync(await LoadAsync(postgres, Path.Combine("AverageLateCost", "Fixtures", $"before-911-sent-back-{month}.json.gz")));
        var row = InventoryM3bStreams.CostCycleStream(Company, Solvent, Plant, Dec26);
        Task<CostCycleStreamState?> RowAsync() => server.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Get<CostCycleStreamState>(row), Ct);
        var (was, before) = (await RowAsync(), await server.JournalAsync());
        Assert.Equal(40.00m, was!.Rest);

        var worker = new CostingWorker(server.Kernel, server.Kernel, TestContexts.Default.Tenant);
        var attempts = await PeriodEndAsync(server, worker, Jan(5));
        await server.CostAsync();
        Assert.Empty(await PeriodEndAsync(server, worker, Jan(5)));
        var (now, after) = (await RowAsync(), await server.JournalAsync());
        if (month == "closed")
        {
            Assert.Empty(attempts);
            Assert.Equal(Json(was), Json(now));
            Assert.Equal(before.Length, after.Length);
            return;
        }

        Assert.Equal((Dec26, CostBatchOutcome.Committed), (Assert.Single(attempts).Period, attempts[0].Outcome));
        var stock = new StockRef(Solvent, Plant);
        Assert.Equal((0m, was.ClosingQuantity), (now!.Rest, now.ClosingQuantity));
        Assert.Equal(now.ClosingValue, Sum(after, InventoryAccount, stock));
        Assert.Equal(-40.00m, Sum(after, Adjustment) - Sum(before, Adjustment));
        Assert.Equal(0m, Sum(after, InventoryAccount, new StockRef(Solvent, L1)));
        var pool = await server.Kernel.ReadCommittedAsync(TestContexts.Default, r => r.Get<CostState>(InventoryStreams.Cost(Company, Solvent, Plant)), Ct);
        Assert.Equal(now.ClosingValue, pool!.PoolValue);
    }
}
