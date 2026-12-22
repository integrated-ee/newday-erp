using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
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

        /// <summary>Moved and 5 issued in December; 5 moved back to PLANT when SOLVENT was a member.</summary>
        InThePeriod,

        /// <summary>Moved in December, and the transfer reversed when SOLVENT was a member.</summary>
        SentBack,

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

        var december = way is Way.InThePeriod or Way.SentBack;
        DateOnly Day(int day) => december ? Dec(1) : Nov(day);
        PostStockTransfer Moved(string from, string to, DateOnly date, decimal quantity) => new(Id(), date, from, to, [new StockTransferLine(Solvent, quantity, Lot: "S-1")]);
        PostStockIssue Out(DateOnly date, decimal quantity) => StockOut(date, L1, new StockIssueLine(Solvent, quantity, Lot: "S-1"));

        var po = No(Go(Po(V1, Day(2), Plant, PoLine(Solvent, 100m, 2.00m))), "PO");
        Go(IssuePo(po));
        var receipt = No(Go(Receive(po, Day(2), RcLine(1, 100m, "S-1"))), "GR");
        if (behind)
        {
            h.StopCosting();
            log.Add((null, false));
        }

        var transfer = No(Go(Moved(Plant, L1, Day(5), 20m)), "ST");
        if (way is Way.Issued or Way.InThePeriod)
        {
            Go(Out(Day(6), way == Way.Issued ? 10m : 5m));
        }
        else if (way == Way.MovedOn)
        {
            Go(Moved(L1, L2, Nov(6), 20m));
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
            case Way.SentBack:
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

            Assert.Equal(0m, CycleStreamOf(h.Kernel, item, location, Dec26)?.Rest ?? 0m);
        }

        if (way == Way.Issued)
        {
            // 20 moved at 2.00 and 2.00 of freight, half of it gone; PLANT has 80 of the 100 and 8.00 of the freight.
            Assert.Equal((21.00m, 21.00m, 168.00m), (CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.StartValue, CycleStreamOf(h.Kernel, Solvent, L1, Dec26)!.ClosingValue, CycleStreamOf(h.Kernel, Solvent, Plant, Dec26)!.StartValue));
        }

        EveryEntryBalances(h.Kernel);
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Theory]
    [InlineData(Way.Issued)]
    [InlineData(Way.MovedOn)]
    [InlineData(Way.InThePeriod)]
    [InlineData(Way.SentBack)]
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
    [InlineData(Way.InThePeriod, false)]
    [InlineData(Way.SentBack, false)]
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
}
