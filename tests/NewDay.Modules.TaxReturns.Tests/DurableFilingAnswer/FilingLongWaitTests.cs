using NewDay.Host.TaxFiling;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md WL40 (#1061): the filing worker says each hour that a filing waits for a failure of the moment
/// or for an authority that cannot be asked. An authority that is still at work asks for the wait, which is a normal one.
/// </summary>
public sealed class FilingLongWaitTests
{
    [Fact]
    public void WL40_an_authority_that_is_still_at_work_gives_no_hourly_error()
    {
        // [SCENARIO] WL40: also when the submission itself had run into a time limit before the authority said so.
        Assert.False(TaxFilingService.IsLongWait(Deferred(TaxFilingDeferral.InProgress, null)));
        Assert.False(TaxFilingService.IsLongWait(Deferred(TaxFilingDeferral.InProgress, new TimeoutException("injected"))));
    }

    [Theory]
    [InlineData(TaxFilingDeferral.QueryFailed)]
    [InlineData(TaxFilingDeferral.UnknownDelivery)]
    public void WL40_an_authority_that_cannot_be_asked_or_cannot_say_gives_it(TaxFilingDeferral reason)
    {
        // [SCENARIO] WL40
        Assert.True(TaxFilingService.IsLongWait(Deferred(reason, null)));
        Assert.True(TaxFilingService.IsLongWait(Deferred(reason, new HttpRequestException("injected"))));
    }

    [Fact]
    public void WL40_a_failure_of_the_moment_gives_it_and_a_bug_does_not()
    {
        // [SCENARIO] WL40
        Assert.True(TaxFilingService.IsLongWait(new TimeoutException("injected")));
        Assert.False(TaxFilingService.IsLongWait(new InvalidOperationException("injected")));
    }

    private static TaxFilingDeferredException Deferred(TaxFilingDeferral reason, Exception? cause) => new("injected", null!, reason, cause);
}
