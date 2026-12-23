using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// How a party (customer or vendor) is treated for VAT (spec <c>docs/specs/vat-from-item.md</c>). Country-neutral codes:
/// the treatment never decides the rate class (the product's tax category does), it only switches it, through the
/// company's <see cref="TaxTreatmentMappingState"/> that the country pack ships.
/// </summary>
public enum PartyVatTreatment
{
    /// <summary>A party in the company's own country: the product's category applies as it is.</summary>
    Domestic,

    /// <summary>A taxable person in another member state of the company's customs and VAT union (needs a VAT number).</summary>
    Eu,

    /// <summary>A party outside that union.</summary>
    NonEu,
}

/// <summary>
/// Whether a party's record has a VAT treatment proposal waiting for a person (spec vat-treatment-person-only decision
/// 10): the record field its Accept and Reject actions are shown on.
/// </summary>
public static class VatTreatmentProposalStatus
{
    /// <summary>Nothing is waiting.</summary>
    public const string None = "none";

    /// <summary>A proposal waits for a person to accept it or anyone to reject it.</summary>
    public const string Pending = "pending";
}

/// <summary>One row of a treatment mapping: a line of this direction and category (and product group) gets <paramref name="EffectiveCategory"/>.</summary>
/// <param name="Direction">Sales or purchase lines.</param>
/// <param name="Category">The category the line's product posting group defaults to, e.g. <c>STANDARD</c>.</param>
/// <param name="EffectiveCategory">The category the line gets for a party of this treatment, e.g. a reverse-charge or 0% category.</param>
/// <param name="ProductGroup">Only lines of this product posting group; null for any group. A row naming the line's group wins over a row for any group.</param>
public sealed record TaxTreatmentMappingRow(
    [Label("en", "Direction"), Label("et", "Suund")] TaxDirection Direction,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string Category,
    [Label("en", "Effective tax category"), Label("et", "Rakenduv maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string EffectiveCategory,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Reference(FinanceReadNames.ProductGroup)] string? ProductGroup = null);

/// <summary>
/// Sets the whole mapping of a non-domestic VAT treatment (spec T3): which tax category a defaulted line gets for a
/// party of that treatment. Replaces the previous rows; every change makes a new version; a set that changes nothing
/// emits nothing. The domestic treatment has no mapping (<c>tax.treatment-invalid</c>).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Treatment">The party treatment, <see cref="PartyVatTreatment.Eu"/> or <see cref="PartyVatTreatment.NonEu"/>.</param>
/// <param name="Rows">The rows; no two with the same direction, category and product group.</param>
[ContractName("tax.set-treatment-mapping")]
[Label("en", "Set VAT treatment mapping")]
[Label("et", "Määra käibemaksukohtlemise vastavus")]
public sealed record SetTaxTreatmentMapping(
    Guid CommandId,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine")] PartyVatTreatment Treatment,
    [Label("en", "Rows"), Label("et", "Read")] IReadOnlyList<TaxTreatmentMappingRow> Rows) : Command(CommandId);

/// <summary>A treatment mapping was set; carries the whole new version.</summary>
/// <param name="Treatment">The party treatment.</param>
/// <param name="Version">1 for a new mapping, then one more per change.</param>
/// <param name="Rows">The rows.</param>
[ContractName("tax.treatment-mapping-set")]
[Label("et", "Käibemaksukohtlemise vastavus määratud")]
public sealed record TaxTreatmentMappingSet(
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine")] PartyVatTreatment Treatment,
    [Label("en", "Version"), Label("et", "Versioon")] long Version,
    [Label("en", "Rows"), Label("et", "Read")] IReadOnlyList<TaxTreatmentMappingRow> Rows) : Event;

/// <summary>The state of a treatment mapping (stream <see cref="FinanceStreams.TaxTreatmentMapping"/>).</summary>
/// <param name="Treatment">The party treatment.</param>
/// <param name="Rows">The rows.</param>
/// <param name="Version">The version.</param>
public sealed record TaxTreatmentMappingState(PartyVatTreatment Treatment, IReadOnlyList<TaxTreatmentMappingRow> Rows, long Version);

/// <summary>
/// Where a posted line's tax category came from when the line named none (spec T8): the line's product posting group,
/// its default category and the party's treatment. The effective category is the line's own category. A posted line
/// without it had its category set on the line (so do all lines posted before this existed).
/// </summary>
/// <param name="ProductGroup">The product posting group whose default was used.</param>
/// <param name="DefaultCategory">The group's default category at posting.</param>
/// <param name="Treatment">The party's VAT treatment at posting.</param>
public sealed record TaxCategoryDefault(
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string ProductGroup,
    [Label("en", "Default tax category"), Label("et", "Vaikimisi maksukategooria")] string DefaultCategory,
    [Label("en", "VAT treatment"), Label("et", "Käibemaksukohtlemine")] PartyVatTreatment Treatment);

/// <summary>
/// The party of a document as the tax category defaulter sees it (spec vat-from-item decisions 11 and 12), described by
/// the document module that owns the party, so the core never names customers or vendors.
/// </summary>
/// <param name="Treatment">The party's VAT treatment; null for a party stored before treatments existed (it has none until a person sets one).</param>
/// <param name="IsBusiness">True when the party has a registration number or a VAT number.</param>
/// <param name="TreatmentRequiredCode">The error code for a defaulted line of a party without a treatment, e.g. <c>customer.vat-treatment-required</c>.</param>
/// <param name="UpdateCommand">The contract name of the command that changes the party, e.g. <c>customer.update</c>.</param>
/// <param name="Kind">What the party is, in a message: e.g. <c>customer</c>.</param>
/// <param name="PendingTreatment">A proposed treatment awaiting a person (spec vat-treatment-person-only decision 9); never used to default a line, only to suggest <paramref name="AcceptCommand"/>.</param>
/// <param name="AcceptCommand">The contract name of the command a person accepts the proposal with, e.g. <c>customer.accept-vat-treatment</c>; null when the party has none.</param>
public sealed record TaxParty(
    PartyVatTreatment? Treatment,
    bool IsBusiness,
    string TreatmentRequiredCode,
    string UpdateCommand,
    string Kind,
    PartyVatTreatment? PendingTreatment = null,
    string? AcceptCommand = null)
{
    /// <summary>True when a registration number or a VAT number (not blank) makes the party a business (decision 12).</summary>
    /// <param name="registrationNumber">The party's registration number, or null.</param>
    /// <param name="vatNumber">The party's VAT number, or null.</param>
    public static bool Business(string? registrationNumber, string? vatNumber) =>
        !string.IsNullOrWhiteSpace(registrationNumber) || !string.IsNullOrWhiteSpace(vatNumber);
}

/// <summary>The category a document line uses, or why there is none.</summary>
/// <param name="Category">The effective category; null when <see cref="Error"/> is set.</param>
/// <param name="Default">How it was defaulted; null when the line named it (or on error).</param>
/// <param name="Error">The typed error; null when resolved.</param>
public sealed record TaxCategoryResolution(string? Category, TaxCategoryDefault? Default, TypedError? Error)
{
    /// <summary>True when a category was found.</summary>
    public bool Resolved => Error is null;
}

/// <summary>
/// The pure tax category defaulter every document module uses (sales and purchase invoices, quotes): a line's category
/// is the one it names, otherwise its product posting group's default category, switched by the party's VAT treatment
/// through the company's treatment mapping. Reads through the context, so the reads are recorded and a change of the
/// product group or mapping before commit reruns the posting.
/// </summary>
public static class TaxCategoryDefaults
{
    /// <summary>
    /// Resolves a line's tax category: <paramref name="lineCategory"/> when given (never mapped); otherwise the default
    /// of <paramref name="productGroup"/>, as is for a domestic party and through the mapping of
    /// <paramref name="treatment"/> otherwise. Errors: <see cref="FinanceErrors.TaxCategoryRequired"/> (no category and
    /// no product group), <see cref="FinanceErrors.PostingGroupNotFound"/> (the group does not exist; on
    /// <paramref name="productGroupField"/>), <see cref="FinanceErrors.TaxNoDefaultCategory"/> (the group has no
    /// default), <see cref="FinanceErrors.TaxNoTreatmentMapping"/> (no row maps it for the treatment).
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="lineCategory">The category the line names, or null.</param>
    /// <param name="productGroup">The line's product posting group, or null.</param>
    /// <param name="treatment">The party's VAT treatment.</param>
    /// <param name="direction">Sales or purchase.</param>
    /// <param name="categoryField">JSON path of the line's tax category, e.g. <c>lines[0].taxCategory</c>.</param>
    /// <param name="productGroupField">JSON path of the line's product group, e.g. <c>lines[0].productGroup</c>.</param>
    /// <param name="reads">The read context.</param>
    /// <remarks>
    /// Internal, for the finance module's own tests: it treats the party as a business with a treatment, so it skips
    /// the refusals of decisions 11 and 12. Document modules use the <see cref="TaxParty"/> overload, which applies them.
    /// </remarks>
    internal static TaxCategoryResolution Resolve(
        CompanyId company,
        string? lineCategory,
        string? productGroup,
        PartyVatTreatment treatment,
        TaxDirection direction,
        string? categoryField,
        string? productGroupField,
        IReadContext reads) =>
        Resolve(company, lineCategory, productGroup, new TaxParty(treatment, IsBusiness: true, FinanceErrors.TaxTreatmentInvalid, Rules.Name<SetTaxTreatmentMapping>(), "party"), direction, categoryField, productGroupField, reads);

    /// <summary>
    /// Resolves a line's tax category for <paramref name="party"/>: the category the line names (never mapped), else
    /// its product group's default, as is for a domestic party and through the treatment's mapping otherwise; and refuses
    /// rather than guesses (spec vat-from-item decisions 11 and 12): a defaulted line of a party without a treatment is refused
    /// with <see cref="TaxParty.TreatmentRequiredCode"/>, and a defaulted line whose category is outside the scope of
    /// tax with <see cref="FinanceErrors.TaxBusinessPartyRequired"/> when the party is not known to be a business. A
    /// category named on the line is never checked against the party.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="lineCategory">The category the line names, or null.</param>
    /// <param name="productGroup">The line's product posting group, or null.</param>
    /// <param name="party">The document's party.</param>
    /// <param name="direction">Sales or purchase.</param>
    /// <param name="categoryField">JSON path of the line's tax category, e.g. <c>lines[0].taxCategory</c>.</param>
    /// <param name="productGroupField">JSON path of the line's product group, e.g. <c>lines[0].productGroup</c>.</param>
    /// <param name="reads">The read context.</param>
    public static TaxCategoryResolution Resolve(
        CompanyId company,
        string? lineCategory,
        string? productGroup,
        TaxParty party,
        TaxDirection direction,
        string? categoryField,
        string? productGroupField,
        IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(party);
        ArgumentNullException.ThrowIfNull(reads);

        // A category on the line is final: the person or agent chose it (decision 3).
        if (!string.IsNullOrWhiteSpace(lineCategory))
        {
            return new TaxCategoryResolution(lineCategory, null, null);
        }

        if (string.IsNullOrWhiteSpace(productGroup))
        {
            return Fail(new TypedError(
                FinanceErrors.TaxCategoryRequired,
                "The line names no tax category and no product posting group to default it from.",
                categoryField,
                "tax-category-required",
                new SuggestedCommand(Rules.Name<UpdateProductPostingGroup>(), "Name the tax category on the line, or give the line a product posting group with a default tax category.")));
        }

        var group = Rules.IsCode(productGroup) ? reads.Get<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(company, productGroup)) : null;
        if (group is null)
        {
            return Fail(new TypedError(
                FinanceErrors.PostingGroupNotFound,
                $"Product posting group '{productGroup}' does not exist, so it gives the line no tax category.",
                productGroupField,
                "posting-group-exists",
                new SuggestedCommand(Rules.Name<CreateProductPostingGroup>(), "Create the product posting group with a default tax category, or name the tax category on the line.")));
        }

        if (group.DefaultTaxCategory is not { } defaultCategory)
        {
            return Fail(new TypedError(
                FinanceErrors.TaxNoDefaultCategory,
                $"Product posting group {group.Code} has no default tax category; name the category on the line or give the group a default.",
                categoryField,
                "product-group-default-category",
                new SuggestedCommand(Rules.Name<UpdateProductPostingGroup>(), $"Set a default tax category on product posting group {group.Code}.")));
        }

        // No treatment, no default (decision 11): a party stored before treatments existed is never read as domestic.
        if (party.Treatment is not { } treatment)
        {
            return Fail(new TypedError(
                party.TreatmentRequiredCode,
                $"The {party.Kind} has no VAT treatment, so the line's tax category cannot be defaulted; set the {party.Kind}'s VAT treatment or name the category on the line.",
                categoryField,
                "vat-treatment-required",
                party is { PendingTreatment: { } pending, AcceptCommand: { } accept }

                    // A proposal waits: a person accepts it (an agent cannot use the update; vat-treatment-person-only).
                    ? new SuggestedCommand(accept, $"Have a person accept the proposed {Code(pending)} VAT treatment of the {party.Kind}, or name the tax category on the line.")
                    : new SuggestedCommand(party.UpdateCommand, $"Set the {party.Kind}'s VAT treatment (domestic, eu or non-eu), or name the tax category on the line.")));
        }

        var source = new TaxCategoryDefault(group.Code, defaultCategory, treatment);
        if (treatment == PartyVatTreatment.Domestic)
        {
            return OnlyForBusiness(company, defaultCategory, party, categoryField, reads) ?? new TaxCategoryResolution(defaultCategory, source, null);
        }

        var mapping = reads.Get<TaxTreatmentMappingState>(FinanceStreams.TaxTreatmentMapping(company, treatment));
        if (mapping is not null && Map(mapping.Rows, direction, defaultCategory, group.Code) is { } effective)
        {
            return OnlyForBusiness(company, effective, party, categoryField, reads) ?? new TaxCategoryResolution(effective, source, null);
        }

        // No "keep the category" fallback: a domestic category for a foreign party would charge the wrong VAT silently.
        return Fail(new TypedError(
            FinanceErrors.TaxNoTreatmentMapping,
            $"The {Code(treatment)} VAT treatment has no mapping for {Code(direction)} lines of category {defaultCategory} (product posting group {group.Code}).",
            categoryField,
            "treatment-mapping-exists",
            new SuggestedCommand(Rules.Name<SetTaxTreatmentMapping>(), $"Map category {defaultCategory} for the {Code(treatment)} treatment, or name the tax category on the line.")));
    }

    /// <summary>
    /// The mapping rule alone (pure, no reads): the effective category of <paramref name="category"/> for a line of
    /// <paramref name="direction"/> and <paramref name="productGroup"/> under <paramref name="mapping"/>: a row naming the
    /// group wins over a row for any group; null when no row matches.
    /// </summary>
    /// <param name="mapping">The treatment's mapping rows.</param>
    /// <param name="direction">Sales or purchase.</param>
    /// <param name="category">The default category.</param>
    /// <param name="productGroup">The line's product posting group.</param>
    public static string? Map(IReadOnlyList<TaxTreatmentMappingRow> mapping, TaxDirection direction, string category, string productGroup)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        string? anyGroup = null;
        foreach (var row in mapping)
        {
            if (row is null || row.Direction != direction || !string.Equals(row.Category, category, StringComparison.Ordinal))
            {
                continue;
            }

            if (row.ProductGroup is null)
            {
                anyGroup = row.EffectiveCategory;
            }
            else if (string.Equals(row.ProductGroup, productGroup, StringComparison.Ordinal))
            {
                return row.EffectiveCategory;
            }
        }

        return anyGroup;
    }

    /// <summary>The contract code of a treatment, kebab case as in JSON: <c>domestic</c>, <c>eu</c>, <c>non-eu</c>.</summary>
    /// <param name="treatment">The treatment.</param>
    public static string Code(PartyVatTreatment treatment) => treatment switch
    {
        PartyVatTreatment.Domestic => "domestic",
        PartyVatTreatment.Eu => "eu",
        PartyVatTreatment.NonEu => "non-eu",
        _ => throw new ArgumentOutOfRangeException(nameof(treatment), treatment, "Unknown VAT treatment."),
    };

    /// <summary>
    /// The facts an explanation of a tax line adds about where its category came from (spec vat-from-item T18), from
    /// the sources of the document lines the tax line groups (null = set on the line): <c>tax.category-source</c>
    /// (<c>product-group</c>, <c>line</c> or <c>mixed</c>; source: the document's stream) and, when every line was defaulted the same way,
    /// <c>tax.product-group</c>, <c>tax.default-category</c> (source: the group's stream) and <c>tax.party-treatment</c>
    /// (source: the party's record).
    /// </summary>
    /// <param name="sources">The <see cref="TaxCategoryDefault"/> of each document line of the tax line.</param>
    /// <param name="company">The company.</param>
    /// <param name="party">The stream of the party's record.</param>
    /// <param name="document">The stream of the document whose lines these are.</param>
    public static IReadOnlyList<ExplainFact> SourceFacts(IReadOnlyList<TaxCategoryDefault?> sources, CompanyId company, StreamId party, StreamId document)
    {
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
        {
            return [];
        }

        var defaulted = sources.Count(s => s is not null);
        var source = defaulted == sources.Count ? "product-group" : defaulted == 0 ? "line" : "mixed";
        var facts = new List<ExplainFact> { Fact(TaxFacts.CategorySource, source, document) };
        if (defaulted == sources.Count && sources.Distinct().Count() == 1 && sources[0] is { } one)
        {
            var group = FinanceStreams.ProductPostingGroup(company, one.ProductGroup);
            facts.Add(Fact(TaxFacts.ProductGroup, one.ProductGroup, group));
            facts.Add(Fact(TaxFacts.DefaultCategory, one.DefaultCategory, group));
            facts.Add(Fact(TaxFacts.PartyTreatment, Code(one.Treatment), party));
        }

        return facts;
    }

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(TaxFacts), code), value, source);

    /// <summary>
    /// Decision 12 (T38): a defaulted category outside the scope of tax only for a party with a registration or VAT
    /// number. For a private person the supply may be taxable where the supplier is, so a person names the category.
    /// The rule reads the category's treatment, never its code (design rule 8).
    /// </summary>
    private static TaxCategoryResolution? OnlyForBusiness(CompanyId company, string category, TaxParty party, string? categoryField, IReadContext reads)
    {
        if (party.IsBusiness
            || !Rules.IsCode(category)
            || reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, category)) is not { Treatment: TaxTreatment.OutsideScope })
        {
            return null;
        }

        return Fail(new TypedError(
            FinanceErrors.TaxBusinessPartyRequired,
            $"The line would default to tax category {category}, outside the scope of tax, which applies only to a business; the {party.Kind} has neither a registration number nor a VAT number, so tax may apply. Name the category on the line, or add the {party.Kind}'s number if it is a business.",
            categoryField,
            "outside-scope-needs-business",
            new SuggestedCommand(party.UpdateCommand, $"Add the {party.Kind}'s registration or VAT number if it is a business; otherwise name the tax category on the line.")));
    }

    private static string Code(TaxDirection direction) => direction == TaxDirection.Sales ? "sales" : "purchase";

    private static TaxCategoryResolution Fail(TypedError error) => new(null, null, error);
}
