using NewDay.Kernel;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Orders;

/// <summary>
/// The vendor's credit memo for goods returned to them (docs/specs/orders.md S3): Purchasing posts GRNI cleared and the
/// price difference from the <see cref="PurchasingSlots.ReceiptMatch"/> answer; these record the credits on the return
/// lines, and give exactly them back when the credit memo is reversed. Pure.
/// </summary>
internal static class ReturnCredits
{
    /// <summary>One <c>purchase.return-shipment-credited</c> per return the memo's lines credit.</summary>
    public static Contribution Credit(PurchaseCreditMemoPosted memo, IReadContext reads)
    {
        var company = reads.Context.Company;
        var events = memo.Lines
            .Where(l => l.Receipt is { IsReturn: true })
            .GroupBy(l => l.Receipt!.ReceiptNo, StringComparer.Ordinal)
            .Select(g => new EmittedEvent(
                OrderStreams.PurchaseReturn(company, g.Key),
                new PurchaseReturnShipmentCredited(
                    g.Key,
                    memo.No,
                    memo.PostingDate,
                    [.. g.Select(l => new ReturnCreditedLine(l.Receipt!.LineNo, l.Receipt.Quantity, l.Receipt.Cleared, l.Receipt.Cleared + l.Receipt.Difference, l.Receipt.Difference))])))
            .ToArray();
        return events.Length == 0 ? Contribution.None : new Contribution(events, [], []);
    }

    /// <summary>
    /// The reversal of such a credit memo: each return line gets back exactly what the memo's credits on it hold, so the
    /// line is not credited again and GRNI = receipts not invoiced − returns not credited still holds.
    /// </summary>
    public static Contribution Reverse(PurchaseCreditMemoReversed reversed, IReadContext reads)
    {
        var company = reads.Context.Company;
        var events = new List<EmittedEvent>();
        foreach (var no in reversed.Lines.Where(l => l.Receipt is { IsReturn: true }).Select(l => l.Receipt!.ReceiptNo).Distinct(StringComparer.Ordinal))
        {
            var shipment = PurchaseReturnHandlers.Return(company, no, reads);
            if (shipment is null)
            {
                continue;
            }

            var lines = shipment.Lines
                .Select(l => (l.Line.LineNo, Credits: l.Credits.Where(t => t.CreditMemoNo == reversed.No).ToArray()))
                .Where(l => l.Credits.Length > 0)
                .Select(l => new ReturnCreditedLine(
                    l.LineNo,
                    l.Credits.Sum(t => t.Quantity),
                    l.Credits.Sum(t => t.Cleared),
                    l.Credits.Sum(t => t.Amount),
                    l.Credits.Sum(t => t.Difference)))
                .ToArray();
            if (lines.Length > 0)
            {
                events.Add(new EmittedEvent(OrderStreams.PurchaseReturn(company, no), new PurchaseReturnShipmentCreditReversed(no, reversed.No, reversed.PostingDate, lines)));
            }
        }

        return events.Count == 0 ? Contribution.None : new Contribution(events, [], []);
    }
}
