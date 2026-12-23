using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing.Tests.ForwardingPages;

/// <summary>Throwaway: ends with the numbers of each history as an error.</summary>
[Collection("One at a time: a mutant is a static value")]
public sealed class MeasureManyTests(ManufacturingPostgres postgres) : IClassFixture<ManufacturingPostgres>
{
    [Theory]
    [InlineData("several lines")]
    [InlineData("thousand orders")]
    [InlineData("600 orders")]
    [InlineData("moved")]
    [InlineData("moved and issued")]
    [InlineData("later issue")]
    [InlineData("returned")]
    [InlineData("same day, FIFO")]
    [InlineData("same day, average")]
    [InlineData("returns reversed")]
    public async Task Numbers(string test)
    {
        CountingReads.Mutant = 100;
        try
        {
            var many = new ManyTakesTests(postgres);
            var measured = await Record.ExceptionAsync(() => test switch
            {
                "several lines" => many.Freight_on_several_lines_of_a_receipt_reaches_every_issue(3, 1000, false, CostingMethod.Average),
                "thousand orders" => many.Freight_on_a_receipt_that_a_thousand_orders_used_reaches_every_order(CostingMethod.Average, true),
                "600 orders" => many.Freight_on_a_receipt_that_600_orders_used_and_gave_back_stays_with_the_goods(CostingMethod.Average, true),
                "moved" => many.Freight_on_a_receipt_that_was_moved_on_many_lines_follows_the_goods(false, CostingMethod.Average),
                "moved and issued" => many.Freight_on_a_receipt_that_was_moved_on_many_lines_follows_the_goods(true, CostingMethod.Average),
                "later issue" => many.Freight_on_an_average_receipt_is_shared_out_before_a_later_issue_is_costed(false, false),
                "returned" => many.Freight_on_goods_that_customers_returned_stays_with_them(),
                "same day, FIFO" => many.What_490_orders_give_back_on_the_day_of_the_freight_is_costed(CostingMethod.Fifo),
                "same day, average" => many.What_490_orders_give_back_on_the_day_of_the_freight_is_costed(CostingMethod.Average),
                "returns reversed" => many.Returns_of_500_shipments_that_are_reversed_on_one_day_are_costed(),
                _ => throw new ArgumentOutOfRangeException(nameof(test)),
            });
            Assert.Fail($"{test}: {measured?.Message}");
        }
        finally
        {
            CountingReads.Mutant = 0;
        }
    }
}
