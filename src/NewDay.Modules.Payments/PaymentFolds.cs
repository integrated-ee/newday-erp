using NewDay.Kernel;

namespace NewDay.Modules.Payments;

/// <summary>The projections of the payments module: pure folds from one event to the next state.</summary>
internal static class PaymentFolds
{
    /// <summary>An open item: opened, settled (remaining minus the part), unsettled (the part given back), reversed (nothing open).</summary>
    public static OpenItemState? Item(OpenItemState? state, Event e) => e switch
    {
        OpenItemOpened opened => new OpenItemState(opened, opened.Amount, opened.AmountAccounting, [], null),
        OpenItemSettled settled when state is not null => state with
        {
            Remaining = state.Remaining - settled.Amount,
            RemainingAccounting = state.RemainingAccounting - settled.AmountAccounting,
            Settlements = [.. state.Settlements, new ItemSettlement(settled.SettlementId, settled.PostingDate, settled.Amount, settled.AmountAccounting, settled.CounterDocuments, null)],
        },
        OpenItemUnsettled unsettled when state is not null => state with
        {
            Remaining = state.Remaining + unsettled.Amount,
            RemainingAccounting = state.RemainingAccounting + unsettled.AmountAccounting,
            Settlements = [.. state.Settlements.Select(s => s.SettlementId == unsettled.SettlementId && s.UnappliedOn is null ? s with { UnappliedOn = unsettled.PostingDate } : s)],
        },
        OpenItemReversed reversed when state is not null => state with { Remaining = 0m, RemainingAccounting = 0m, ReversedOn = reversed.PostingDate },
        _ => state,
    };

    /// <summary>A settlement: applied, then possibly unapplied.</summary>
    public static SettlementState? Settlement(SettlementState? state, Event e) => e switch
    {
        SettlementApplied applied => new SettlementState(applied, null),
        SettlementUnapplied unapplied when state is not null => state with { UnappliedOn = unapplied.PostingDate },
        _ => state,
    };

    /// <summary>A payment: recorded, then possibly reversed.</summary>
    public static PaymentState? Payment(PaymentState? state, Event e) => e switch
    {
        PaymentRecorded recorded => new PaymentState(recorded, null),
        PaymentReversed reversed when state is not null => state with { ReversedOn = reversed.PostingDate },
        _ => state,
    };

    /// <summary>
    /// The row of the reference index an opened item goes to: <c>{company}:{reference}</c>, the company taken from the
    /// item's stream key (<c>{company}:{document no}</c>) and the reference normalised. Null for an item without a
    /// reference, or with one that is not letters and digits after normalising (it can then never be matched).
    /// </summary>
    public static string? ReferenceKey(StreamId stream, OpenItemOpened opened)
    {
        if (opened.PaymentReference is not { } reference)
        {
            return null;
        }

        var normalized = PaymentReferences.Normalize(reference);
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && PaymentReferences.IsLettersAndDigits(normalized) ? stream.Key[..colon] + ":" + normalized : null;
    }

    /// <summary>The reference index: every item opened with the reference, in opening order.</summary>
    public static PaymentReferenceIndex Reference(PaymentReferenceIndex? row, OpenItemOpened opened) =>
        new([.. row?.DocumentNos ?? [], opened.DocumentNo]);
}
