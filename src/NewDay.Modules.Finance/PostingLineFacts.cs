using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Explain fact codes for the revenue, expense, receivables and payables lines of posted documents, and for the
/// lines of reversing entries (spec <c>docs/specs/explain-palette-et.md</c>, decision 2). Shared by every module
/// that posts documents. Values are invariant-culture text; every fact has a source stream.
/// </summary>
public static class PostingLineFacts
{
    /// <summary>One document line posted into a revenue or expense line: its net amount in the document currency; source: the document's stream.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Document line"), Text("et", "Dokumendi rida")]
    public const string SourceLine = "posting.source-line";

    /// <summary>The general posting setup row that chose a revenue account: <c>{business group} × {product group}</c>; source: the setup row's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Posting setup"), Text("et", "Konteerimise seadistus")]
    public const string Setup = "posting.setup";

    /// <summary>The customer or vendor posting group at posting, on the party line; source: the posting group's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Posting group"), Text("et", "Konteerimisgrupp")]
    public const string PartyGroup = "posting.party-group";

    /// <summary>The document's due date, <c>yyyy-MM-dd</c>; source: the document's stream.</summary>
    [FactKind(FactKind.Date)]
    [Text("en", "Due date"), Text("et", "Maksetähtaeg")]
    public const string DueDate = "document.due-date";

    /// <summary>The payment terms in days that gave the due date; source: the document's stream.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Payment terms (days)"), Text("et", "Maksetingimus (päevades)")]
    public const string PaymentTerms = "document.payment-terms";

    /// <summary>
    /// The provider of <c>finance.due-date</c> that gave the due date, by its title (the raw name when it is no longer
    /// installed); only when the company's binding named one other than the built-in rule. Source: the document's stream.
    /// </summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Due date rule"), Text("et", "Maksetähtaja reegel")]
    public const string DueDateRule = "document.due-date-rule";

    /// <summary>The document's currency when it is not the base currency; source: the document's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Currency"), Text("et", "Valuuta")]
    public const string Currency = "document.currency";

    /// <summary>Base currency per one unit of the document's currency; source: the currency's stream.</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Exchange rate"), Text("et", "Vahetuskurss")]
    public const string ExchangeRate = "document.exchange-rate";

    /// <summary>On a reversing entry: the reversed payment's number or settlement's id; source: the reversed stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Reverses"), Text("et", "Storneerib")]
    public const string ReversalOf = "reversal.of";

    /// <summary>A fact of this class with its English label from the code's text.</summary>
    /// <param name="code">One of this class's codes.</param>
    /// <param name="value">The invariant value.</param>
    /// <param name="source">The record the value comes from.</param>
    public static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(PostingLineFacts), code), value, source);

    /// <summary>An amount as invariant text at <paramref name="decimals"/> decimals, rounded half away from zero, e.g. <c>300.00</c>.</summary>
    /// <param name="value">The amount.</param>
    /// <param name="decimals">The currency's decimals.</param>
    public static string Amount(decimal value, int decimals) =>
        decimal.Round(value, decimals, MidpointRounding.AwayFromZero).ToString("F" + decimals.ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);

    /// <summary>
    /// The <see cref="SourceLine"/> facts of a revenue or expense line: one per document line posted into it, in line
    /// order, its net amount in the document currency; sourced to the document.
    /// </summary>
    /// <param name="amounts">The net amounts of the document lines posted into the line, in line order.</param>
    /// <param name="decimals">The document currency's decimals.</param>
    /// <param name="document">The posted document's stream.</param>
    public static IEnumerable<ExplainFact> SourceLines(IEnumerable<decimal> amounts, int decimals, StreamId document) =>
        amounts.Select(a => Fact(SourceLine, Amount(a, decimals), document));

    /// <summary>
    /// The <see cref="Setup"/> facts of a sales revenue line: one per distinct product group, in order of first
    /// appearance, <c>{business group} × {product group}</c>, sourced to the general posting setup row. None when the
    /// document does not say which business group it was posted with (posted before this was recorded).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="businessGroup">The customer posting group at posting, or null.</param>
    /// <param name="productGroups">The product groups of the document lines posted into the line, in line order.</param>
    public static IEnumerable<ExplainFact> Setups(CompanyId company, string? businessGroup, IEnumerable<string> productGroups) =>
        businessGroup is null
            ? []
            : productGroups.Distinct(StringComparer.Ordinal).Select(p => Fact(Setup, $"{businessGroup} × {p}", FinanceStreams.GeneralPostingSetup(company, businessGroup, p)));

    /// <summary>
    /// The <see cref="Currency"/> and <see cref="ExchangeRate"/> facts of a line of a document or payment in
    /// <paramref name="currency"/>; none in the base currency.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="currency">The document's currency.</param>
    /// <param name="rate">Base currency per one unit of it, as posted.</param>
    /// <param name="baseCurrency">The base (accounting) currency.</param>
    /// <param name="document">The posted document's or payment's stream.</param>
    public static IEnumerable<ExplainFact> CurrencyOf(CompanyId company, string currency, decimal rate, string baseCurrency, StreamId document) =>
        string.Equals(currency, baseCurrency, StringComparison.Ordinal)
            ? []
            :
            [
                Fact(Currency, currency, document),
                Fact(ExchangeRate, rate.ToString("0.############################", CultureInfo.InvariantCulture), FinanceStreams.Currency(company, currency)),
            ];
}
