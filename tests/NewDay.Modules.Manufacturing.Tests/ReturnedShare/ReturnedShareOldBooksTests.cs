using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Manufacturing.Tests.ReturnedShare.ReturnedShareKit;
using static NewDay.Modules.Manufacturing.Tests.ReversalAfterLateCost.LateCostBackOldBooksTests;

namespace NewDay.Modules.Manufacturing.Tests.ReturnedShare;

/// <summary>
/// #919, books written before it: what costing put on 4000 for a purchase return comes back out of 4000, not out of 4020. The
/// account is the one that was posted to, not the one the rule gives now. Needs Docker.
/// </summary>
public sealed class ReturnedShareOldBooksTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    private const string Fixture = "main-7ab77835-returned-shares.json.gz";
    private const string Reversed = "OLD-REVERSED";
    private const string Credited = "OLD-CREDITED";
    private const string Invoiced = "OLD-INVOICED";
    private const string Other = "OLD-OTHER";
    private const string Average = "OLD-AVERAGE";
    private const string Twice = "OLD-TWICE";
    private const string Late = "OLD-LATE";
    private static readonly string[] Lines = [Reversed, Credited, Invoiced, Other, Average, Twice, Late];

    /// <summary>
    /// What <see cref="Fixture"/> holds, written and costed by main at 7ab77835. GR-5: 10 of each item at 2.00; GR-6: 10 more OLD-OTHER at
    /// 3.00, of which 12 are issued. 3 of each are returned to V1 (PRT-1 to PRT-7, in the order of the lines), with freight of 5.00 on
    /// all but OLD-INVOICED, which V1 invoiced at 2.50 first, and OLD-OTHER. Made by a throwaway test as Perf515's fixture.
    /// </summary>
    internal static Command[] History() =>
    [
        CreateV4(), LateCostRule(2, Nov(1)),
        .. Lines.Select(i => Item(i, i, "PCS", Goods, i == Average ? CostingMethod.Average : CostingMethod.Fifo)),
        Po(V1, Nov(2), Plant, [.. Lines.Select(i => PoLine(i, 10m, 2.00m))]), IssuePo("PO-4"),
        Receive("PO-4", Nov(2), [.. Lines.Select((_, n) => RcLine(n + 1, 10m))]),
        Po(V1, Nov(3), Plant, PoLine(Other, 10m, 3.00m)), IssuePo("PO-5"), Receive("PO-5", Nov(3), RcLine(1, 10m)),
        StockOut(Nov(4), Plant, ILine(Other, 12m)), Invoice(10m, LineOf(Invoiced)),
        .. Lines.Select((_, n) => Return(V1, "GR-5", 3m, n + 1)),
        .. new[] { Reversed, Credited, Average, Twice }.Select(i => Freight(line: LineOf(i))),
    ];

    /// <summary>The last command, which no worker had costed.</summary>
    internal static Command NotCosted() => Freight(line: LineOf(Late));

    public static TheoryData<string> Cases => [.. Lines];

    [Theory]
    [MemberData(nameof(Cases))]
    public async Task What_was_posted_to_4000_before_the_change_comes_back_out_of_4000(string item)
    {
        // [SCENARIO] OR214. Each case has its own copy of the books.
        var database = await LoadAsync(postgres, "ReturnedShare", Fixture);
        await using var kernel = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);

        // New workers get every event again. Only the freight nobody had costed changes anything, and by the new rule. Its 5.00
        // was on 4020 with V4.
        var upgraded = await StepAsync();
        switch (item)
        {
            case Late:
                Assert.Equal(new Books(0m, 1.50m, 0m, -5.00m, 17.50m), upgraded);
                break;

            // The return's 1.50 of freight leaves 4000 with the reversal, or with the credit.
            case Reversed or Average:
                Assert.Equal(new Books(-1.50m, 0m, 0m, 0m, 25.00m), await StepAsync(Undo(ReturnOf(item))));
                break;
            case Credited:
                Assert.Equal(new Books(-1.50m, 0m, 0m, 0m, 14.00m), await StepAsync(Credit(LineOf(item))));
                break;

            // The base cost too: the 3.00 that GR-6's layer cost more.
            case Other:
                Assert.Equal(new Books(-3.00m, 0m, 0m, 0m, 24.00m), await StepAsync(Undo(ReturnOf(item))));
                break;

            // Nothing had been posted for it: 7.50 was the cost of base and share together.
            case Invoiced:
                Assert.Equal(new Books(0m, 0m, 0m, 0m, 25.00m), await StepAsync(Undo(ReturnOf(item))));
                break;

            // One share before the change and one after it: each comes back from where it is.
            case Twice:
                Assert.Equal(new Books(0m, 1.50m, 0m, 0m, 21.00m), await StepAsync(Freight(line: LineOf(item))));
                Assert.Equal(new Books(-1.50m, -1.50m, 0m, 0m, 30.00m), await StepAsync(Undo(ReturnOf(item))));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(item), item, null);
        }

        Task<Books> StepAsync(params Command[] commands) => ReturnedShareOldBooksTests.StepAsync(kernel, item, commands);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OR216_when_one_of_two_freights_is_credited_the_newest_share_goes_first(bool oldAmountFirst)
    {
        // [SCENARIO] OR216. The return has 1.50 on 4000 from before the change and gets 3.00 of a freight of 10.00 on 4020.
        var database = await LoadAsync(postgres, "ReturnedShare", Fixture);
        await using var kernel = await PostgresKernel.CreateAsync(database, TestModules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, Ct);
        await StepAsync(kernel, Twice);
        Assert.Equal(new Books(0m, 3.00m, 0m, 0m, 24.50m), await StepAsync(kernel, Twice, Freight(amount: 10.00m, line: LineOf(Twice))));

        var (first, second) = oldAmountFirst ? (5.00m, 10.00m) : (10.00m, 5.00m);
        Assert.Equal(
            oldAmountFirst ? new Books(0m, -1.50m, 0m, 0m, 21.00m) : new Books(0m, -3.00m, 0m, 0m, 17.50m),
            await StepAsync(kernel, Twice, Credit(LineOf(Twice), first)));
        Assert.Equal(
            oldAmountFirst ? new Books(-1.50m, -1.50m, 0m, 0m, 14.00m) : new Books(-1.50m, 0m, 0m, 0m, 14.00m),
            await StepAsync(kernel, Twice, Credit(LineOf(Twice), second)));
    }

    /// <summary>Runs the commands, gives every event to new workers, and returns what that changed.</summary>
    private static async Task<Books> StepAsync(PostgresKernel kernel, string item, params Command[] commands)
    {
        var before = (await kernel.ReadJournalAsync(Ct)).Count;
        await ExecuteAsync(kernel, commands);
        await CostAsync(kernel);
        return Changed([.. (await kernel.ReadJournalAsync(Ct)).Select(e => e.Entry)], before, item);
    }

    private static int LineOf(string item) => Array.IndexOf(Lines, item) + 1;

    private static string ReturnOf(string item) => $"PRT-{LineOf(item)}";
}
