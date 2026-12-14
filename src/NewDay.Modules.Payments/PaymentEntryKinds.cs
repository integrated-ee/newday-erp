namespace NewDay.Modules.Payments;

/// <summary>
/// The kinds of the journal entries the payments module posts (<see cref="NewDay.Kernel.JournalEntry.Kind"/>,
/// docs/specs/slice-2/payments.md §6 decision 3, ADR 0044), wherever they are posted: also inside sales' and purchases'
/// credit memo commands. A reversal keeps the kind of the entry it reverses. Explain decides by the kind which facts an
/// entry's lines get (decision 4).
/// </summary>
internal static class PaymentEntryKinds
{
    /// <summary>The payment's own entry: received, made and both refunds (<see cref="PaymentHandlers.PaymentEntry"/>).</summary>
    public const string Payment = "payments.payment";

    /// <summary>A settlement's realised exchange difference (<see cref="Settlements.ExchangeEntry"/>).</summary>
    public const string ExchangeDifference = "payments.exchange-difference";

    /// <summary>A settlement's write-off (<see cref="WriteOffs.Entry"/>).</summary>
    public const string WriteOff = "payments.write-off";
}
