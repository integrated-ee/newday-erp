using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>Throwaway: what happens when one line takes goods from many layers. It fails to show its result.</summary>
public sealed class ManyLayersProbeTests
{
    private const string Long = "LONG";

    [Theory]
    [InlineData(2000)]
    [InlineData(2400)]
    [InlineData(2600)]
    [InlineData(3000)]
    public async Task One_issue_line_that_takes_from_many_layers(int layers)
    {
        var kernel = ClockedKernel(
        [
            .. Givens(), .. GStockM2(), Item(Long, "Many layers", "PCS", Goods, CostingMethod.Fifo),
            .. Enumerable.Repeat(0, layers / 200).Select(_ => StockIn(Nov(2), Plant, [.. Enumerable.Repeat(RLine(Long, 1m, 2.00m), 200)])),
        ]);
        await ServeAsync(kernel);
        Run(kernel, StockOut(Nov(5), Plant, ILine(Long, layers)));
        var sent = await ServeAsync(kernel);
        var last = kernel.Execute(TestContexts.Default, CommandPlan.Of(new AdjustCost(Id(), Long, Plant)));
        Assert.Fail($"{layers} layers: the service {string.Join(", ", sent.GroupBy(a => $"{a.Outcome} {a.Error?.Code}").Select(g => $"{g.Count()} x {g.Key}"))}; by hand {(last.Committed ? "committed" : Json(last.Errors))}");
    }

    private static async Task<List<CostBatchAttempt>> ServeAsync(InMemoryKernel kernel)
    {
        var service = new CostingWorker(kernel, kernel, TestContexts.Default.Tenant);
        var sent = new List<CostBatchAttempt>();
        var delivered = 0;
        for (var log = kernel.Log; delivered < log.Count; log = kernel.Log)
        {
            for (; delivered < log.Count; delivered++)
            {
                sent.AddRange(await service.HandleAsync(log[delivered], Ct));
            }
        }

        return sent;
    }
}
