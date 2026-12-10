using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The standard cost commands (docs/specs/manufacturing.md §3 and §4, I-M1 to I-M3): cost versions, the hand-set entry
/// of an item in a version, and the activation that makes an entry the item's value standard and revalues every stock
/// stream of the item to round(Q × s) (series <c>SV</c>). Pure.
/// </summary>
internal static class StandardCostHandlers
{
    private const int MaxDescription = 100;

    public static Decision CreateVersion(CreateCostVersion c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!InventoryRules.IsCode(c.Code))
        {
            errors.Add(new TypedError(StandardCostErrors.VersionCodeInvalid, $"'{c.Code}' is not a valid cost version code.", "code", "cost-version-code-format"));
        }

        if (string.IsNullOrWhiteSpace(c.Description) || c.Description.Trim().Length > MaxDescription)
        {
            errors.Add(new TypedError(StandardCostErrors.DescriptionRequired, "The cost version needs a description of at most 100 characters.", "description", "cost-version-description-required"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = StandardCostStreams.CostVersion(reads.Context.Company, c.Code);
        if (reads.Get<CostVersionState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(StandardCostErrors.VersionExists, $"Cost version {c.Code} already exists.", "code", "cost-version-code-unique", args: ErrorArgs.Of(("version", c.Code))));
        }

        return Decision.Emit(stream, new CostVersionCreated(c.Code, c.Description.Trim(), c.EffectiveDate));
    }

    public static Decision Set(SetStandardCost c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (StandardCosts.Version(company, c.VersionCode, reads) is null)
        {
            errors.Add(VersionNotFound(c.VersionCode, "versionCode"));
        }

        if (InventoryRules.Item(company, c.ItemNo, reads) is null)
        {
            errors.Add(InventoryRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        CheckElements(c.Elements, "elements", errors);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var state = StandardCosts.State(company, c.ItemNo, reads);
        if (state?.ActiveVersion == c.VersionCode)
        {
            return Decision.Refuse(VersionActive(c.ItemNo, c.VersionCode));
        }

        return Decision.Emit(StandardCostStreams.StandardCost(company, c.ItemNo), new StandardCostSet(c.ItemNo, c.VersionCode, StandardCosts.Round(c.Elements)));
    }

    public static Decision Activate(ActivateStandardCost c, IReadContext reads) => StockPosting.ActivateStandard(c, reads);

    /// <summary>The refusal of a version the item has active.</summary>
    internal static TypedError VersionActive(string item, string version) => new(
        StandardCostErrors.VersionActive,
        $"{version} is the active standard of {item}; its entry cannot change.",
        "versionCode",
        "active-entry-immutable",
        new SuggestedCommand(InventoryRules.Name<CreateCostVersion>(), "Create a new cost version for the changed standard."),
        ErrorArgs.Of(("item", item), ("version", version)));

    /// <summary>The refusal of an unknown cost version.</summary>
    internal static TypedError VersionNotFound(string version, string field) => new(
        StandardCostErrors.VersionNotFound,
        $"There is no cost version '{version}'.",
        field,
        "cost-version-exists",
        new SuggestedCommand(InventoryRules.Name<CreateCostVersion>(), "Create the cost version first."),
        ErrorArgs.Of(("version", version)));

    private static void CheckElements(CostElements? elements, string field, List<TypedError> errors)
    {
        if (elements is null)
        {
            errors.Add(new TypedError(StandardCostErrors.ElementsInvalid, "The cost elements are required.", field, "cost-elements-format"));
            return;
        }

        foreach (var (name, value) in new[]
        {
            ("material", elements.Material), ("materialOverhead", elements.MaterialOverhead), ("labour", elements.Labour),
            ("machine", elements.Machine), ("manufacturingOverhead", elements.ManufacturingOverhead), ("subcontracting", elements.Subcontracting),
        })
        {
            if (value < 0 || InventoryRules.Decimals(value) > StandardCosts.ElementDecimals)
            {
                errors.Add(new TypedError(StandardCostErrors.ElementsInvalid, "A cost element must be at least 0 with at most 6 decimals.", field + "." + name, "cost-elements-format"));
            }
        }
    }

    // --- folds -------------------------------------------------------------------------------------------------------

    public static CostVersionState? CostVersion(CostVersionState? state, Event e) =>
        e is CostVersionCreated created ? new CostVersionState(created.Code, created.Description, created.EffectiveDate) : state;

    public static StandardCostState? StandardCost(StandardCostState? state, Event e) => e switch
    {
        StandardCostSet set => Upsert(state, set.ItemNo, new StandardCostEntry(set.VersionCode, set.Elements, set.Elements, StandardCostSource.Set, null)),
        StandardCostRolledUp rolled => Upsert(state, rolled.ItemNo, new StandardCostEntry(rolled.VersionCode, rolled.Elements, rolled.RolledUp, StandardCostSource.RollUp, rolled.Sheet)),
        StandardCostActivated activated => (state ?? new StandardCostState(activated.ItemNo, [], null, null)) with { ActiveVersion = activated.VersionCode, ActiveFrom = activated.PostingDate },
        _ => state,
    };

    private static StandardCostState Upsert(StandardCostState? state, string item, StandardCostEntry entry)
    {
        var entries = (state?.Entries ?? []).ToList();
        var index = entries.FindIndex(e => e.VersionCode == entry.VersionCode);
        if (index < 0)
        {
            entries.Add(entry);
        }
        else
        {
            entries[index] = entry;
        }

        return (state ?? new StandardCostState(item, [], null, null)) with { Entries = entries };
    }

    internal static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
