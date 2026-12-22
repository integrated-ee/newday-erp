namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// The options of SRE11 of docs/specs/standard-reports.md (#95): how many range reconciliations a server reads at once, and
/// how long a further one waits. What a server does with them is tested on the host (<c>VatReconciliationBusyTests</c>).
/// </summary>
public sealed class RangeReconciliationLimitTests
{
    [Fact]
    public void SRE11_two_are_read_at_once_and_a_further_one_waits_30_seconds_unless_the_host_says_otherwise()
    {
        var options = new TaxReturnReadOptions();

        Assert.Equal((2, TimeSpan.FromSeconds(30)), (options.MaxConcurrentReconciliations, options.ReconciliationWait));
    }

    [Fact]
    public void SRE11_the_lowest_and_the_highest_values_are_kept_as_given()
    {
        var least = new TaxReturnReadOptions { MaxConcurrentReconciliations = 1, ReconciliationWait = TimeSpan.Zero };
        var most = new TaxReturnReadOptions { MaxConcurrentReconciliations = 1000, ReconciliationWait = TimeSpan.FromHours(1) };

        Assert.Equal((1, TimeSpan.Zero), (least.MaxConcurrentReconciliations, least.ReconciliationWait));
        Assert.Equal((1000, TimeSpan.FromHours(1)), (most.MaxConcurrentReconciliations, most.ReconciliationWait));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(int.MinValue)]
    public void SRE11_a_server_that_would_read_none_at_once_is_refused(int places) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => new TaxReturnReadOptions { MaxConcurrentReconciliations = places });

    [Fact]
    public void SRE11_a_wait_below_zero_or_over_an_hour_is_refused()
    {
        // Timeout.InfiniteTimeSpan is −1 ms: a wait without an end is not one of the values.
        foreach (var wait in new[] { Timeout.InfiniteTimeSpan, TimeSpan.FromTicks(-1), TimeSpan.FromHours(1) + TimeSpan.FromTicks(1), TimeSpan.MaxValue })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new TaxReturnReadOptions { ReconciliationWait = wait });
        }
    }
}
