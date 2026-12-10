using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The fact codes of a document's tax lines in an explanation, with their texts: one definition that the sales
/// (spec E2) and purchasing (spec purchases P48–P50) explainers share, so the explain panel and MCP clients show
/// both alike. Values are invariant-culture text.
/// </summary>
public static class TaxFacts
{
    /// <summary>The tax category code, e.g. <c>STANDARD</c>; source: the tax category's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Tax category"), Text("et", "Maksukategooria")]
    public const string Category = "tax.category";

    /// <summary>The category's treatment, kebab-case, e.g. <c>normal</c>.</summary>
    [FactKind(FactKind.Enum)]
    [Text("en", "Tax treatment"), Text("et", "Maksustamise viis")]
    [FactValue("normal", "en", "Normal"), FactValue("normal", "et", "Tavaline")]
    [FactValue("reverse-charge", "en", "Reverse charge"), FactValue("reverse-charge", "et", "Pöördmaksustamine")]
    [FactValue("zero-rated", "en", "Zero-rated"), FactValue("zero-rated", "et", "Nullmääraga")]
    [FactValue("exempt", "en", "Exempt"), FactValue("exempt", "et", "Maksuvaba")]
    [FactValue("outside-scope", "en", "Outside the scope of tax"), FactValue("outside-scope", "et", "Maksustamisväline")]
    public const string Treatment = "tax.treatment";

    /// <summary>The rate in percent without trailing zeros, e.g. <c>24</c>; source: the tax category's stream (its dated rate table).</summary>
    [FactKind(FactKind.Number)]
    [Text("en", "Tax rate (%)"), Text("et", "Maksumäär (%)")]
    public const string Rate = "tax.rate";

    /// <summary>The date the rate row used is valid from, <c>yyyy-MM-dd</c>; source: the tax category's stream.</summary>
    [FactKind(FactKind.Date)]
    [Text("en", "Rate valid from"), Text("et", "Määr kehtib alates")]
    public const string RateValidFrom = "tax.valid-from";

    /// <summary>The tax date, <c>yyyy-MM-dd</c>.</summary>
    [FactKind(FactKind.Date)]
    [Text("en", "Tax date"), Text("et", "Maksukuupäev")]
    public const string TaxDate = "tax.date";

    /// <summary>The taxable amount in the base (accounting) currency at its precision, e.g. <c>350.00</c>; source: the document's stream.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Tax base"), Text("et", "Maksustatav summa")]
    public const string Base = "tax.base";

    /// <summary>For a document in a foreign currency only: the taxable amount and currency as on the document, e.g. <c>100.00 USD</c>.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Tax base in the document currency"), Text("et", "Maksustatav summa dokumendi valuutas")]
    public const string DocumentBase = "tax.document-base";

    /// <summary>Where the category of the tax line's document lines came from: <c>product-group</c>, <c>line</c> or <c>mixed</c> (spec vat-from-item T18).</summary>
    [FactKind(FactKind.Enum)]
    [Text("en", "Tax category source"), Text("et", "Maksukategooria allikas")]
    [FactValue("product-group", "en", "Product posting group"), FactValue("product-group", "et", "Toote konteerimisgrupp")]
    [FactValue("line", "en", "Document line"), FactValue("line", "et", "Dokumendi rida")]
    [FactValue("mixed", "en", "Mixed"), FactValue("mixed", "et", "Segamini")]
    public const string CategorySource = "tax.category-source";

    /// <summary>For a defaulted category: the product posting group whose default was used; source: the group's stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Product posting group"), Text("et", "Toote konteerimisgrupp")]
    public const string ProductGroup = "tax.product-group";

    /// <summary>For a defaulted category: the group's default category before the treatment mapping, e.g. <c>STANDARD</c>.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Default tax category of the group"), Text("et", "Grupi vaikimisi maksukategooria")]
    public const string DefaultCategory = "tax.default-category";

    /// <summary>For a defaulted category: the party's VAT treatment, kebab case, e.g. <c>eu</c>; source: the party's record.</summary>
    [FactKind(FactKind.Enum)]
    [Text("en", "Party VAT treatment"), Text("et", "Osapoole käibemaksukohtlemine")]
    [FactValue("domestic", "en", "Domestic"), FactValue("domestic", "et", "Kodumaine")]
    [FactValue("eu", "en", "EU"), FactValue("eu", "et", "EL")]
    [FactValue("non-eu", "en", "Outside the EU"), FactValue("non-eu", "et", "Väljaspool EL-i")]
    public const string PartyTreatment = "tax.party-treatment";
}
