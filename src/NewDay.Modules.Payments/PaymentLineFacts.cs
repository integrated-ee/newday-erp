using NewDay.Kernel;
namespace NewDay.Modules.Payments;

/// <summary>
/// Explain fact codes for the lines of a payment's entry (spec <c>docs/specs/explain-palette-et.md</c>,
/// decision 2). The control line also carries <c>party.name</c> and the finance codes for a foreign currency.
/// </summary>
public static class PaymentLineFacts
{
    /// <summary>The payment's number; source: the payment's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Payment"), Text("et", "Makse")]
    public const string No = "payment.no";

    /// <summary><c>received</c> or <c>made</c>; source: the payment's stream.</summary>
    [FactKind(FactKind.Enum)]
    [Text("en", "Direction"), Text("et", "Suund")]
    [FactValue("received", "en", "Received"), FactValue("received", "et", "Laekunud")]
    [FactValue("made", "en", "Paid out"), FactValue("made", "et", "Välja makstud")]
    public const string Direction = "payment.direction";

    /// <summary>The amount in the payment currency at its precision; source: the payment's stream.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Payment amount"), Text("et", "Makse summa")]
    public const string Amount = "payment.amount";

    /// <summary>One item the command applied the payment to: its document number; source: the open item's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Applied to"), Text("et", "Seotud dokumendiga")]
    public const string AppliedTo = "payment.applied-to";
}
