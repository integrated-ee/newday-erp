using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E9–E13 (#241): the lines of a payment's entry, of a payment's
/// reversal and of an unapplied settlement's exchange entry explain themselves, with a source on every fact.
/// </summary>
public sealed class PaymentLineExplainTests
{
    private static async Task<ExplainedEntry> ExplainEntryOfAsync(InMemoryKernel kernel, Guid commandId, Func<PostedEntry, bool>? which = null)
    {
        var posted = Assert.Single(kernel.Journal, e => e.CommandId == commandId && (which?.Invoke(e) ?? true));
        var explanation = await kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(posted.Sequence)), Ct);
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    private static ExplainedLine On(ExplainedEntry entry, string account) => Assert.Single(entry.Lines, l => l.Line.Account == account);

    private static (string Code, string Value, StreamId? Source)[] Facts(ExplainedLine line, params string[] prefixes) =>
        [.. line.Facts.Where(f => prefixes.Any(p => f.Code.StartsWith(p, StringComparison.Ordinal))).Select(f => (f.Code, f.Value, f.Source))];

    [Fact]
    public async Task E9_both_lines_of_a_received_payment_name_the_payment_and_the_control_line_its_party_and_the_item_it_settled()
    {
        // [SCENARIO] E9: PR-1 434.00 from C applying SI-1.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var receive = ReceiveFor(434.00m, Apply("SI-1"));
        Run(kernel, receive);
        var pr1 = PaymentStreams.Payment(Company, "PR-1");

        var entry = await ExplainEntryOfAsync(kernel, receive.CommandId);

        var payment = new (string, string, StreamId?)[]
        {
            (PaymentLineFacts.No, "PR-1", pr1),
            (PaymentLineFacts.Direction, "received", pr1),
            (PaymentLineFacts.Amount, "434.00", pr1),
        };
        Assert.Equal(payment, Facts(On(entry, Bank), "payment.no", "payment.direction", "payment.amount"));
        var control = On(entry, Receivables);
        Assert.Equal(payment, Facts(control, "payment.no", "payment.direction", "payment.amount"));
        Assert.Equal(new (string, string, StreamId?)[] { (PartySnapshotFacts.Name, CustomerName, pr1) }, Facts(control, "party."));
        Assert.Equal(new (string, string, StreamId?)[] { (PaymentLineFacts.AppliedTo, "SI-1", PaymentStreams.OpenItem(Company, "SI-1")) }, Facts(control, PaymentLineFacts.AppliedTo));
        Assert.Empty(Facts(On(entry, Bank), PaymentLineFacts.AppliedTo, "party."));
    }

    [Fact]
    public async Task E9_an_unapplied_payment_cites_no_item_and_a_payment_applying_two_items_cites_both_in_order()
    {
        var kernel = NewKernel(NewCustomer(), V1Invoice(), V1Invoice());
        var unapplied = Receive(100.00m);
        var applied = ReceiveFor(868.00m, Apply("SI-2"), Apply("SI-1"));
        Run(kernel, unapplied);
        Run(kernel, applied);

        var first = await ExplainEntryOfAsync(kernel, unapplied.CommandId);
        var second = await ExplainEntryOfAsync(kernel, applied.CommandId, e => e.Entry.Lines.Any(l => l.Account == Bank));

        Assert.Empty(Facts(On(first, Receivables), PaymentLineFacts.AppliedTo));
        Assert.Equal(new[] { "SI-2", "SI-1" }, Facts(On(second, Receivables), PaymentLineFacts.AppliedTo).Select(f => f.Value).ToArray());
    }

    [Fact]
    public async Task E10_a_payment_made_to_a_vendor_reads_made_on_the_payables_line()
    {
        // [SCENARIO] E10
        var kernel = NewKernel(NewVendor(), PurchaseInvoice("PI-1", 124.00m));
        var pay = Pay(124.00m, applications: [Apply("PI-1")]);
        Run(kernel, pay);
        var pm1 = PaymentStreams.Payment(Company, "PM-1");

        var entry = await ExplainEntryOfAsync(kernel, pay.CommandId);

        var control = On(entry, Payables);
        Assert.Contains((PaymentLineFacts.Direction, "made", (StreamId?)pm1), Facts(control, "payment."));
        Assert.Contains((PaymentLineFacts.No, "PM-1", (StreamId?)pm1), Facts(On(entry, Bank), "payment."));
        Assert.Equal(new (string, string, StreamId?)[] { (PartySnapshotFacts.Name, VendorName, pm1) }, Facts(control, "party."));
        Assert.Equal(new[] { "PI-1" }, Facts(control, PaymentLineFacts.AppliedTo).Select(f => f.Value).ToArray());
    }

    [Fact]
    public async Task E11_every_line_of_a_payments_reversal_cites_the_reversed_payment()
    {
        // [SCENARIO] E11
        var kernel = NewKernel(NewCustomer());
        Run(kernel, Receive(100.00m));
        var reverse = new ReversePayment(Id(), "PR-1", Nov12);
        Run(kernel, reverse);

        var entry = await ExplainEntryOfAsync(kernel, reverse.CommandId);

        Assert.All(entry.Lines, line => Assert.Contains(
            (PostingLineFacts.ReversalOf, "PR-1", (StreamId?)PaymentStreams.Payment(Company, "PR-1")),
            Facts(line, "reversal.")));
    }

    [Fact]
    public async Task E12_every_line_of_an_unapplied_settlements_exchange_entry_cites_the_settlement()
    {
        // [SCENARIO] E12: SI-1 124.00 USD at 0.92, paid 20 Nov at 0.95 (gain 3.72), then unapplied on 21 Nov.
        var kernel = NewKernel(NewCustomer(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), Invoice124(currency: Usd));
        var record = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);
        Run(kernel, record);
        var unapply = Unapply(record.CommandId, Nov21);
        Run(kernel, unapply);

        var entry = await ExplainEntryOfAsync(kernel, unapply.CommandId);

        Assert.All(entry.Lines, line => Assert.Contains(
            (PostingLineFacts.ReversalOf, record.CommandId.ToString("D"), (StreamId?)PaymentStreams.Settlement(Company, record.CommandId)),
            Facts(line, "reversal.")));
    }

    [Fact]
    public async Task E6_E13_a_USD_payment_cites_currency_and_rate_and_the_realised_difference_names_its_settlement()
    {
        // [SCENARIO] E6 for payments and E13: settlement.realized gets the settlement as its source.
        var kernel = NewKernel(NewCustomer(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), Invoice124(currency: Usd));
        var record = Receive(124.00m, postingDate: Nov20, currency: Usd, applications: [Apply("SI-1")]);
        Run(kernel, record);

        var payment = await ExplainEntryOfAsync(kernel, record.CommandId, e => e.Entry.Lines.Any(l => l.Account == Bank));
        var exchange = await ExplainEntryOfAsync(kernel, record.CommandId, e => e.Entry.Lines.Any(l => l.Account == Gains));

        Assert.All(payment.Lines, line =>
        {
            Assert.Contains((PostingLineFacts.Currency, Usd, (StreamId?)PaymentStreams.Payment(Company, "PR-1")), Facts(line, "document."));
            Assert.Contains((PostingLineFacts.ExchangeRate, "0.95", (StreamId?)FinanceStreams.Currency(Company, Usd)), Facts(line, "document."));
        });
        var gain = On(exchange, Gains);
        Assert.Equal(PaymentStreams.Settlement(Company, record.CommandId), Assert.Single(gain.Facts, f => f.Code == SettlementFacts.Realized).Source);
        Assert.All(exchange.Lines.Concat(payment.Lines), line =>
        {
            Assert.NotEmpty(line.Facts);
            Assert.All(line.Facts, f => Assert.True(f.Source is not null, $"line {line.Index} ({line.Line.Account}): fact {f.Code} has no source."));
        });
    }
}
