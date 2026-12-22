using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Banking.Tests.BankTestData;
using static NewDay.Modules.Banking.Tests.BankWebTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> decision 2, BA22 (#503): a bank entry posted to a vendor keeps the
/// vendor's snapshot as before; the second address line, the region and the printed line are customers' only. The purchase
/// documents are in NewDay.Modules.Purchasing.Tests.
/// </summary>
public sealed class VendorAddressSnapshotTests
{
    [Fact]
    public void BA22_a_bank_entry_names_its_vendor_as_before_without_a_printed_line()
    {
        // [SCENARIO] BA22, and its reversal, which carries the posting's snapshot.
        var kernel = WithS9();
        var before = Vendor(kernel);
        Ok(kernel, P, new UpdateVendor(Id(), VendorV, Address: Optional.Of("Pärnu mnt 10"), PostalCode: Optional.Of("10145"), City: Optional.Of("Tallinn")));
        var expected = new PartySnapshot(before.Name, before.RegistrationNumber, before.VatNumber, "Pärnu mnt 10", before.Version + 1, "10145", "Tallinn", null, null, Street2: null, Region: null, PrintedAddress: null);

        var posted = One<BankEntryPostedToAccount>(Ok(kernel, P, new PostBankEntryToAccount(Id(), EM5, [To(OperatingExpenses, tax: ReverseCharge)], VendorId: VendorV)));
        var reversed = One<BankEntryPostingReversed>(Ok(kernel, P, Reverse(EM5, Nov30)));

        Assert.Equal(expected, posted.Vendor);
        Assert.Equal(expected, reversed.Vendor);
    }
}
