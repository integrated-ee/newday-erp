using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// Explains why the revenue and receivables lines of a posted sales invoice or credit memo have their account and
/// amount (spec <c>docs/specs/explain-palette-et.md</c> E1–E6, #241): a revenue line cites the document lines posted
/// into it and the general posting setup rows that chose its account; the receivables line cites the customer posting
/// group, and on an invoice the due date and the payment terms that gave it; every line of a document in another
/// currency cites the currency and the rate. All from the posted event (what was posted, never today's master data).
/// Pure: reads the document's posted event among the posting command's events. Runs after
/// <see cref="PartyLineExplainer"/>, so the party snapshot comes first on the receivables line.
/// </summary>
internal sealed class PostingLineExplainer : ILineExplainer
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
                case SalesInvoicePosted i when i.No == no:
                    return Facts(context, new Document(SalesStreams.Invoice(company, i.No), i.CustomerId, i.ReceivablesAccount, i.Currency, i.ExchangeRate, i.Lines, i.TaxLines, i.PostingGroup, i.DueDate, i.PaymentTermsDays, i.DueDateRule));
                case SalesCreditMemoPosted m when m.No == no:
                    return Facts(context, new Document(SalesStreams.CreditMemo(company, m.No), m.CustomerId, m.ReceivablesAccount, m.Currency, m.ExchangeRate, m.Lines, m.TaxLines, m.PostingGroup, null, null, null));
                case SalesCreditMemoReversed r when r.No == no:
                    return Facts(context, new Document(SalesStreams.CreditMemo(company, r.No), r.CustomerId, r.ReceivablesAccount, r.Currency, r.ExchangeRate, r.Lines, r.TaxLines, r.PostingGroup, null, null, null));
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
        if (context.LineIndex == 0 && line.Account == document.ReceivablesAccount && line.Party == SalesStreams.Party(document.CustomerId))
        {
            if (document.PostingGroup is { } group)
            {
                facts.Add(PostingLineFacts.Fact(PostingLineFacts.PartyGroup, group, FinanceStreams.CustomerPostingGroup(company, group)));
            }

            if (document.DueDate is { } due)
            {
                facts.Add(PostingLineFacts.Fact(PostingLineFacts.DueDate, due.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), document.Stream));
                if (document.PaymentTermsDays is { } days)
                {
                    facts.Add(PostingLineFacts.Fact(PostingLineFacts.PaymentTerms, days.ToString(System.Globalization.CultureInfo.InvariantCulture), document.Stream));
                }

                if (document.DueDateRule is { } rule)
                {
                    // The provider of finance.due-date that gave the due date (reservation-due-date-numbering-rules Model §2).
                    facts.Add(PostingLineFacts.Fact(PostingLineFacts.DueDateRule, context.RuleProviderTitle(FinanceSlots.DueDate.Name, rule), document.Stream));
                }
            }
        }
        else if (context.LineIndex > 0 && !document.TaxLines.Any(t => t.EntryLine == context.LineIndex))
        {
            // A revenue line: the document lines with its account and dimensions (the posting groups them so).
            var posted = document.Lines.Where(l => l.SalesAccount == line.Account && l.Dimensions == line.Dimensions).ToArray();
            var decimals = line.SourceAmount?.Currency.Decimals ?? accounting.Decimals;
            facts.AddRange(PostingLineFacts.SourceLines(posted.Select(l => l.Amount), decimals, document.Stream));
            facts.AddRange(PostingLineFacts.Setups(company, document.PostingGroup, posted.Select(l => l.ProductGroup)));
        }

        facts.AddRange(PostingLineFacts.CurrencyOf(company, document.Currency, document.ExchangeRate, accounting.Code, document.Stream));
        return facts;
    }

    private sealed record Document(
        StreamId Stream,
        Guid CustomerId,
        string ReceivablesAccount,
        string Currency,
        decimal ExchangeRate,
        IReadOnlyList<PostedSalesLine> Lines,
        IReadOnlyList<PostedTaxLine> TaxLines,
        string? PostingGroup,
        DateOnly? DueDate,
        int? PaymentTermsDays,
        string? DueDateRule);
}
