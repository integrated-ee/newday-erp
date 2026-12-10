using NewDay.Kernel;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/parties.md</c> P38 and P42 (decision 5): blocking a customer or vendor stops new invoices
/// only. A payment received from a blocked customer, a payment made to a blocked vendor, and applying a payment to their
/// open invoices all post; the blocked customer still gets no new invoice.
/// </summary>
public sealed class BlockedPartyPaymentTests
{
    [Fact]
    public void P38_a_payment_from_a_blocked_customer_is_recorded_and_settles_its_invoice()
    {
        var result = WithSi1()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Blocked: true))
            .When(ReceiveFor(434.00m, Apply("SI-1")))
            .ThenNumbers("PR-1")
            .ThenLedgerBalances();

        Assert.Equal(0m, Item(result, "SI-1").Remaining);
        Assert.True(result.Kernel.State<CustomerState>(SalesStreams.Customer(Company, CustomerC))!.Blocked);
    }

    [Fact]
    public void P38_the_blocked_customer_still_gets_no_new_invoice_beside_its_payments() =>
        WithSi1()
            .GivenExecuted(new UpdateCustomer(Id(), CustomerC, Blocked: true), Receive(100.00m))
            .When(V1Invoice())
            .ThenRefused(SalesErrors.CustomerBlocked, "customerId");

    [Fact]
    public void P42_a_payment_to_a_blocked_vendor_is_recorded_and_settles_its_invoice()
    {
        var result = WithParties()
            .GivenExecuted(PurchaseInvoice("PI-1", 124.00m), new UpdateVendor(Id(), VendorV, Blocked: true))
            .When(Pay(124.00m, applications: Apply("PI-1")))
            .ThenNumbers("PM-1")
            .ThenLedgerBalances();

        Assert.Equal(0m, Item(result, "PI-1").Remaining);
    }

    [Fact]
    public void P42_a_payment_recorded_earlier_is_applied_to_a_blocked_vendors_invoice()
    {
        var result = WithParties()
            .GivenExecuted(PurchaseInvoice("PI-1", 124.00m), Pay(124.00m), new UpdateVendor(Id(), VendorV, Blocked: true))
            .When(ApplyPaymentTo("PM-1", Nov11, Apply("PI-1")))
            .ThenLedgerBalances();

        Assert.Equal(0m, Item(result, "PI-1").Remaining);
    }
}
