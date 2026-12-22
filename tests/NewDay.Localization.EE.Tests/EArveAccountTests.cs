using System.Text;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec e-invoice-channel-seams decision 30, ES72 (accounts and the order of <c>PayToAccount</c> only) and ES74 (rule
/// E-ARVE-02 only), #339: a credit note carries the seller's accounts like an invoice, so <c>PayToAccount</c>, which the
/// schema requires, is always written, before <c>PayToName</c>; a model with no account at all is refused by
/// <see cref="EArveFormat.Validate"/> with E-ARVE-02 on <c>invoice.paymentAccounts</c>.
/// </summary>
public sealed class EArveAccountTests
{
    private const string Iban = "EE382200221020145685";

    private static readonly EArveFormat Format = EArveFormat.Instance;

    private static readonly EInvoiceSerializeContext Context = new("F1", new DateOnly(2026, 11, 5));

    private static readonly EInvoicePaymentAccount Lhv = new(Iban, "LHVBEE22", null);

    private static readonly EInvoicePaymentAccount Nordea = new("FI2112345600000785", null, null);

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static XElement Invoice(EInvoice model) =>
        XDocument.Parse(Encoding.UTF8.GetString(Format.Serialize(model, Context))).Root!.Element("Invoice")!;

    private static string Flat(IEnumerable<XElement> elements) => string.Join(string.Empty, elements.Select(e => e.ToString(SaveOptions.DisableFormatting)));

    [Fact]
    public void ES72_SC_1_carries_the_sellers_account_as_PayToAccount_right_before_PayToName()
    {
        // [SCENARIO] ES72 (accounts and order): SC-1's model has the seller's account, as SI-1's has; the file's PaymentInfo
        // has PayToAccount EE382200221020145685 between PaymentId and PayToName, as the schema's sequence requires.
        Assert.Equal(Json(Si1Model().PaymentAccounts), Json(Sc1Model().PaymentAccounts));
        Assert.Equal(Json(new[] { Lhv }), Json(Sc1Model().PaymentAccounts));

        var payment = Invoice(Sc1Model()).Element("PaymentInfo")!;

        var names = payment.Elements().Select(e => e.Name.LocalName).ToList();
        var at = names.IndexOf("PayToAccount");
        Assert.True(at > 0, $"SC-1's PaymentInfo has no PayToAccount: {string.Join(", ", names)}.");
        Assert.Equal(new[] { "PaymentId", "PayToAccount", "PayToName" }, names.Skip(at - 1).Take(3));
        Assert.Equal((Iban, "Demo OÜ"), (payment.Element("PayToAccount")!.Value, payment.Element("PayToName")!.Value));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void Decision_30_a_credit_note_writes_its_accounts_exactly_as_an_invoice_does(int accounts)
    {
        // [SCENARIO] Decision 30: "like an invoice". The same seller with the same accounts (one; or two, the second
        // without a BIC) gives the credit note the same PayToAccount and the same accounts in its SellerParty as the
        // invoice. Today a credit note has neither.
        EInvoicePaymentAccount[] paid = accounts == 1 ? [Lhv] : [Lhv, Nordea];
        var invoice = Invoice(Si1Model() with { PaymentAccounts = paid });
        var credit = Invoice(Sc1Model() with { PaymentAccounts = paid });

        var payTo = invoice.Element("PaymentInfo")!.Element("PayToAccount")?.Value;
        Assert.Contains(payTo, paid.Select(a => a.Iban));
        Assert.Equal(payTo, credit.Element("PaymentInfo")!.Element("PayToAccount")?.Value);
        var seller = invoice.Element("InvoiceParties")!.Element("SellerParty")!;
        Assert.NotEmpty(seller.Elements("AccountInfo"));
        Assert.Equal(Flat(seller.Elements("AccountInfo")), Flat(credit.Element("InvoiceParties")!.Element("SellerParty")!.Elements("AccountInfo")));
    }

    [Fact]
    public void Decision_30_a_credit_notes_account_comes_back_with_its_BIC()
    {
        // [SCENARIO] ES72 "parse" for the account: SC-1's file read back has the seller's account with its BIC, as SI-1's
        // does (N69: PayToAccount with the BIC of the seller's AccountInfo for that IBAN).
        foreach (var model in new[] { Si1Model(), Sc1Model() })
        {
            var parsed = Format.Parse(Format.Serialize(model, Context));

            Assert.Empty(parsed.Problems);
            Assert.Equal(Json(new[] { Lhv }), Json(parsed.Invoice!.PaymentAccounts));
        }
    }

    [Fact]
    public void ES74_E_ARVE_02_SI_1_and_SC_1_with_the_sellers_account_break_no_e_arve_rule()
    {
        // [SCENARIO] ES74 control: the models E-ARVE-02 is about are fine when they have an account.
        Assert.Empty(Format.Validate(Si1Model()));
        Assert.Empty(Format.Validate(Sc1Model()));
    }

    [Theory]
    [InlineData(EInvoiceKind.Invoice)]
    [InlineData(EInvoiceKind.CreditNote)]
    public void ES74_E_ARVE_02_a_model_without_any_payment_account_is_refused_on_its_field(EInvoiceKind kind)
    {
        // [SCENARIO] ES74, rule E-ARVE-02 (decision 30): no account at all → exactly that rule, e-invoice.business-rule on
        // invoice.paymentAccounts; the schema requires PayToAccount, so such a file would not be valid.
        var model = (kind == EInvoiceKind.Invoice ? Si1Model() : Sc1Model()) with { PaymentAccounts = [] };

        var error = Assert.Single(Format.Validate(model));

        Assert.Equal((EInvoiceErrors.BusinessRule, "E-ARVE-02", "invoice.paymentAccounts"), (error.Code, error.Rule, error.Field));
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void ES74_E_ARVE_02_is_reported_with_the_other_broken_e_arve_rule_not_instead_of_it()
    {
        // [SCENARIO] ES74 / "every broken rule is reported, not only the first": no seller registration number (E-ARVE-01,
        // N71) and no account (E-ARVE-02) give both, each on its field.
        var model = Sc1Model() with { Seller = Sc1Model().Seller with { RegistrationNumber = null }, PaymentAccounts = [] };

        var errors = Format.Validate(model);

        Assert.Equal(
            new[] { ("E-ARVE-01", "invoice.seller.registrationNumber"), ("E-ARVE-02", "invoice.paymentAccounts") },
            errors.Select(e => (e.Rule ?? string.Empty, e.Field ?? string.Empty)).OrderBy(e => e.Item1, StringComparer.Ordinal));
        Assert.All(errors, e => Assert.Equal(EInvoiceErrors.BusinessRule, e.Code));
    }

    [Theory]
    [InlineData(EInvoiceKind.Invoice)]
    [InlineData(EInvoiceKind.CreditNote)]
    public void ES74_E_ARVE_02_suggests_naming_the_bank_account_in_the_company_details(EInvoiceKind kind)
    {
        // [SCENARIO] ES74, rule E-ARVE-02 (review of #842): the refusal offers the command that fixes it. The account comes
        // from the company details a document is posted with, so the way out is company.set-details naming the bank account.
        var model = (kind == EInvoiceKind.Invoice ? Si1Model() : Sc1Model()) with { PaymentAccounts = [] };

        var error = Assert.Single(Format.Validate(model));

        Assert.Equal("company.set-details", error.Suggestion?.Command);
        Assert.False(string.IsNullOrWhiteSpace(error.Suggestion?.Reason));
    }
}
