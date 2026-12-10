using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing;

/// <summary>
/// The fact codes the purchasing module adds to the tax lines of its invoices and credit memos in an
/// explanation (spec purchases P48–P50): the codes of finance's <see cref="TaxFacts"/>, which carries their texts.
/// </summary>
public static class PurchaseTaxLineFacts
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
