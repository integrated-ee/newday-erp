using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Explains the receivables line (index 0) of a posted sales invoice or credit memo by the customer as the
/// document names it: its party snapshot (spec <c>docs/specs/party-snapshot.md</c> S13), sourced to the
/// document's stream. Pure: reads the document's posted event among the posting command's events.
/// </summary>
internal sealed class PartyLineExplainer : ILineExplainer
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
                case SalesInvoicePosted i when i.No == no:
                    return IsPartyLine(context.Line, i.ReceivablesAccount, i.CustomerId)
                        ? PartySnapshotFacts.Of(i.Customer, SalesStreams.Invoice(company, i.No))
                        : [];
                case SalesCreditMemoPosted m when m.No == no:
                    return IsPartyLine(context.Line, m.ReceivablesAccount, m.CustomerId)
                        ? PartySnapshotFacts.Of(m.Customer, SalesStreams.CreditMemo(company, m.No))
                        : [];
                case SalesCreditMemoReversed r when r.No == no:
                    return IsPartyLine(context.Line, r.ReceivablesAccount, r.CustomerId)
                        ? PartySnapshotFacts.Of(r.Customer, SalesStreams.CreditMemo(company, r.No))
                        : [];
            }
        }

        return [];
    }

    /// <summary>The document's own party line: its account and party are the document's, not only its position.</summary>
    private static bool IsPartyLine(JournalLine line, string account, Guid partyId) =>
        line.Account == account && line.Party == SalesStreams.Party(partyId);
}
