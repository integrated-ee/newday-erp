using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ForwardingByHand;
using NewDay.Modules.Manufacturing.Tests.ForwardingPages;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Throwaway: with one place of the fix of #1005 broken on purpose, the test for it must fail. Run alone, with a filter.</summary>
public sealed class MutantTests(ManufacturingPostgres postgres, ITestOutputHelper output) : IClassFixture<ManufacturingPostgres>
{
    [Theory]
    [InlineData(0, "several lines")]
    [InlineData(0, "thousand orders")]
    [InlineData(0, "thousand orders, average")]
    [InlineData(0, "given back")]
    [InlineData(0, "given back, average")]
    [InlineData(0, "old notice")]
    [InlineData(0, "old notice, average")]
    [InlineData(0, "single pieces")]
    [InlineData(0, "waits again")]
    [InlineData(0, "cycle")]
    [InlineData(1, "several lines")]
    [InlineData(2, "thousand orders")]
    [InlineData(2, "given back")]
    [InlineData(3, "given back, average")]
    [InlineData(4, "several lines")]
    [InlineData(5, "old notice")]
    [InlineData(6, "old notice")]
    [InlineData(6, "old notice, average")]
    [InlineData(7, "single pieces")]
    [InlineData(8, "single pieces")]
    [InlineData(9, "waits again")]
    [InlineData(10, "old notice")]
    [InlineData(10, "old notice, average")]
    [InlineData(11, "cycle")]
    [InlineData(12, "several lines")]
    public async Task Is_noticed(int mutant, string test)
    {
        ManyTakesTests.Measure = false;
        CountingReads.Mutant = mutant;
        try
        {
            var many = new ManyTakesTests(postgres);
            var failed = await Record.ExceptionAsync(() => test switch
            {
                "several lines" => many.Freight_on_several_lines_of_a_receipt_reaches_every_issue(3, 1000, false),
                "thousand orders" => many.Freight_on_a_receipt_that_a_thousand_orders_used_reaches_every_order(CostingMethod.Fifo),
                "thousand orders, average" => many.Freight_on_a_receipt_that_a_thousand_orders_used_reaches_every_order(CostingMethod.Average),
                "given back" => many.Freight_on_a_receipt_that_600_orders_used_and_gave_back_stays_with_the_goods(CostingMethod.Fifo),
                "given back, average" => many.Freight_on_a_receipt_that_600_orders_used_and_gave_back_stays_with_the_goods(CostingMethod.Average),
                "old notice" => many.A_service_that_stops_after_every_batch_applies_each_of_3000_lines_once(CostingMethod.Fifo, true),
                "old notice, average" => many.A_service_that_stops_after_every_batch_applies_each_of_3000_lines_once(CostingMethod.Average, true),
                "single pieces" => many.Freight_on_the_material_of_3000_single_pieces_reaches_each_of_them(true),
                "waits again" => new ForwardingByHandTests(postgres).A_layer_that_waits_again_where_it_waited_before_is_passed_on_by_the_service(false),
                "cycle" => Task.Run(() => new CycleScanMarkTests().A_notice_dated_after_the_period_holds_its_settlement_only_while_it_is_applied_in_part(true), TestContext.Current.CancellationToken),
                _ => throw new ArgumentOutOfRangeException(nameof(test)),
            });
            output.WriteLine($"{mutant} {test}: {failed?.GetType().Name} {failed?.Message}");
            Assert.True(mutant == 0 ? failed is null : failed is not null, $"{(mutant == 0 ? "Without a mutant this fails" : $"Mutant {mutant} is not noticed by")}: {test}. {failed}");
        }
        finally
        {
            CountingReads.Mutant = 0;
        }
    }
}
