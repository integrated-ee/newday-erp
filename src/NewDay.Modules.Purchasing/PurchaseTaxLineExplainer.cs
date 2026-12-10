using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// Explains the tax lines of posted purchase invoices and credit memos (spec purchases P48–P50): the tax category, the
/// treatment, the rate and the date it is valid from in the category's dated rate table, the tax date and the base.
/// Both journal lines of a reverse charge (deductible and self-assessed) explain to the same tax line. Pure: reads the
/// document's posted event among the posting command's events. Same fact codes as sales (<see cref="PurchaseTaxLineFacts"/>).
/// </summary>
internal sealed class PurchaseTaxLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var company = context.Audit.Company;
        var document = context.Events
            .Select(e => e.Event switch
            {
                PurchaseInvoicePosted i when i.No == context.Entry.Entry.DocumentNo =>
                    (Stream: PurchaseStreams.Invoice(company, i.No), i.Currency, i.TaxLines, i.Lines, i.VendorId, Reversal: false),
                PurchaseCreditMemoPosted m when m.No == context.Entry.Entry.DocumentNo =>
                    (Stream: PurchaseStreams.CreditMemo(company, m.No), m.Currency, m.TaxLines, m.Lines, m.VendorId, Reversal: false),
                PurchaseCreditMemoReversed r when r.No == context.Entry.Entry.DocumentNo =>
                    (Stream: PurchaseStreams.CreditMemo(company, r.No), r.Currency, r.TaxLines, r.Lines, r.VendorId, Reversal: true),
                _ => ((StreamId Stream, string Currency, IReadOnlyList<PostedPurchaseTaxLine> TaxLines, IReadOnlyList<PostedPurchaseLine> Lines, Guid VendorId, bool Reversal)?)null,
            })
            .FirstOrDefault(d => d is not null);
        if (document is not { } found
            || found.TaxLines.FirstOrDefault(t => t.DeductibleEntryLine == context.LineIndex || t.ReverseChargeEntryLine == context.LineIndex) is not { } tax)
        {
            return [];
        }

        var category = FinanceStreams.TaxCategory(company, tax.Category);
        var accounting = context.Line.Amount.Currency;
        var facts = new List<ExplainFact>
        {
            Fact(PurchaseTaxLineFacts.Category, tax.Category, category),
            Fact(PurchaseTaxLineFacts.Treatment, Kebab(tax.Treatment.ToString()), category),
            Fact(PurchaseTaxLineFacts.Rate, tax.Rate.ToString("0.####", CultureInfo.InvariantCulture), category),
        };
        if (tax.RateValidFrom is { } validFrom)
        {
            facts.Add(Fact(PurchaseTaxLineFacts.RateValidFrom, validFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), category));
        }

        facts.Add(Fact(PurchaseTaxLineFacts.TaxDate, tax.TaxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), found.Stream));
        facts.Add(Fact(PurchaseTaxLineFacts.Base, Amount(tax.BaseAccounting, accounting.Decimals), found.Stream));
        if (found.Currency != accounting.Code)
        {
            var decimals = context.Line.SourceAmount?.Currency.Decimals ?? accounting.Decimals;
            facts.Add(Fact(PurchaseTaxLineFacts.DocumentBase, Amount(tax.Base, decimals) + " " + found.Currency, found.Stream));
        }

        // Where the category came from (spec vat-from-item T18): the document lines this tax line groups.
        var sources = found.Lines
            .Where(l => l.TaxCategory == tax.Category && l.TaxRate == tax.Rate && (found.Reversal || l.TaxDate == tax.TaxDate))
            .Select(l => l.TaxDefault)
            .ToArray();
        facts.AddRange(TaxCategoryDefaults.SourceFacts(sources, company, PurchaseStreams.Vendor(company, found.VendorId), found.Stream));
        return facts;
    }

    /// <summary>A fact with its English label from the one text written on the code (<see cref="TaxFacts"/>).</summary>
    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(TaxFacts), code), value, source);

    private static string Amount(decimal value, int decimals) =>
        decimal.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string Kebab(string name) =>
        string.Concat(name.Select((ch, i) => char.IsUpper(ch) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(ch) : ch.ToString()));
}
