using System.Text;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EU.Tests.PeppolFixtures;

namespace NewDay.Localization.EU.Tests;

/// <summary>Review findings on #162 (implementer's tests): out-of-range numbers and text XML cannot carry.</summary>
public sealed class PeppolPoisonTests
{
    [Theory]
    [InlineData("79228162514264337593543950335")]
    [InlineData("1000000000000000.01")]
    [InlineData("421.600000000001")]
    public void An_amount_no_invoice_has_is_a_field_problem(string amount)
    {
        var xml = Invoice.Replace("<cbc:PayableAmount currencyID=\"EUR\">421.60</cbc:PayableAmount>", $"<cbc:PayableAmount currencyID=\"EUR\">{amount}</cbc:PayableAmount>", StringComparison.Ordinal);

        var result = PeppolBisBillingFormat.Instance.Parse(Encoding.UTF8.GetBytes(xml));

        Assert.Null(result.Invoice);
        var problem = Assert.Single(result.Problems);
        Assert.Equal((EInvoiceErrors.FieldInvalid, "invoice.totals.payable", "BT-115"), (problem.Code, problem.Field, problem.Rule));
    }

    [Fact]
    public void Text_xml_cannot_carry_is_refused_by_validate()
    {
        var model = InvoiceModel() with { Lines = [InvoiceModel().Lines[0] with { ItemName = "Paper\u000B" }, InvoiceModel().Lines[1]] };

        var error = Assert.Single(PeppolBisBillingFormat.Instance.Validate(model));

        Assert.Equal((EInvoiceErrors.BusinessRule, PeppolBisBillingFormat.XmlTextRule, "invoice.lines[0].itemName"), (error.Code, error.Rule, error.Field));
    }
}
