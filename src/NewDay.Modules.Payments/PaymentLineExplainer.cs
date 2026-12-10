using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments;

/// <summary>
/// Explains the lines of the entries the payments module posts besides exchange differences (spec
/// <c>docs/specs/explain-palette-et.md</c> E9–E12, #241): both lines of a payment's entry name the payment, its
/// direction and amount, the control line also the party and the items the command applied it to, and in another
/// currency every line the currency and rate; every line of a payment's reversal names the reversed payment, and every
/// line of an unapplied settlement's reversing exchange entry the settlement. Pure: reads the posting command's events.
/// </summary>
internal sealed class PaymentLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var company = context.Audit.Company;
        var entry = context.Entry.Entry;
        foreach (var recorded in context.Events)
        {
            switch (recorded.Event)
            {
                case PaymentRecorded p when p.No == entry.DocumentNo && IsPaymentEntry(entry, p):
                    return PaymentFacts(context, p);
                case PaymentReversed r when r.No == entry.DocumentNo:
                    // The command posts one entry: the payment's, reversed.
                    return [Reversal(r.No, PaymentStreams.Payment(company, r.No))];
                case SettlementUnapplied u:
                    // The command posts the settlement's entries (exchange difference, write-off), reversed.
                    return [Reversal(u.SettlementId.ToString("D"), PaymentStreams.Settlement(company, u.SettlementId))];
            }
        }

        return [];
    }

    private static List<ExplainFact> PaymentFacts(LineExplainContext context, PaymentRecorded payment)
    {
        var company = context.Audit.Company;
        var stream = PaymentStreams.Payment(company, payment.No);
        var line = context.Line;
        var decimals = line.SourceAmount?.Currency.Decimals ?? line.Amount.Currency.Decimals;
        var facts = new List<ExplainFact>
        {
            Fact(PaymentLineFacts.No, payment.No, stream),
            Fact(PaymentLineFacts.Direction, payment.Direction == PaymentDirection.Received ? "received" : "made", stream),
            Fact(PaymentLineFacts.Amount, PostingLineFacts.Amount(payment.Amount, decimals), stream),
        };
        if (line.Account == payment.ControlAccount && line.Party == payment.Party)
        {
            facts.Add(new ExplainFact(PartySnapshotFacts.Name, CodeTexts.Of(typeof(PartySnapshotFacts), PartySnapshotFacts.Name), payment.PartyName, stream));
            var applied = context.Events
                .Select(e => e.Event)
                .OfType<SettlementApplied>()
                .Where(s => s.DocumentNo == payment.No)
                .SelectMany(s => s.Lines)
                .Select(l => l.DocumentNo)
                .Where(no => no != payment.No) // a settlement lists the payment's own item too
                .Distinct(StringComparer.Ordinal);
            facts.AddRange(applied.Select(no => Fact(PaymentLineFacts.AppliedTo, no, PaymentStreams.OpenItem(company, no))));
        }

        facts.AddRange(PostingLineFacts.CurrencyOf(company, payment.Currency, payment.ExchangeRate, line.Amount.Currency.Code, stream));
        return facts;
    }

    /// <summary>The payment's own entry: the bank and the control line, not a settlement's exchange entry with the same document number.</summary>
    private static bool IsPaymentEntry(JournalEntry entry, PaymentRecorded payment) =>
        entry.Lines.Count == 2
        && entry.Lines.Any(l => l.Account == payment.BankAccount && l.Party is null)
        && entry.Lines.Any(l => l.Account == payment.ControlAccount && l.Party == payment.Party);

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(PaymentLineFacts), code), value, source);

    private static ExplainFact Reversal(string value, StreamId source) => PostingLineFacts.Fact(PostingLineFacts.ReversalOf, value, source);
}
