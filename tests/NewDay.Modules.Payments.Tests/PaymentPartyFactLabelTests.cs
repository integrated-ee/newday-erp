using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S23 (#636): the <c>party.name</c> fact on a payment's control line
/// (explain-palette-et E9) has the same label, <i>Party name</i>, as on an invoice's receivables line and as the
/// messages catalogue's text for the code - one label for one fact code.
/// </summary>
public sealed class PaymentPartyFactLabelTests
{
    private static async Task<ExplainedEntry> ExplainAsync(InMemoryKernel kernel, ExplainTarget target)
    {
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(target), Ct);
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    [Fact]
    public async Task The_party_name_on_PR_1s_control_line_has_the_same_label_as_on_SI_1s_receivables_line()
    {
        // [SCENARIO] S23: PR-1 434.00 from C applying SI-1 (E9); explain PR-1's control line and SI-1's party line.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var receive = ReceiveFor(434.00m, Apply("SI-1"));
        Run(kernel, receive);
        var posted = Assert.Single(kernel.Journal, e => e.CommandId == receive.CommandId);

        var payment = await ExplainAsync(kernel, new EntryTarget(posted.Sequence));
        var invoice = await ExplainAsync(kernel, new DocumentTarget("SI-1"));

        var onPayment = Assert.Single(Assert.Single(payment.Lines, l => l.Line.Account == Receivables).Facts, f => f.Code == PartySnapshotFacts.Name);
        var onInvoice = Assert.Single(Assert.Single(invoice.Lines, l => l.Line.Account == Receivables).Facts, f => f.Code == PartySnapshotFacts.Name);
        Assert.Equal(CustomerName, onPayment.Value);
        Assert.Equal("Party name", onPayment.Label);
        Assert.Equal(onInvoice.Label, onPayment.Label);
        Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), PartySnapshotFacts.Name), onPayment.Label);
    }

    [Fact]
    public async Task The_party_name_on_a_made_payments_control_line_has_the_catalogue_label()
    {
        // [SCENARIO] S23 for the payables side (E10): PM-1 to V applying PI-1.
        var kernel = NewKernel(NewVendor(), PurchaseInvoice("PI-1", 124.00m));
        var pay = Pay(124.00m, applications: [Apply("PI-1")]);
        Run(kernel, pay);
        var posted = Assert.Single(kernel.Journal, e => e.CommandId == pay.CommandId);

        var payment = await ExplainAsync(kernel, new EntryTarget(posted.Sequence));

        var name = Assert.Single(Assert.Single(payment.Lines, l => l.Line.Account == Payables).Facts, f => f.Code == PartySnapshotFacts.Name);
        Assert.Equal("Party name", name.Label);
        Assert.Equal(CodeTexts.Of(typeof(PartySnapshotFacts), PartySnapshotFacts.Name), name.Label);
    }
}
