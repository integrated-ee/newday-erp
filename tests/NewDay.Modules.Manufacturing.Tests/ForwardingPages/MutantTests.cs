using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing.Tests.ForwardingPages;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>Throwaway: with one place of the fix of #943 broken on purpose, the test for it must fail. Run alone, with a filter.</summary>
[Collection("One at a time: a mutant is a static value")]
public sealed class MutantTests(ManufacturingPostgres postgres, ITestOutputHelper output) : IClassFixture<ManufacturingPostgres>
{
    [Theory]
    [InlineData(0, "later issue")]
    [InlineData(0, "by hand")]
    [InlineData(0, "thousand orders")]
    [InlineData(0, "old books")]
    [InlineData(0, "returned")]
    [InlineData(0, "same day")]
    [InlineData(0, "same day, average")]
    [InlineData(0, "returns reversed")]
    [InlineData(0, "several lines")]
    [InlineData(0, "cycle")]
    [InlineData(0, "nothing left")]
    [InlineData(0, "notices by hand")]
    [InlineData(0, "property")]
    [InlineData(0, "random days")]
    [InlineData(1, "later issue")]
    [InlineData(2, "by hand")]
    [InlineData(3, "thousand orders")]
    [InlineData(4, "later issue")]
    [InlineData(5, "old books")]
    [InlineData(6, "old books")]
    [InlineData(7, "returned")]
    [InlineData(8, "later issue")]
    [InlineData(9, "returns reversed")]
    [InlineData(10, "several lines")]
    [InlineData(11, "cycle")]
    [InlineData(12, "by hand")]
    [InlineData(13, "nothing left")]
    [InlineData(14, "notices by hand")]
    [InlineData(15, "notices by hand")]
    [InlineData(1, "random days")]
    [InlineData(2, "random days")]
    [InlineData(7, "random days")]
    [InlineData(8, "random days")]
    [InlineData(10, "random days")]
    [InlineData(14, "random days")]
    [InlineData(100, "random days")]
    [InlineData(101, "random days")]
    [InlineData(102, "random days")]
    public async Task Is_noticed(int mutant, string test)
    {
        CountingReads.Mutant = mutant;
        try
        {
            var many = new ManyTakesTests(postgres);
            var few = new ShortPagesTests(postgres, output);
            var failed = await Record.ExceptionAsync(() => test switch
            {
                "later issue" => many.Freight_on_an_average_receipt_is_shared_out_before_a_later_issue_is_costed(false, false),
                "thousand orders" => many.Freight_on_a_receipt_that_a_thousand_orders_used_reaches_every_order(CostingMethod.Average, true),
                "returned" => many.Freight_on_goods_that_customers_returned_stays_with_them(),
                "same day" => many.What_490_orders_give_back_on_the_day_of_the_freight_is_costed(CostingMethod.Fifo),
                "same day, average" => many.What_490_orders_give_back_on_the_day_of_the_freight_is_costed(CostingMethod.Average),
                "returns reversed" => many.Returns_of_500_shipments_that_are_reversed_on_one_day_are_costed(),
                "several lines" => many.Freight_on_several_lines_of_a_receipt_reaches_every_issue(3, 1000, false, CostingMethod.Average),
                "by hand" => few.Movements_given_by_hand_wait_until_a_late_cost_is_shared_out(),
                "old books" => few.Books_of_before_911_are_looked_through_in_several_batches(),
                "cycle" => few.The_settlement_of_a_new_member_waits_for_a_late_cost_that_is_shared_out(),
                "nothing left" => few.A_batch_ends_also_where_nothing_left(),
                "notices by hand" => few.Notices_given_by_hand_are_applied_while_a_late_cost_is_shared_out(),
                "random days" => new SharedOutPropertyTests(output).Property_short_pages_and_costing_by_hand_give_every_line_the_same_cost(),
                "property" => few.Property_short_pages_give_every_line_the_same_cost_as_long_ones(),
                _ => throw new ArgumentOutOfRangeException(nameof(test)),
            });
            output.WriteLine($"{mutant} {test}: {failed?.GetType().Name} {failed?.Message}");
            Assert.False(mutant >= 100, failed?.Message);
            Assert.True(mutant == 0 ? failed is null : failed is not null, $"{(mutant == 0 ? "Without a mutant this fails" : $"Mutant {mutant} is not noticed by")}: {test}. {failed}");
        }
        finally
        {
            CountingReads.Mutant = 0;
        }
    }
}
