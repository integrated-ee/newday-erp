using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EU.Tests.PeppolFixtures;

namespace NewDay.Localization.EU.Tests;

/// <summary>Spec e-invoice-channel-seams, decisions 27 and 28 (ES65): Peppol has no place for a channel's id or a test mark.</summary>
public sealed class PeppolDocumentIdTests
{
    [Theory]
    [InlineData(false, true)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(true, false)]
    public void ES65_a_document_id_and_a_test_mark_leave_the_bytes_as_they_are(bool credit, bool test)
    {
        // [SCENARIO] ES65: cbc:ID is the invoice number the buyer pays by, so an id there would be wrong.
        var model = credit ? CreditNoteModel() : InvoiceModel();
        var context = new EInvoiceSerializeContext("F1", new DateOnly(2026, 11, 5));

        var bytes = PeppolBisBillingFormat.Instance.Serialize(model, context with { DocumentId = "X-1", Test = test });

        Assert.Equal(PeppolBisBillingFormat.Instance.Serialize(model, context), bytes);
    }
}
