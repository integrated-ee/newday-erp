using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>Review findings on #162 (implementer's tests): out-of-range numbers, text XML cannot carry, mailboxes per tenant.</summary>
public sealed class EstonianPoisonTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void An_amount_no_invoice_has_is_a_field_problem()
    {
        var xml = D1.Replace("<TotalToPay>421.60</TotalToPay>", "<TotalToPay>79228162514264337593543950335</TotalToPay>", StringComparison.Ordinal);

        var result = EArveFormat.Instance.Parse(Encoding.UTF8.GetBytes(xml));

        Assert.Null(result.Invoice);
        Assert.Equal("invoice.totals.payable", Assert.Single(result.Problems, p => p.Code == EInvoiceErrors.FieldInvalid).Field);
    }

    [Fact]
    public void Text_xml_cannot_carry_is_refused_by_validate()
    {
        var model = Si1Model() with { Buyer = Si1Model().Buyer with { Name = "Acme\u0001OÜ" } };

        var error = Assert.Single(EArveFormat.Instance.Validate(model));

        Assert.Equal((EArveFormat.XmlTextRule, "invoice.buyer.name"), (error.Rule, error.Field));
    }

    [Fact]
    public async Task The_local_operators_mailboxes_are_per_tenant()
    {
        // Decision (review of #162): the fake keys mailboxes by tenant and registry code.
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");
        var tenantA = TestContexts.Default.Tenant;
        var tenantB = new TenantId(new Guid("00000000-0000-0000-0000-0000000000b2"));
        var sender = new EInvoiceChannelAccount(tenantA, TestContexts.Default.Company, "12345678", null);
        var message = new EInvoiceOutboundMessage(
            sender, Guid.NewGuid(), "F1", "SI-1", EInvoiceKind.Invoice, EArveFormat.FormatCode, Encoding.UTF8.GetBytes("<E_Invoice/>"), "SI-1.xml", new byte[] { 1 }, "SI-1.pdf", Si1Model().Buyer);
        await op.SendAsync(message, Ct);

        var company = new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2"));
        Assert.Single(await op.FetchAsync(new EInvoiceChannelAccount(tenantA, company, "10000001", null), Ct));
        Assert.Empty(await op.FetchAsync(new EInvoiceChannelAccount(tenantB, company, "10000001", null), Ct));
    }
}
