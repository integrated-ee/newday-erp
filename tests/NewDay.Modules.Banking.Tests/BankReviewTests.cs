using NewDay.Kernel;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>Review of #68 (new tests, implementer): a reference too long for pain.001 and sign-in times ahead of the clock.</summary>
public sealed class BankReviewTests
{
    [Fact]
    public void A_payment_whose_reference_is_longer_than_35_characters_is_refused_on_its_line_never_cut()
    {
        var kernel = WithParties();
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(10.00m, reference: new string('7', 36)));

        Refused(kernel, P, new CreatePaymentFile(Id(), Guid.NewGuid(), Lhv, Nov20, [new PaymentFileLine("PM-1")]), BankErrors.FileReferenceTooLong, "lines[0].paymentNo");
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(6, false)]
    public void A_sign_in_time_ahead_of_the_kernels_clock_counts_as_now_only_within_5_minutes(int minutesAhead, bool accepted)
    {
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var kernel = NewKernel(clock, NewLhv(), NewVendor());
        ConfirmAccounts(kernel, VendorV, new VendorBankAccount(IbanA, BicA));
        Given(kernel, P, Pay(10.00m));
        var ahead = P with { SignedInAt = clock.Now.AddMinutes(minutesAhead) };

        var result = kernel.Execute(ahead, CommandPlan.Of(new CreatePaymentFile(Id(), Guid.NewGuid(), Lhv, Nov20, [new PaymentFileLine("PM-1")])));

        Assert.Equal(accepted, result.Committed);
        Assert.Equal(accepted, !result.Errors.Any(e => e.Code == KernelErrorCodes.RecentSignInRequired));
    }
}
