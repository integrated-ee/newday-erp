using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec docs/specs/refunds.md §3 (RF30–RF35): a refund applies only to opposite-signed items of its own party, control
/// account and currency. A vendor refund applied to a vendor invoice (a credit, like the refund), to another vendor's
/// over-payment or to a customer's items; a customer refund applied to an invoice (a debit, like the refund) or to
/// another party's items: each refused with a typed error on the application, and nothing posted, no number drawn.
/// </summary>
public sealed class RefundDirectionTests
{
    [Fact]
    public void RF30_a_vendor_refund_cannot_be_applied_to_a_vendor_invoice()
    {
        // [SCENARIO] RF30: PI-1 is -1000.00, a credit on V like the refund itself.
        var result = WithRefundParties()
            .GivenExecuted(PurchaseInvoice("PI-1", 1000.00m))
            .When(VendorRefund(100.00m, applications: Apply("PI-1")))
            .ThenRefused(PaymentErrors.NotOpposite, "applications[0].documentNo");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
        Assert.Equal(-1000.00m, Item(result, "PI-1").Remaining);
        Assert.Null(result.Kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, "PR-1")));
    }

    [Fact]
    public void RF31_a_vendor_refund_cannot_be_applied_to_another_vendors_over_payment()
    {
        // [SCENARIO] RF31: PM-2 is W's over-payment (+50.00), not V's.
        var result = WithOverpaidPm1()
            .GivenExecuted(Pay(50.00m, vendorId: VendorW))
            .When(VendorRefund(50.00m, applications: Apply("PM-2")))
            .ThenRefused(PaymentErrors.PartyMismatch, "applications[0].documentNo");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received));
        Assert.Equal(50.00m, Item(result, "PM-2").Remaining);
    }

    [Theory]
    [InlineData("SI-1")]
    [InlineData("PR-1")]
    public void RF31_a_vendor_refund_cannot_be_applied_to_a_customers_items(string documentNo)
    {
        // [SCENARIO] RF31: SI-1 is C's invoice (+, a debit like V's over-payment); PR-1 C's over-payment.
        var result = WithOverpaidPm1()
            .GivenExecuted(V1Invoice(), ReceiveFor(500.00m, Apply("SI-1")))
            .When(VendorRefund(10.00m, applications: Apply(documentNo)))
            .ThenRefused(PaymentErrors.PartyMismatch, "applications[0].documentNo");

        Assert.Equal(1L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Received)); // only C's PR-1
        Assert.Empty(result.Executed.JournalEntries);
    }

    [Fact]
    public void RF32_a_customer_refund_cannot_be_applied_to_an_invoice()
    {
        // [SCENARIO] RF32: SI-1 is +434.00, a debit on C like the refund itself.
        var result = WithRefundParties()
            .GivenExecuted(V1Invoice())
            .When(CustomerRefund(100.00m, applications: Apply("SI-1")))
            .ThenRefused(PaymentErrors.NotOpposite, "applications[0].documentNo");

        Assert.Equal(0L, result.Kernel.LastSequence(Company, PaymentNumberSeries.Made));
        Assert.Equal(434.00m, Item(result, "SI-1").Remaining);
    }

    [Fact]
    public void RF32_a_customer_refund_cannot_be_applied_to_another_customers_over_payment() =>
        // [SCENARIO] RF32: PR-1 is D's payment (-20.00).
        WithRefundParties()
            .GivenExecuted(Receive(20.00m, customerId: CustomerD))
            .When(CustomerRefund(20.00m, applications: Apply("PR-1")))
            .ThenRefused(PaymentErrors.PartyMismatch, "applications[0].documentNo");

    [Fact]
    public void RF32_a_customer_refund_cannot_be_applied_to_a_vendors_over_payment() =>
        WithOverpaidPm1()
            .When(CustomerRefund(20.00m, applications: Apply("PM-1")))
            .ThenRefused(PaymentErrors.PartyMismatch, "applications[0].documentNo");

    [Fact]
    public void RF33_a_USD_refund_cannot_settle_a_EUR_over_payment() =>
        // [SCENARIO] RF33 (payments decision 5: settlements are in one currency).
        WithOverpaidPm1()
            .GivenExecuted(CreateUsd(), UsdRate(Nov1, 0.92m))
            .When(VendorRefund(200.00m, currency: Usd, applications: Apply("PM-1")))
            .ThenRefused(PaymentErrors.CurrencyMismatch, "applications[0].documentNo");

    [Fact]
    public void RF34_a_refund_cannot_take_more_than_the_over_payment_has_open()
    {
        // [SCENARIO] RF34
        var result = WithOverpaidPm1()
            .When(VendorRefund(300.00m, applications: Apply("PM-1", 300.00m)))
            .ThenRefused(PaymentErrors.AmountExceedsOpen, "applications[0].amount");

        Assert.Equal(200.00m, Item(result, "PM-1").Remaining);
    }

    [Fact]
    public void RF35_an_unapplied_vendor_refund_cannot_be_applied_to_a_vendor_invoice() =>
        // [SCENARIO] RF35: PR-1 (-50.00) and PI-2 (-80.00) are both credits on V.
        WithOverpaidPm1()
            .GivenExecuted(VendorRefund(50.00m), PurchaseInvoice("PI-2", 80.00m))
            .When(ApplyPaymentTo("PR-1", Nov21, Apply("PI-2")))
            .ThenRefused(PaymentErrors.NotOpposite, "applications[0].documentNo");

    [Fact]
    public void RF35_a_refund_is_not_a_credit_memo() =>
        WithOverpaidPm1()
            .GivenExecuted(VendorRefund(50.00m))
            .When(new ApplyCreditMemo(Id(), "PR-1", Nov21, [Apply("PM-1")]))
            .ThenRefused(PaymentErrors.WrongDocumentKind, "creditMemoNo");
}
