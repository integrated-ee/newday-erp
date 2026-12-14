using NewDay.Kernel;

namespace NewDay.Modules.Payments;

/// <summary>
/// Explains the lines of a settlement's entries. A realised exchange difference entry (spec Y71): which settlement made
/// it, each item's part in the item currency and the base currency, and the difference. A write-off entry (spec
/// fx-payments-write-off WO12): the settlement, the written-off part of the item the line belongs to, the base amount
/// written off and the reason when one was given. Pure: reads the settlement among the events of the command that
/// posted the entry. Lines of other entries get nothing.
/// <para>
/// Which entry it is comes from the entry's kind (docs/specs/slice-2/payments.md §6 decision 4, ADR 0044): an entry of
/// kind <see cref="PaymentEntryKinds.ExchangeDifference"/> or <see cref="PaymentEntryKinds.WriteOff"/> gets the facts of
/// the <see cref="SettlementApplied"/> with its document number (a command applies at most one settlement), without
/// checking its lines; an entry of any other kind gets nothing. An entry without a kind (committed before kinds, or
/// another module's) is found by its shape (decision 5).
/// </para>
/// </summary>
internal sealed class SettlementLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var entry = context.Entry.Entry;
        return entry.Kind switch
        {
            null => Unmarked(context),
            PaymentEntryKinds.ExchangeDifference => Applied(context) is { } exchange ? ExchangeFacts(context, exchange) : [],
            PaymentEntryKinds.WriteOff => Applied(context) is { } settlement ? MarkedWriteOff(context, settlement) : [],
            _ => [],
        };
    }

    /// <summary>
    /// The settlement the command applied with the entry's document number, or null. A command applies at most one
    /// settlement; should two share the number, the entry cannot be told apart and gets nothing rather than the wrong
    /// settlement's facts.
    /// </summary>
    private static SettlementApplied? Applied(LineExplainContext context)
    {
        var matching = context.Events
            .Select(e => e.Event)
            .OfType<SettlementApplied>()
            .Where(s => string.Equals(s.DocumentNo, context.Entry.Entry.DocumentNo, StringComparison.Ordinal))
            .Take(2)
            .ToArray();
        return matching.Length == 1 ? matching[0] : null;
    }

    /// <summary>
    /// A write-off entry's line: the write-off it belongs to by the layout of <see cref="WriteOffs.Entry"/> (for each
    /// write-off its control line, then its write-off account line unless its base amount is 0). Every line gets the
    /// facts, the control line included; a line past the layout gets none.
    /// </summary>
    private static List<ExplainFact> MarkedWriteOff(LineExplainContext context, SettlementApplied settlement)
    {
        var owners = (settlement.WriteOffs ?? []).SelectMany(w => w.AmountAccounting == 0m ? new[] { w } : [w, w]).ToArray();
        return context.LineIndex < owners.Length ? WriteOffFacts(context, settlement, owners[context.LineIndex]) : [];
    }

    /// <summary>An entry without a kind (decision 5): today's shape rules, <see cref="IsExchangeEntry"/> and <see cref="WriteOffOfLines"/>.</summary>
    private static List<ExplainFact> Unmarked(LineExplainContext context)
    {
        var entry = context.Entry.Entry;
        var settlements = context.Events.Select(e => e.Event).OfType<SettlementApplied>().ToArray();
        if (settlements.FirstOrDefault(s => s.GainLossAccount is not null && IsExchangeEntry(entry, s)) is { } exchange)
        {
            return ExchangeFacts(context, exchange);
        }

        foreach (var settlement in settlements.Where(s => s.WriteOffs is { Count: > 0 }))
        {
            if (WriteOffOfLines(entry, settlement) is { } writeOffs)
            {
                return WriteOffFacts(context, settlement, writeOffs[context.LineIndex]);
            }
        }

        return [];
    }

    private static List<ExplainFact> ExchangeFacts(LineExplainContext context, SettlementApplied settlement)
    {
        var company = context.Audit.Company;
        var entry = context.Entry.Entry;
        var accounting = context.Line.Amount.Currency;
        var itemDecimals = entry.Lines[0].SourceAmount?.Currency.Decimals ?? accounting.Decimals;
        var facts = new List<ExplainFact> { Id(company, settlement) };
        facts.AddRange(settlement.Lines.Select(l => Item(company, settlement, l.DocumentNo, l.Amount, l.AmountAccounting, itemDecimals, accounting)));
        facts.Add(new ExplainFact(SettlementFacts.Realized, Label(SettlementFacts.Realized), PaymentRules.Text(settlement.RealizedGainLoss, accounting.Decimals), PaymentStreams.Settlement(company, settlement.SettlementId)));
        return facts;
    }

    private static List<ExplainFact> WriteOffFacts(LineExplainContext context, SettlementApplied settlement, SettlementWriteOff writeOff)
    {
        var company = context.Audit.Company;
        var entry = context.Entry.Entry;
        var accounting = context.Line.Amount.Currency;
        var itemDecimals = entry.Lines.FirstOrDefault(l => l.SourceAmount is not null)?.SourceAmount?.Currency.Decimals ?? accounting.Decimals;
        var stream = PaymentStreams.Settlement(company, settlement.SettlementId);
        var facts = new List<ExplainFact>
        {
            Id(company, settlement),
            Item(company, settlement, writeOff.DocumentNo, writeOff.Amount, writeOff.AmountAccounting, itemDecimals, accounting),
            new(SettlementFacts.WrittenOff, Label(SettlementFacts.WrittenOff), PaymentRules.Text(writeOff.AmountAccounting, accounting.Decimals), stream),
        };
        if (settlement.Reason is { } reason)
        {
            facts.Add(new ExplainFact(SettlementFacts.Reason, Label(SettlementFacts.Reason), reason, stream));
        }

        return facts;
    }

    private static ExplainFact Id(CompanyId company, SettlementApplied settlement) =>
        new(SettlementFacts.Id, Label(SettlementFacts.Id), settlement.SettlementId.ToString("D"), PaymentStreams.Settlement(company, settlement.SettlementId));

    private static ExplainFact Item(CompanyId company, SettlementApplied settlement, string documentNo, decimal amount, decimal amountAccounting, int itemDecimals, Currency accounting) => new(
        SettlementFacts.Item,
        Label(SettlementFacts.Item),
        $"{documentNo}: {PaymentRules.Text(amount, itemDecimals)} {settlement.Currency}, {PaymentRules.Text(amountAccounting, accounting.Decimals)} {accounting.Code}",
        PaymentStreams.OpenItem(company, documentNo));

    /// <summary>A fact's English label, from the one text written on its code.</summary>
    private static string Label(string code) => CodeTexts.Of(typeof(SettlementFacts), code);

    /// <summary>The settlement's exchange entry: its document, the control line naming the party, then the difference on the gain or loss account.</summary>
    private static bool IsExchangeEntry(JournalEntry entry, SettlementApplied settlement) =>
        entry.Lines.Count == 2
        && string.Equals(entry.DocumentNo, settlement.DocumentNo, StringComparison.Ordinal)
        && entry.Lines[0].Account == settlement.Account
        && entry.Lines[0].Party == settlement.Party
        && entry.Lines[0].Amount.Amount == settlement.RealizedGainLoss
        && entry.Lines[1].Account == settlement.GainLossAccount
        && entry.Lines[1].Amount.Amount == -settlement.RealizedGainLoss;

    /// <summary>
    /// When <paramref name="entry"/> is the settlement's write-off entry (<see cref="WriteOffs.Entry"/>): the write-off each
    /// line belongs to, by line index; otherwise null.
    /// </summary>
    private static SettlementWriteOff[]? WriteOffOfLines(JournalEntry entry, SettlementApplied settlement)
    {
        if (!string.Equals(entry.DocumentNo, settlement.DocumentNo, StringComparison.Ordinal))
        {
            return null;
        }

        var owners = new List<SettlementWriteOff>();
        foreach (var writeOff in settlement.WriteOffs ?? [])
        {
            var at = owners.Count;
            if (at >= entry.Lines.Count
                || entry.Lines[at].Account != settlement.Account
                || entry.Lines[at].Party != settlement.Party
                || entry.Lines[at].Amount.Amount != -writeOff.AmountAccounting)
            {
                return null;
            }

            owners.Add(writeOff);
            if (writeOff.AmountAccounting == 0m)
            {
                continue;
            }

            if (at + 1 >= entry.Lines.Count
                || entry.Lines[at + 1].Account != writeOff.Account
                || entry.Lines[at + 1].Party is not null
                || entry.Lines[at + 1].Amount.Amount != writeOff.AmountAccounting)
            {
                return null;
            }

            owners.Add(writeOff);
        }

        return owners.Count == entry.Lines.Count ? [.. owners] : null;
    }
}
