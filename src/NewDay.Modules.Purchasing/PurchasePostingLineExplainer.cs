using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Explains why the expense and payables lines of a posted purchase invoice or credit memo have their account and
/// amount (spec <c>docs/specs/explain-palette-et.md</c> E7, E8, #241): an expense line cites the document lines posted
/// into it (their accounts were chosen on the lines, so no posting setup row is cited); the payables line cites the
/// vendor posting group, and on an invoice the due date and the payment terms that gave it; every line of a document in
/// another currency cites the currency and the rate. All from the posted event. Pure: reads the document's posted event
/// among the posting command's events. Runs after <see cref="PurchasePartyLineExplainer"/>.
/// </summary>
internal sealed class PurchasePostingLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var company = context.Audit.Company;
        var no = context.Entry.Entry.DocumentNo;
        foreach (var recorded in context.Events)
        {
            switch (recorded.Event)
            {
                case PurchaseInvoicePosted i when i.No == no:
                    return Facts(context, new Document(PurchaseStreams.Invoice(company, i.No), i.VendorId, i.PayablesAccount, i.Currency, i.ExchangeRate, i.Lines, i.TaxLines, i.PostingGroup, i.DueDate, i.PaymentTermsDays, i.DueDateRule));
                case PurchaseCreditMemoPosted m when m.No == no:
                    return Facts(context, new Document(PurchaseStreams.CreditMemo(company, m.No), m.VendorId, m.PayablesAccount, m.Currency, m.ExchangeRate, m.Lines, m.TaxLines, m.PostingGroup, null, null, null));
                case PurchaseCreditMemoReversed r when r.No == no:
                    return Facts(context, new Document(PurchaseStreams.CreditMemo(company, r.No), r.VendorId, r.PayablesAccount, r.Currency, r.ExchangeRate, r.Lines, r.TaxLines, r.PostingGroup, null, null, null));
            }
        }

        return [];
    }

    private static List<ExplainFact> Facts(LineExplainContext context, Document document)
    {
        var company = context.Audit.Company;
        var line = context.Line;
        var accounting = line.Amount.Currency;
        var facts = new List<ExplainFact>();
        if (context.LineIndex == 0 && line.Account == document.PayablesAccount && line.Party == PurchaseStreams.Party(document.VendorId))
        {
            if (document.PostingGroup is { } group)
            {
                facts.Add(PostingLineFacts.Fact(PostingLineFacts.PartyGroup, group, FinanceStreams.VendorPostingGroup(company, group)));
            }

            if (document.DueDate is { } due)
            {
                facts.Add(PostingLineFacts.Fact(PostingLineFacts.DueDate, due.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), document.Stream));
                if (document.PaymentTermsDays is { } days)
                {
                    facts.Add(PostingLineFacts.Fact(PostingLineFacts.PaymentTerms, days.ToString(CultureInfo.InvariantCulture), document.Stream));
                }

                if (document.DueDateRule is { } rule)
                {
                    // The provider of finance.due-date that gave the due date (reservation-due-date-numbering-rules Model §2).
                    facts.Add(PostingLineFacts.Fact(PostingLineFacts.DueDateRule, context.RuleProviderTitle(FinanceSlots.DueDate.Name, rule), document.Stream));
                }
            }
        }
        else if (context.LineIndex > 0 && !document.TaxLines.Any(t => t.DeductibleEntryLine == context.LineIndex || t.ReverseChargeEntryLine == context.LineIndex))
        {
            // An expense line: the document lines with its account and dimensions (the posting groups them so).
            // Lines matched to receipts post their own GRNI and price-difference lines, which the orders module explains.
            var posted = document.Lines.Where(l => l.Receipt is null && l.Account == line.Account && l.Dimensions == line.Dimensions).Select(l => l.Amount);
            facts.AddRange(PostingLineFacts.SourceLines(posted, line.SourceAmount?.Currency.Decimals ?? accounting.Decimals, document.Stream));
        }

        facts.AddRange(PostingLineFacts.CurrencyOf(company, document.Currency, document.ExchangeRate, accounting.Code, document.Stream));
        return facts;
    }

    private sealed record Document(
        StreamId Stream,
        Guid VendorId,
        string PayablesAccount,
        string Currency,
        decimal ExchangeRate,
        IReadOnlyList<PostedPurchaseLine> Lines,
        IReadOnlyList<PostedPurchaseTaxLine> TaxLines,
        string? PostingGroup,
        DateOnly? DueDate,
        int? PaymentTermsDays,
        string? DueDateRule);
}
