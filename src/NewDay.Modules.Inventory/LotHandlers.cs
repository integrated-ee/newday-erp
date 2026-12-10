using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Lot attributes (docs/specs/manufacturing.md, "Lot dimensions", I-M7): <c>lot.correct-attributes</c> corrects a lot's
/// measured attributes as received. It writes no entry and changes no value: the correction is an event on the lot's
/// correction stream, which the lot row folds as its next version.
/// </summary>
internal static class LotHandlers
{
    /// <summary>The correction stream's fold: the latest attributes and how many corrections.</summary>
    public static LotCorrectionState? CorrectionFold(LotCorrectionState? state, Event e) => e is LotAttributesCorrected c
        ? new LotCorrectionState(c.ItemNo, c.Lot, c.Attributes, (state?.Corrections ?? 0) + 1)
        : state;

    public static Decision Correct(CorrectLotAttributes c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var item = InventoryRules.Item(company, c.ItemNo, reads);
        if (item is null)
        {
            return Decision.Refuse(InventoryRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        var lot = string.IsNullOrWhiteSpace(c.Lot) ? null : reads.Get<StockLotState>(InventoryStreams.Lot(company, item.No, c.Lot));
        if (lot is null)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.LotNotFound,
                $"Item {item.No} has no lot {c.Lot}.",
                "lot",
                "lot-exists",
                args: ErrorArgs.Of(("item", item.No), ("lot", c.Lot))));
        }

        var errors = new List<TypedError>();
        if (c.Attributes is null)
        {
            errors.Add(new TypedError(InventoryErrors.LotAttributesRequired, "The correction states the lot's attributes.", "attributes", "new-lot-states-attributes", args: ErrorArgs.Of(("missing", "attributes"))));
        }
        else if (StockPosting.CheckLotAttributes(c.Attributes, "attributes", errors) && item.LotAttributes is { } required)
        {
            var missing = Enum.GetValues<LotAttribute>().Where(a => required.Has(a) && StockPosting.Attribute(c.Attributes, a) is null).Select(StockPosting.Wire).ToArray();
            if (missing.Length > 0)
            {
                errors.Add(new TypedError(
                    InventoryErrors.LotAttributesRequired,
                    $"The correction states {string.Join(", ", missing)}.",
                    "attributes",
                    "new-lot-states-attributes",
                    args: ErrorArgs.Of(("missing", string.Join(",", missing)), ("item", item.No))));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Emit(InventoryStreams.LotCorrection(company, item.No, lot.Lot), new LotAttributesCorrected(item.No, lot.Lot, c.Attributes!));
    }
}
