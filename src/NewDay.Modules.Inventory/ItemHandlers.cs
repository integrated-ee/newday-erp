using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Handlers of items: a versioned master-data record (ADR 0006). The unit, product group, tracking and costing method
/// lock once <c>inventory.item-moved</c> has the item; <c>item.update</c> reads that row with a version read, so an
/// update and the item's first movement cannot both win (INV84).
/// </summary>
internal static class ItemHandlers
{
    private const int MaxDescription = 100;
    private const int MaxUnit = 10;

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> of an item when the restored version has another costing
    /// method (<c>item.restore-costing-method</c>, field <c>record</c>; manufacturing re-review ruling R6b): a restore
    /// would skip <c>item.update</c>'s checks (the lock after movements, specific needs tracking, the production graph's
    /// guards). A restore that keeps the method still commits.
    /// </summary>
    internal sealed class GenericRestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            if (command.Record is not { } record || !record.StartsWith(InventoryStreams.ItemCategory + "/", StringComparison.Ordinal) || command.Version < 1)
            {
                return [];
            }

            StreamId stream;
            try
            {
                stream = StreamId.Parse(record);
            }
            catch (Exception e) when (e is FormatException or ArgumentException)
            {
                return []; // The kernel refuses a malformed record.
            }

            if (reads.Get<ItemState>(stream) is not { } current || reads.GetVersion<ItemState>(stream, command.Version) is not { } restored
                || restored.CostingMethod == current.CostingMethod)
            {
                return [];
            }

            return
            [
                new TypedError(
                    InventoryErrors.ItemRestoreCostingMethod,
                    $"Restoring item {current.No} would change its costing method from {InventoryRules.Wire(current.CostingMethod)} to {InventoryRules.Wire(restored.CostingMethod)}; change the method with item.update.",
                    "record",
                    "costing-method-changed-by-update",
                    new SuggestedCommand(InventoryRules.Name<UpdateItem>(), "Change the item's costing method with its own command."),
                    ErrorArgs.Of(("item", current.No), ("from", InventoryRules.Wire(current.CostingMethod)), ("to", InventoryRules.Wire(restored.CostingMethod)))),
            ];
        }
    }

    public static Decision Create(CreateItem c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!InventoryRules.IsCode(c.No))
        {
            errors.Add(new TypedError(InventoryErrors.ItemNoInvalid, $"'{c.No}' is not a valid item number.", "no", "item-no-format"));
        }

        CheckDescription(c.Description, errors);
        CheckUnit(c.Unit, errors);
        if (!InventoryRules.ProductGroupExists(company, c.ProductGroup, reads))
        {
            errors.Add(InventoryRules.ProductGroupNotFound(c.ProductGroup, "productGroup"));
        }

        CheckTracking(c.Tracking, errors);
        CheckCostingMethod(c.CostingMethod, c.Tracking, errors);
        CheckLotAttributes(c.LotAttributes, c.Tracking, errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = InventoryStreams.Item(company, c.No);
        if (reads.Get<ItemState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                InventoryErrors.ItemNoTaken,
                $"Item {c.No} already exists.",
                "no",
                "item-no-unique",
                new SuggestedCommand(InventoryRules.Name<UpdateItem>(), "Change the existing item instead."),
                ErrorArgs.Of(("no", c.No))));
        }

        return Decision.Save(stream, new ItemState(c.No, c.Description.Trim(), c.Unit, c.ProductGroup, c.Tracking, c.CostingMethod, c.Blocked)
        {
            LotAttributes = ItemLotAttributes.Of(c.LotAttributes),
            LengthIsQuantity = c.LengthIsQuantity,
            DefaultBomAlternative = string.IsNullOrWhiteSpace(c.DefaultBomAlternative) ? null : c.DefaultBomAlternative.Trim(),
        });
    }

    public static Decision Update(UpdateItem c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = InventoryRules.IsCode(c.No) ? InventoryStreams.Item(company, c.No) : (StreamId?)null;
        var state = stream is { } s ? reads.Get<ItemState>(s) : null;
        if (state is null)
        {
            return Decision.Refuse(InventoryRules.ItemNotFound(c.No, "no"));
        }

        var errors = new List<TypedError>();
        if (c.Description is not null)
        {
            CheckDescription(c.Description, errors);
        }

        if (c.Unit is not null)
        {
            CheckUnit(c.Unit, errors);
        }

        if (c.ProductGroup is not null && !InventoryRules.ProductGroupExists(company, c.ProductGroup, reads))
        {
            errors.Add(InventoryRules.ProductGroupNotFound(c.ProductGroup, "productGroup"));
        }

        if (c.Tracking is { } tracking)
        {
            CheckTracking(tracking, errors);
        }

        // The method check runs first (INV4): in part A a fifo change is refused as not available, never as locked.
        if (c.CostingMethod is { } method)
        {
            CheckCostingMethod(method, c.Tracking ?? state.Tracking, errors);
        }
        else if (c.Tracking is { } newTracking && state.CostingMethod == CostingMethod.Specific)
        {
            CheckCostingMethod(state.CostingMethod, newTracking, errors);
        }

        if (c.LotAttributes is not null)
        {
            CheckLotAttributes(c.LotAttributes, c.Tracking ?? state.Tracking, errors);
        }
        else if (c.Tracking is { } lotTracking && state.LotAttributes is not null)
        {
            CheckLotAttributes([LotAttribute.Width], lotTracking, errors);
        }

        var changesLocked = (c.Unit is { } unit && unit != state.Unit)
            || (c.ProductGroup is { } group && group != state.ProductGroup)
            || (c.Tracking is { } t && t != state.Tracking)
            || (c.CostingMethod is { } m && m != state.CostingMethod && !errors.Any(e => e.Field == "costingMethod"));
        if (changesLocked && reads.Get<ItemMovedRow>(InventoryStreams.ItemMoved(company, state.No)) is not null)
        {
            void Lock(string field) => errors.Add(new TypedError(
                InventoryErrors.ItemLockedAfterMovements,
                $"Item {state.No} has stock movements, so its {field} can no longer change.",
                field,
                "item-locked-after-movements"));

            if (c.Unit is { } u && u != state.Unit && !errors.Any(e => e.Field == "unit"))
            {
                Lock("unit");
            }

            if (c.ProductGroup is { } g && g != state.ProductGroup && !errors.Any(e => e.Field == "productGroup"))
            {
                Lock("productGroup");
            }

            if (c.Tracking is { } tr && tr != state.Tracking && !errors.Any(e => e.Field == "tracking"))
            {
                Lock("tracking");
            }

            if (c.CostingMethod is { } cm && cm != state.CostingMethod && !errors.Any(e => e.Field == "costingMethod"))
            {
                Lock("costingMethod");
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(stream!.Value, state with
        {
            Description = c.Description?.Trim() ?? state.Description,
            Unit = c.Unit ?? state.Unit,
            ProductGroup = c.ProductGroup ?? state.ProductGroup,
            Tracking = c.Tracking ?? state.Tracking,
            CostingMethod = c.CostingMethod ?? state.CostingMethod,
            Blocked = c.Blocked ?? state.Blocked,
            LotAttributes = c.LotAttributes is null ? state.LotAttributes : ItemLotAttributes.Of(c.LotAttributes),
            DefaultBomAlternative = c.DefaultBomAlternative is null ? state.DefaultBomAlternative : (string.IsNullOrWhiteSpace(c.DefaultBomAlternative) ? null : c.DefaultBomAlternative.Trim()),
        });
    }

    /// <summary>Lot attributes only for an item tracked by lot (manufacturing I-M7).</summary>
    private static void CheckLotAttributes(IReadOnlyList<LotAttribute>? attributes, ItemTracking tracking, List<TypedError> errors)
    {
        if (attributes is { Count: > 0 } && tracking != ItemTracking.Lot)
        {
            errors.Add(new TypedError(
                InventoryErrors.ItemLotAttributesNeedLots,
                "Lot attributes need an item tracked by lot.",
                "lotAttributes",
                "lot-attributes-need-lots",
                args: ErrorArgs.Of(("tracking", InventoryRules.Wire(tracking)))));
        }
        else if (attributes is not null && attributes.Any(a => !Enum.IsDefined(a)))
        {
            errors.Add(new TypedError(InventoryErrors.LotAttributesInvalid, "A lot attribute is width, thickness, length or weight.", "lotAttributes", "lot-attribute-known"));
        }
    }

    private static void CheckDescription(string? description, List<TypedError> errors)
    {
        if (string.IsNullOrWhiteSpace(description) || description.Trim().Length > MaxDescription)
        {
            errors.Add(new TypedError(InventoryErrors.ItemDescriptionRequired, "The item needs a description of at most 100 characters.", "description", "item-description-required"));
        }
    }

    private static void CheckUnit(string? unit, List<TypedError> errors)
    {
        if (!InventoryRules.IsCode(unit, MaxUnit))
        {
            errors.Add(new TypedError(InventoryErrors.ItemUnitInvalid, $"'{unit}' is not a valid unit.", "unit", "item-unit-format"));
        }
    }

    private static void CheckTracking(ItemTracking tracking, List<TypedError> errors)
    {
        if (tracking is not (ItemTracking.None or ItemTracking.Lot or ItemTracking.Serial))
        {
            errors.Add(new TypedError(InventoryErrors.ItemTrackingNotAvailable, $"Tracking {InventoryRules.Wire(tracking)} is not available yet.", "tracking", "item-tracking-available"));
        }
    }

    /// <summary>
    /// Every method is available since manufacturing M1 (docs/specs/manufacturing.md, MF25): average, FIFO, standard, and
    /// specific for an item tracked by lot or serial number only.
    /// </summary>
    private static void CheckCostingMethod(CostingMethod method, ItemTracking tracking, List<TypedError> errors)
    {
        if (!Enum.IsDefined(method))
        {
            var wire = method.ToString();
            errors.Add(new TypedError(
                InventoryErrors.ItemCostingMethodNotAvailable,
                $"The costing method {wire} is not available.",
                "costingMethod",
                "item-costing-method-available",
                args: ErrorArgs.Of(("method", wire))));
            return;
        }

        if (method == CostingMethod.Specific && tracking is not (ItemTracking.Lot or ItemTracking.Serial))
        {
            errors.Add(new TypedError(
                InventoryErrors.ItemSpecificNeedsTracking,
                "Specific costing needs an item tracked by lot or serial number.",
                "costingMethod",
                "specific-needs-tracking",
                args: ErrorArgs.Of(("tracking", InventoryRules.Wire(tracking)))));
        }
    }
}
