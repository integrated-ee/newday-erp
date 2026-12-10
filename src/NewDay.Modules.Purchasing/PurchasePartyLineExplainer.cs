using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Explains the payables line (index 0) of a posted purchase invoice or credit memo by the vendor as the
/// document names it: its party snapshot (spec <c>docs/specs/party-snapshot.md</c> S19), sourced to the
/// document's stream. Pure: reads the document's posted event among the posting command's events.
/// </summary>
internal sealed class PurchasePartyLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.LineIndex != 0)
        {
            return [];
        }

        var company = context.Audit.Company;
        var no = context.Entry.Entry.DocumentNo;
        foreach (var recorded in context.Events)
        {
            switch (recorded.Event)
            {
                case PurchaseInvoicePosted i when i.No == no:
                    return IsPartyLine(context.Line, i.PayablesAccount, i.VendorId)
                        ? PartySnapshotFacts.Of(i.Vendor, PurchaseStreams.Invoice(company, i.No))
                        : [];
                case PurchaseCreditMemoPosted m when m.No == no:
                    return IsPartyLine(context.Line, m.PayablesAccount, m.VendorId)
                        ? PartySnapshotFacts.Of(m.Vendor, PurchaseStreams.CreditMemo(company, m.No))
                        : [];
                case PurchaseCreditMemoReversed r when r.No == no:
                    return IsPartyLine(context.Line, r.PayablesAccount, r.VendorId)
                        ? PartySnapshotFacts.Of(r.Vendor, PurchaseStreams.CreditMemo(company, r.No))
                        : [];
            }
        }

        return [];
    }

    /// <summary>The document's own party line: its account and party are the document's, not only its position.</summary>
    private static bool IsPartyLine(JournalLine line, string account, Guid partyId) =>
        line.Account == account && line.Party == PurchaseStreams.Party(partyId);
}
