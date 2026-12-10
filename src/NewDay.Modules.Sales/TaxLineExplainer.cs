using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales;

/// <summary>
/// The fact codes the sales module adds to the tax lines of its invoices and credit memos in an
/// explanation (spec E2): the codes of finance's <see cref="TaxFacts"/>, which carries their texts.
/// </summary>
public static class TaxLineFacts
{
    /// <summary>The tax category code; see <see cref="TaxFacts.Category"/>.</summary>
    public const string Category = TaxFacts.Category;

    /// <summary>The category's treatment; see <see cref="TaxFacts.Treatment"/>.</summary>
    public const string Treatment = TaxFacts.Treatment;

    /// <summary>The rate in percent; see <see cref="TaxFacts.Rate"/>.</summary>
    public const string Rate = TaxFacts.Rate;

    /// <summary>The date the rate row used is valid from; see <see cref="TaxFacts.RateValidFrom"/>.</summary>
    public const string RateValidFrom = TaxFacts.RateValidFrom;

    /// <summary>The tax date; see <see cref="TaxFacts.TaxDate"/>.</summary>
    public const string TaxDate = TaxFacts.TaxDate;

    /// <summary>The taxable amount in the base currency; see <see cref="TaxFacts.Base"/>.</summary>
    public const string Base = TaxFacts.Base;

    /// <summary>The taxable amount in the document currency; see <see cref="TaxFacts.DocumentBase"/>.</summary>
    public const string DocumentBase = TaxFacts.DocumentBase;

    /// <summary>Where the category came from; see <see cref="TaxFacts.CategorySource"/>.</summary>
    public const string CategorySource = TaxFacts.CategorySource;

    /// <summary>The product posting group whose default was used; see <see cref="TaxFacts.ProductGroup"/>.</summary>
    public const string ProductGroup = TaxFacts.ProductGroup;

    /// <summary>The group's default category; see <see cref="TaxFacts.DefaultCategory"/>.</summary>
    public const string DefaultCategory = TaxFacts.DefaultCategory;

    /// <summary>The party's VAT treatment; see <see cref="TaxFacts.PartyTreatment"/>.</summary>
    public const string PartyTreatment = TaxFacts.PartyTreatment;
}

/// <summary>
/// Explains the tax lines of posted sales invoices and credit memos: the tax category, the rate and
/// the date it is valid from in the category's dated rate table, the tax date and the base. Pure:
/// reads the document's posted event among the posting command's events.
/// </summary>
internal sealed class TaxLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var company = context.Audit.Company;
        var document = context.Events
            .Select(e => e.Event switch
            {
                SalesInvoicePosted i when i.No == context.Entry.Entry.DocumentNo =>
                    (Stream: SalesStreams.Invoice(company, i.No), i.Currency, i.TaxLines, i.Lines, i.CustomerId, Reversal: false),
                SalesCreditMemoPosted m when m.No == context.Entry.Entry.DocumentNo =>
                    (Stream: SalesStreams.CreditMemo(company, m.No), m.Currency, m.TaxLines, m.Lines, m.CustomerId, Reversal: false),
                SalesCreditMemoReversed r when r.No == context.Entry.Entry.DocumentNo =>
                    (Stream: SalesStreams.CreditMemo(company, r.No), r.Currency, r.TaxLines, r.Lines, r.CustomerId, Reversal: true),
                _ => ((StreamId Stream, string Currency, IReadOnlyList<PostedTaxLine> TaxLines, IReadOnlyList<PostedSalesLine> Lines, Guid CustomerId, bool Reversal)?)null,
            })
            .FirstOrDefault(d => d is not null);
        if (document is not { } found || found.TaxLines.FirstOrDefault(t => t.EntryLine == context.LineIndex) is not { } tax)
        {
            return [];
        }

        var category = FinanceStreams.TaxCategory(company, tax.Category);
        var accounting = context.Line.Amount.Currency;
        var facts = new List<ExplainFact>
        {
            Fact(TaxLineFacts.Category, tax.Category, category),
            Fact(TaxLineFacts.Treatment, Kebab(tax.Treatment.ToString()), category),
            Fact(TaxLineFacts.Rate, tax.Rate.ToString("0.####", CultureInfo.InvariantCulture), category),
        };
        if (tax.RateValidFrom is { } validFrom)
        {
            facts.Add(Fact(TaxLineFacts.RateValidFrom, validFrom.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), category));
        }

        facts.Add(Fact(TaxLineFacts.TaxDate, tax.TaxDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), found.Stream));
        facts.Add(Fact(TaxLineFacts.Base, Amount(tax.BaseAccounting, accounting.Decimals), found.Stream));
        if (found.Currency != accounting.Code)
        {
            var decimals = context.Line.SourceAmount?.Currency.Decimals ?? accounting.Decimals;
            facts.Add(Fact(TaxLineFacts.DocumentBase, Amount(tax.Base, decimals) + " " + found.Currency, found.Stream));
        }

        // Where the category came from (spec vat-from-item T18): the document lines this tax line groups.
        var sources = found.Lines
            .Where(l => l.TaxCategory == tax.Category && l.TaxRate == tax.Rate && (found.Reversal || l.TaxDate == tax.TaxDate))
            .Select(l => l.TaxDefault)
            .ToArray();
        facts.AddRange(TaxCategoryDefaults.SourceFacts(sources, company, SalesStreams.Customer(company, found.CustomerId), found.Stream));
        return facts;
    }

    /// <summary>A fact with its English label from the one text written on the code (<see cref="TaxFacts"/>).</summary>
    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(TaxFacts), code), value, source);

    private static string Amount(decimal value, int decimals) =>
        decimal.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    private static string Kebab(string name) =>
        string.Concat(name.Select((ch, i) => char.IsUpper(ch) ? (i > 0 ? "-" : "") + char.ToLowerInvariant(ch) : ch.ToString()));
}
