using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;
using static NewDay.Modules.Purchasing.Tests.StandaloneCreditMemoData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> decision 2, BA22 (#503): the shared party snapshot gains a second
/// address line, a region and a printed line for customers. A vendor has none of them and no document of ours prints its
/// address, so the snapshot of a purchase document is as before. The bank entry's is in NewDay.Modules.Banking.Tests.
/// </summary>
public sealed class VendorAddressSnapshotTests
{
    [Fact]
    public void BA22_purchase_documents_name_the_vendor_as_before_without_a_printed_line()
    {
        // [SCENARIO] BA22: a vendor with a postal code and a city that its address does not hold, so a customer with the
        // same data would get a printed line. The credit memo of the invoice carries the invoice's snapshot.
        var kernel = NewKernel(null, NewVendor() with { Address = "Pärnu mnt 10", PostalCode = "10145", City = "Tallinn" });
        var expected = new PartySnapshot(VendorVName, VendorVReg, VendorVVat, "Pärnu mnt 10", 1, "10145", "Tallinn", null, null, Street2: null, Region: null, PrintedAddress: null);

        var invoice = Posted<PurchaseInvoicePosted>(Run(kernel, TestContexts.Default, P21Invoice()));
        var creditMemo = Posted<PurchaseCreditMemoPosted>(Run(kernel, TestContexts.Default, CreditMemo("PI-1", Nov20, "KR-1")));
        var standalone = Posted<PurchaseCreditMemoPosted>(Run(kernel, TestContexts.Default, Scm1()));

        Assert.Equal((null, expected), (standalone.InvoiceNo, standalone.Vendor));
        Assert.Equal(expected, invoice.Vendor);
        Assert.Equal(expected, creditMemo.Vendor);
    }

    private static TEvent Posted<TEvent>(ExecutionResult result)
        where TEvent : Event =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<TEvent>());
}
