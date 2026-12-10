using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handler and projection of party VAT treatment mappings (spec vat-from-item T3).</summary>
internal static class TaxTreatmentMappingHandlers
{
    public static Decision Set(SetTaxTreatmentMapping c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        if (c.Treatment is not (PartyVatTreatment.Eu or PartyVatTreatment.NonEu))
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.TaxTreatmentInvalid,
                "Only a non-domestic VAT treatment has a mapping; a domestic party uses the product group's default category as it is.",
                "treatment",
                "treatment-non-domestic"));
        }

        var company = reads.Context.Company;
        var rows = c.Rows ?? [];
        var errors = new List<TypedError>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var at = string.Create(CultureInfo.InvariantCulture, $"rows[{i}]");
            if (row is null)
            {
                errors.Add(TaxHandlers.CategoryNotFound(null, at + ".category"));
                continue;
            }

            var source = CheckCategory(company, row.Category, at + ".category", reads, errors);
            if (CheckCategory(company, row.EffectiveCategory, at + ".effectiveCategory", reads, errors) is { } effective
                && EffectiveCategoryError(row.Direction, source, effective, at + ".effectiveCategory") is { } invalid)
            {
                errors.Add(invalid);
            }
            if (row.ProductGroup is not null
                && (!Rules.IsCode(row.ProductGroup) || reads.Get<ProductPostingGroupState>(FinanceStreams.ProductPostingGroup(company, row.ProductGroup)) is null))
            {
                errors.Add(new TypedError(
                    FinanceErrors.PostingGroupNotFound,
                    $"Product posting group '{row.ProductGroup}' does not exist.",
                    at + ".productGroup",
                    "posting-group-exists",
                    new SuggestedCommand(Rules.Name<CreateProductPostingGroup>(), "Create the group first, or leave the row for any group.")));
            }

            if (rows.Take(i).Any(r => r is not null && r.Direction == row.Direction && r.Category == row.Category && r.ProductGroup == row.ProductGroup))
            {
                errors.Add(new TypedError(
                    FinanceErrors.TaxMappingDuplicate,
                    $"Two rows map {row.Category} for the same direction and product group; the result would depend on row order.",
                    at,
                    "mapping-row-unique"));
            }
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.TaxTreatmentMapping(company, c.Treatment);
        var state = reads.Get<TaxTreatmentMappingState>(stream);
        if (state is not null && state.Rows.SequenceEqual(rows))
        {
            return Decision.None;
        }

        return Decision.Emit(stream, new TaxTreatmentMappingSet(c.Treatment, (state?.Version ?? 0) + 1, [.. rows]));
    }

    public static TaxTreatmentMappingState? Apply(TaxTreatmentMappingState? state, Event e) =>
        e is TaxTreatmentMappingSet s ? new TaxTreatmentMappingState(s.Treatment, s.Rows, s.Version) : state;

    /// <summary>
    /// Spec vat-from-item decision 13 (T41): a sales row must not map to a category the company self-assesses (a reverse
    /// charge with a reverse-charge payable account; one without, where the buyer self-assesses, is fine); a purchase row
    /// is checked by treatment first (amended 1 Dec, #194 item 84 and the review of #268): a normal or reverse-charge
    /// category maps only to a normal or reverse-charge one, an exempt category to an exempt, normal or reverse-charge one,
    /// and every other combination is refused whatever accounts the categories have (a taxable purchase must not escape
    /// self-assessment by mapping to exempt or zero). Exempt to exempt then needs no tax account, as a domestic exempt
    /// purchase needs none; the rule reads treatments, so codes may differ (open question 16). A normal or reverse-charge
    /// effective category needs a deductible account, or the purchase could not book its input VAT, and a reverse-charge
    /// one also its reverse-charge payable account (caught here, not on every posting). Checked only when a mapping is
    /// written: changing a category's accounts later does not recheck the mappings that use it.
    /// </summary>
    private static TypedError? EffectiveCategoryError(TaxDirection direction, TaxCategoryState? source, TaxCategoryState effective, string field)
    {
        if (direction == TaxDirection.Sales && effective.Treatment == TaxTreatment.ReverseCharge && effective.ReverseChargePayableAccount is not null)
        {
            return new TypedError(
                FinanceErrors.TaxMappingCategoryInvalid,
                $"Tax category {effective.Code} is a reverse charge the company self-assesses on its purchases; a sales line mapped to it would self-assess VAT on the company's own sale.",
                field,
                "sales-no-self-assessed-reverse-charge",
                new SuggestedCommand(Rules.Name<SetTaxTreatmentMapping>(), "Map the sales row to a category the seller uses, e.g. a zero-rated or a buyer-self-assessed reverse-charge category."));
        }

        if (direction != TaxDirection.Purchase)
        {
            return null;
        }

        if (source is not null && !PurchaseTreatmentsAllowed(source.Treatment, effective.Treatment))
        {
            return new TypedError(
                FinanceErrors.TaxMappingCategoryInvalid,
                $"A purchase row may not map tax category {source.Code} ({source.Treatment}) to {effective.Code} ({effective.Treatment}): a taxable purchase maps only to a normal or reverse-charge category, an exempt one also to an exempt category.",
                field,
                "purchase-needs-deductible-account",
                new SuggestedCommand(Rules.Name<SetTaxTreatmentMapping>(), "Map the purchase row to a category with a deductible account, e.g. a self-assessed reverse-charge category."));
        }

        if (source?.Treatment == TaxTreatment.Exempt && effective.Treatment == TaxTreatment.Exempt)
        {
            // Exempt to exempt: no input VAT to deduct and nothing self-assessed, so no tax account is needed.
            return null;
        }

        if (effective.Treatment == TaxTreatment.ReverseCharge && effective.ReverseChargePayableAccount is null)
        {
            // Caught when the mapping is written, rather than on every posting of a defaulted line.
            return new TypedError(
                FinanceErrors.TaxMappingCategoryInvalid,
                $"Tax category {effective.Code} is a reverse charge without a reverse-charge payable account, so a purchase line mapped to it could not self-assess the VAT.",
                field,
                "purchase-needs-reverse-charge-payable-account",
                new SuggestedCommand(Rules.Name<UpdateTaxCategory>(), $"Give tax category {effective.Code} its reverse-charge payable account, or map the purchase row to another category."));
        }

        if (effective.DeductibleAccount is null)
        {
            return new TypedError(
                FinanceErrors.TaxMappingCategoryInvalid,
                $"Tax category {effective.Code} has no deductible account, so a purchase line mapped to it could not book its input VAT.",
                field,
                "purchase-needs-deductible-account",
                new SuggestedCommand(Rules.Name<SetTaxTreatmentMapping>(), "Map the purchase row to a category with a deductible account, e.g. a self-assessed reverse-charge category."));
        }

        return null;
    }

    private static bool PurchaseTreatmentsAllowed(TaxTreatment source, TaxTreatment effective)
    {
        var effectiveTaxable = effective is TaxTreatment.Normal or TaxTreatment.ReverseCharge;
        return source switch
        {
            TaxTreatment.Normal or TaxTreatment.ReverseCharge => effectiveTaxable,
            TaxTreatment.Exempt => effectiveTaxable || effective == TaxTreatment.Exempt,
            _ => false,
        };
    }

    private static TaxCategoryState? CheckCategory(CompanyId company, string? category, string field, IReadContext reads, List<TypedError> errors)
    {
        var state = Rules.IsCode(category) ? reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, category!)) : null;
        if (state is null)
        {
            errors.Add(TaxHandlers.CategoryNotFound(category, field));
        }

        return state;
    }
}
