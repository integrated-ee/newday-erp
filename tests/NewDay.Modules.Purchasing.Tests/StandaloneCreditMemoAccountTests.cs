using NewDay.Kernel;
using NewDay.Localization.EE;
using static NewDay.Modules.Purchasing.Tests.PurchaseTestData;
using static NewDay.Modules.Purchasing.Tests.StandaloneCreditMemoData;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// #468, its third item: "check which error the standalone credit memo handler gives for a missing account". The line
/// type is the purchase invoice's (orders O1, OR201): <c>account</c> is optional in the contract and required on an
/// unmatched line with <c>purchase-invoice.account-required</c> on <c>lines[i].account</c> (docs/specs/orders.md,
/// "Purchase invoices matched to receipts"; OR54). A standalone credit memo has no matched lines (a receipt reference
/// is refused with <c>purchase.receipt-matching-unavailable</c>), so each line without an account is refused there,
/// with the same code, on the same cell the web marks. These pin today's answer; they pass before the fix.
/// </summary>
public sealed class StandaloneCreditMemoAccountTests
{
    private static PurchaseLine WithoutAccount(string description = "Paper") =>
        new(description, 1m, 10.00m, null, EstonianTaxCategories.Standard);

    [Fact]
    public void Issue468_a_standalone_credit_memo_line_without_an_account_is_refused_on_that_cell()
    {
        WithVendor()
            .When(Scm1() with { Lines = [WithoutAccount()] })
            .ThenRefused(PurchaseErrors.InvoiceAccountRequired, "lines[0].account");
    }

    [Fact]
    public void Issue468_the_refusal_names_the_line_that_has_no_account()
    {
        var result = WithVendor().When(Scm1() with { Lines = [Line(2m, 100.00m, "Paper"), WithoutAccount("Courier")] });

        result.ThenRefused(PurchaseErrors.InvoiceAccountRequired, "lines[1].account");
        var error = Assert.Single(result.Executed.Errors, e => e.Code == PurchaseErrors.InvoiceAccountRequired);
        Assert.Equal("account-required", error.Rule);
    }

    [Fact]
    public void Issue468_the_purchase_invoice_refuses_an_unmatched_line_without_an_account_the_same_way()
    {
        WithVendor()
            .When(Invoice(WithoutAccount()))
            .ThenRefused(PurchaseErrors.InvoiceAccountRequired, "lines[0].account");
    }
}
