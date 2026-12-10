using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>Spec C3 and the "Prices of a period" rule: billing periods anchored on the start date, and indexed unit prices. Pure.</summary>
public sealed class ContractPeriodTests
{
    private static (DateOnly, DateOnly) P(DateOnly start, BillingInterval interval, int index)
    {
        var period = ContractPeriods.Period(start, interval, index);
        return (period.Start, period.End);
    }

    [Fact]
    public void C3_monthly_periods_from_the_first_of_a_month_are_calendar_months()
    {
        Assert.Equal((Nov(1), Nov(30)), P(Nov(1), BillingInterval.Monthly, 0));
        Assert.Equal((Dec(1), Dec(31)), P(Nov(1), BillingInterval.Monthly, 1));
        Assert.Equal((D(2027, 1, 1), D(2027, 1, 31)), P(Nov(1), BillingInterval.Monthly, 2));
        Assert.Equal((D(2027, 2, 1), D(2027, 2, 28)), P(Nov(1), BillingInterval.Monthly, 3));
    }

    [Fact]
    public void C3_quarterly_and_yearly_periods()
    {
        Assert.Equal((Oct(1), Dec(31)), P(Oct(1), BillingInterval.Quarterly, 0));
        Assert.Equal((D(2027, 1, 1), D(2027, 3, 31)), P(Oct(1), BillingInterval.Quarterly, 1));
        Assert.Equal((D(2026, 3, 15), D(2027, 3, 14)), P(D(2026, 3, 15), BillingInterval.Yearly, 0));
        Assert.Equal((D(2027, 3, 15), D(2028, 3, 14)), P(D(2026, 3, 15), BillingInterval.Yearly, 1));
    }

    [Fact]
    public void C3_periods_from_the_15th_run_to_the_14th()
    {
        Assert.Equal((Nov(15), Dec(14)), P(Nov(15), BillingInterval.Monthly, 0));
        Assert.Equal((Dec(15), D(2027, 1, 14)), P(Nov(15), BillingInterval.Monthly, 1));
    }

    [Fact]
    public void C3_a_start_on_the_31st_is_always_counted_from_the_original_start()
    {
        // AddMonths clamps to the month's last day, counted from 31 Jan each time: 28 Feb, then 31 Mar (not 28 Mar).
        Assert.Equal((D(2027, 1, 31), D(2027, 2, 27)), P(D(2027, 1, 31), BillingInterval.Monthly, 0));
        Assert.Equal((D(2027, 2, 28), D(2027, 3, 30)), P(D(2027, 1, 31), BillingInterval.Monthly, 1));
        Assert.Equal((D(2027, 3, 31), D(2027, 4, 29)), P(D(2027, 1, 31), BillingInterval.Monthly, 2));
        Assert.Equal((D(2027, 4, 30), D(2027, 5, 30)), P(D(2027, 1, 31), BillingInterval.Monthly, 3));
    }

    [Fact]
    public void C3_a_leap_day_start_yearly()
    {
        Assert.Equal((D(2028, 2, 29), D(2029, 2, 27)), P(D(2028, 2, 29), BillingInterval.Yearly, 0));
        Assert.Equal((D(2029, 2, 28), D(2030, 2, 27)), P(D(2028, 2, 29), BillingInterval.Yearly, 1));
    }

    [Fact]
    public void C3_periods_follow_each_other_without_gaps_or_overlaps()
    {
        foreach (var interval in Enum.GetValues<BillingInterval>())
        {
            foreach (var start in new[] { Nov(1), D(2027, 1, 31), D(2026, 8, 30), D(2028, 2, 29) })
            {
                var previous = ContractPeriods.Period(start, interval, 0);
                Assert.Equal(start, previous.Start);
                for (var k = 1; k < 30; k++)
                {
                    var next = ContractPeriods.Period(start, interval, k);
                    Assert.Equal(previous.End.AddDays(1), next.Start);
                    Assert.Equal(start.AddMonths(k * ContractPeriods.Months(interval)), next.Start);
                    Assert.True(next.End >= next.Start);
                    previous = next;
                }
            }
        }
    }

    [Fact]
    public void C3_months_per_interval()
    {
        Assert.Equal(1, ContractPeriods.Months(BillingInterval.Monthly));
        Assert.Equal(3, ContractPeriods.Months(BillingInterval.Quarterly));
        Assert.Equal(12, ContractPeriods.Months(BillingInterval.Yearly));
    }

    [Fact]
    public void C3_due_is_the_start_in_advance_and_the_end_in_arrears()
    {
        var q4 = new ContractPeriod(Oct(1), Dec(31));

        Assert.Equal(Oct(1), ContractPeriods.Due(q4, BillingTiming.InAdvance));
        Assert.Equal(Dec(31), ContractPeriods.Due(q4, BillingTiming.InArrears));
    }

    [Fact]
    public void Prices_without_an_indexation_on_or_before_the_period_are_the_base_price()
    {
        Assert.Equal(49.90m, ContractPricing.UnitPrice(49.90m, [], Nov(1), 2));
        Assert.Equal(49.90m, ContractPricing.UnitPrice(49.90m, [new ContractIndexation(Dec(1), 3.5m)], Nov(1), 2));
        Assert.Equal(0.123456m, ContractPricing.UnitPrice(0.123456m, [new ContractIndexation(Dec(1), 3.5m)], Nov(1), 2));
    }

    [Fact]
    public void Prices_from_the_indexation_date_on_are_raised_and_rounded_half_away_from_zero()
    {
        // C19: 49.90 × 1.035 = 51.6465 → 51.65; 60.00 × 1.035 = 62.10.
        Assert.Equal(51.65m, ContractPricing.UnitPrice(49.90m, [new ContractIndexation(Dec(1), 3.5m)], Dec(1), 2));
        Assert.Equal(51.65m, ContractPricing.UnitPrice(49.90m, [new ContractIndexation(Dec(1), 3.5m)], D(2027, 1, 1), 2));
        Assert.Equal(62.10m, ContractPricing.UnitPrice(60.00m, [new ContractIndexation(Dec(1), 3.5m)], Dec(1), 2));
        // 10.00 × 1.00125 = 10.0125 → 10.01; 0.03 × 1.5 = 0.045 → 0.05 (half away from zero; to even would give 0.04).
        Assert.Equal(10.01m, ContractPricing.UnitPrice(10.00m, [new ContractIndexation(Dec(1), 0.125m)], Dec(1), 2));
        Assert.Equal(0.05m, ContractPricing.UnitPrice(0.03m, [new ContractIndexation(Dec(1), 50m)], Dec(1), 2));
    }

    [Fact]
    public void C20_indexations_compound_in_date_order_rounding_each_step()
    {
        // 1.11 → 1.1655 → 1.17 → 1.2285 → 1.23; unrounded compounding would give 1.223775 → 1.22, adding percents 1.221 → 1.22.
        ContractIndexation[] given = [new(Nov(1), 5m), new(Oct(1), 5m)];

        Assert.Equal(1.11m, ContractPricing.UnitPrice(1.11m, given, Sep(1), 2));
        Assert.Equal(1.17m, ContractPricing.UnitPrice(1.11m, given, Oct(1), 2));
        Assert.Equal(1.23m, ContractPricing.UnitPrice(1.11m, given, Nov(1), 2));
    }

    [Fact]
    public void Prices_go_down_with_a_negative_percent_and_use_the_currency_precision()
    {
        Assert.Equal(45.00m, ContractPricing.UnitPrice(50.00m, [new ContractIndexation(Dec(1), -10m)], Dec(1), 2));
        Assert.Equal(1035m, ContractPricing.UnitPrice(1000m, [new ContractIndexation(Dec(1), 3.5m)], Dec(1), 0));
        Assert.Equal(1.036m, ContractPricing.UnitPrice(1.001m, [new ContractIndexation(Dec(1), 3.5m)], Dec(1), 3));
    }
}
