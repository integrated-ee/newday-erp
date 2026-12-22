using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>Spec <c>docs/specs/invoice-logo-and-address.md</c> decision B13 (#503): the e-invoice model has no logo.</summary>
public sealed class CompanyLogoEInvoiceTests
{
    [Fact]
    public void CL33_the_e_invoice_is_the_same_with_and_without_a_logo()
    {
        // [SCENARIO] CL33. The invoice itself is issued with the logo, so the comparison means something.
        var logo = new SetCompanyLogo(Id(), new string('a', 64), 1_000, "image/png", 400, 120);
        var customer = NewCustomerB() with { Address = "Näite tee 1", PostalCode = "10111", City = "Tallinn" };
        var post = new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 100.00m)]);

        var with = WithCompany().GivenExecuted(SetUp(), customer, logo, post).When(Send());
        var without = WithCompany().GivenExecuted(SetUp(), customer, post).When(Send());

        Assert.Contains(with.Kernel.Log, e => e.Event is DocumentIssued { Logo: not null });
        Assert.Equal(Json(OneEvent<EInvoiceSendRequested>(without.Executed).Invoice), Json(OneEvent<EInvoiceSendRequested>(with.Executed).Invoice));
    }
}
