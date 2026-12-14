using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments;

/// <summary>
/// Explains the lines of the entries the payments module posts besides exchange differences (spec
/// <c>docs/specs/explain-palette-et.md</c> E9–E12, #241): both lines of a payment's entry name the payment, its
/// direction and amount, the control line also the party and the items the command applied it to, and in another
/// currency every line the currency and rate; every line of a payment's reversal names the reversed payment, and every
/// line of an unapplied settlement's reversed entry the settlement. Pure: reads the posting command's events.
/// <para>
/// Which entry it is comes from the entry's kind (docs/specs/slice-2/payments.md §6 decision 4, ADR 0044): a
/// <see cref="PaymentEntryKinds.Payment"/> entry gets the facts of the <see cref="PaymentRecorded"/> or
/// <see cref="PaymentReversed"/> with its document number, an exchange difference or write-off entry <c>reversal.of</c> the
/// settlement of the command's <see cref="SettlementUnapplied"/>, and an entry of any other kind nothing, whatever its
/// lines. An entry without a kind (committed before kinds, or another module's) keeps the rules of decision 5.
/// </para>
/// </summary>
internal sealed class PaymentLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entry = context.Entry.Entry;
        return entry.Kind switch
        {
            null => Unmarked(context),
            PaymentEntryKinds.Payment => Payment(context),
            PaymentEntryKinds.ExchangeDifference or PaymentEntryKinds.WriteOff => SettlementReversal(context),
            _ => [],
        };
    }

    /// <summary>A <see cref="PaymentEntryKinds.Payment"/> entry: the recorded or reversed payment with the entry's number.</summary>
    private static List<ExplainFact> Payment(LineExplainContext context)
    {
        var entry = context.Entry.Entry;
        foreach (var recorded in context.Events)
        {
            switch (recorded.Event)
            {
                case PaymentRecorded p when p.No == entry.DocumentNo:
                    return PaymentFacts(context, p);
                case PaymentReversed r when r.No == entry.DocumentNo:
                    return [Reversal(r.No, PaymentStreams.Payment(context.Audit.Company, r.No))];
            }
        }

        return [];
    }

    /// <summary>
    /// An exchange difference or write-off entry: when its command unapplied a settlement, the entry is that settlement's,
    /// reversed. <see cref="SettlementUnapplied"/> carries no document number, so the settlement is the one whose
    /// <see cref="OpenItemUnsettled"/> events in the command include the entry's document (a settlement lists its own
    /// document among its items, and a reversal keeps the number). A command unapplies at most one settlement; should
    /// more than one match, the entry gets nothing rather than the wrong settlement. An applied settlement's entry is
    /// <see cref="SettlementLineExplainer"/>'s.
    /// </summary>
    private static List<ExplainFact> SettlementReversal(LineExplainContext context)
    {
        var entry = context.Entry.Entry;
        var unsettled = context.Events.Select(e => e.Event).OfType<OpenItemUnsettled>().ToArray();
        var matching = context.Events
            .Select(e => e.Event)
            .OfType<SettlementUnapplied>()
            .Where(u => unsettled.Any(i => i.SettlementId == u.SettlementId && string.Equals(i.DocumentNo, entry.DocumentNo, StringComparison.Ordinal)))
            .Take(2)
            .ToArray();
        return matching.Length == 1 ? [SettlementReversalFact(context.Audit.Company, matching[0])] : [];
    }

    /// <summary>
    /// An entry without a kind (decision 5): a payment's entry by its shape (<see cref="IsPaymentEntry"/>), a payment's
    /// reversal by its document number (only <c>payment.reverse</c> emits <see cref="PaymentReversed"/>, and it posts
    /// nothing else), every line of <c>settlement.unapply</c> (it posts only the settlement's reversed entries), and in any
    /// other command with <see cref="SettlementUnapplied"/> (a credit memo reversal) only an entry of the reversed exchange
    /// shape (<see cref="IsReversedExchangeEntry"/>).
    /// </summary>
    private static List<ExplainFact> Unmarked(LineExplainContext context)
    {
        var company = context.Audit.Company;
        var entry = context.Entry.Entry;
        foreach (var recorded in context.Events)
        {
            switch (recorded.Event)
            {
                case PaymentRecorded p when p.No == entry.DocumentNo && IsPaymentEntry(entry, p):
                    return PaymentFacts(context, p);
                case PaymentReversed r when r.No == entry.DocumentNo:
                    return [Reversal(r.No, PaymentStreams.Payment(company, r.No))];
                case SettlementUnapplied u when string.Equals(context.Audit.CommandName, PaymentRules.Name<UnapplySettlement>(), StringComparison.Ordinal)
                                                || IsReversedExchangeEntry(entry, u, context.Events):
                    return [SettlementReversalFact(company, u)];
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

    /// <summary>
    /// The reversed exchange shape the events of a command that unapplied <paramref name="unapplied"/> give (decision 5):
    /// two lines, the first with a party and the second without; the first line's amount is the sum of the base amounts
    /// of that settlement's <see cref="OpenItemUnsettled"/> events in the command, and the second line's minus that sum. A
    /// sum of 0 realised no difference, so there is no exchange entry to have reversed. The rule assumes the settlement
    /// has no write-offs (a written-off part would be in the sum but not in the exchange entry); that holds for its only
    /// caller, the on-posting settlement of a credit memo undone by the memo's reversal.
    /// </summary>
    private static bool IsReversedExchangeEntry(JournalEntry entry, SettlementUnapplied unapplied, IReadOnlyList<RecordedEvent> events)
    {
        if (entry.Lines.Count != 2 || entry.Lines[0].Party is null || entry.Lines[1].Party is not null)
        {
            return false;
        }

        var sum = events
            .Select(e => e.Event)
            .OfType<OpenItemUnsettled>()
            .Where(u => u.SettlementId == unapplied.SettlementId)
            .Sum(u => u.AmountAccounting);
        return sum != 0m && entry.Lines[0].Amount.Amount == sum && entry.Lines[1].Amount.Amount == -sum;
    }

    private static ExplainFact SettlementReversalFact(CompanyId company, SettlementUnapplied unapplied) =>
        Reversal(unapplied.SettlementId.ToString("D"), PaymentStreams.Settlement(company, unapplied.SettlementId));

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(PaymentLineFacts), code), value, source);

    private static ExplainFact Reversal(string value, StreamId source) => PostingLineFacts.Fact(PostingLineFacts.ReversalOf, value, source);
}
