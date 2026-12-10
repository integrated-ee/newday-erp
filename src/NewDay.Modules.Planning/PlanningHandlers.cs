using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Planning;

/// <summary>
/// The handlers of the planning records (docs/specs/planning.md "Planning records (P1)"): master data with a version
/// history, saved with <see cref="Decision.Save"/>; no event, no entry. Pure.
/// </summary>
internal static class PlanningHandlers
{
    private const int MaxLeadTime = 365;
    private const int MaxBatchWindow = 90;

    public static Decision SetItemParameters(SetItemPlanningParameters c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (!CompanyExists(reads))
        {
            return Decision.Refuse(CompanyNotFound());
        }

        var errors = new List<TypedError>();
        var item = Item(company, c.ItemNo, "itemNo", reads, errors);
        if (!IsCode(c.LocationCode) || reads.Get<LocationState>(InventoryStreams.Location(company, c.LocationCode)) is null)
        {
            errors.Add(LocationNotFound(c.LocationCode, "locationCode"));
        }

        if (c.Replenishment is { } r && !Enum.IsDefined(r))
        {
            errors.Add(Invalid("replenishment", null, null));
        }

        WholeInRange(c.LeadTimeDays, MaxLeadTime, "leadTimeDays", errors);
        WholeInRange(c.BatchWindowDays, MaxBatchWindow, "batchWindowDays", errors);
        NonNegative6(c.SafetyStock, "safetyStock", errors);
        NonNegative6(c.MinimumQuantity, "minimumQuantity", errors);
        NonNegative6(c.OrderMultiple, "orderMultiple", errors);
        NonNegative6(c.NominalLength, "nominalLength", errors);
        NonNegative6(c.NominalWidth, "nominalWidth", errors);
        NonNegative6(c.RemnantLength, "remnantLength", errors);
        if (item is not null)
        {
            var length = item.LengthIsQuantity;
            var attributes = item.LotAttributes;
            Nominal(c.NominalLength is not null && !(length && attributes?.Length == true), "nominalLength", item.No, errors);
            Nominal(c.NominalWidth is not null && !(length && attributes?.Width == true), "nominalWidth", item.No, errors);
            Nominal(c.RemnantLength is not null && !length, "remnantLength", item.No, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(
            PlanningStreams.Item(company, c.ItemNo, c.LocationCode),
            new ItemPlanningParametersState(
                c.ItemNo,
                c.LocationCode,
                c.Replenishment,
                c.LeadTimeDays,
                c.SafetyStock,
                c.MinimumQuantity,
                c.OrderMultiple,
                c.BatchWindowDays,
                c.NominalLength,
                c.NominalWidth,
                c.RemnantLength,
                c.JoinDraftOrders));
    }

    public static Decision SetSourcing(SetSourcing c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (!CompanyExists(reads))
        {
            return Decision.Refuse(CompanyNotFound());
        }

        var errors = new List<TypedError>();
        Item(company, c.ItemNo, "itemNo", reads, errors);
        var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, c.VendorId));
        if (vendor is null)
        {
            errors.Add(new TypedError(
                PurchaseErrors.VendorNotFound,
                "The vendor does not exist.",
                "vendorId",
                "vendor-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateVendor))!, "Create the vendor first."),
                ErrorArgs.Of(("vendorId", c.VendorId.ToString("D")))));
        }
        else if (vendor.Blocked)
        {
            errors.Add(new TypedError(PurchaseErrors.VendorBlocked, "The vendor is blocked.", "vendorId", "vendor-not-blocked", args: ErrorArgs.Of(("vendorId", c.VendorId.ToString("D")))));
        }

        if (!CurrencyExists(company, c.Currency, reads))
        {
            errors.Add(new TypedError(
                FinanceErrors.CurrencyNotFound,
                $"Currency '{c.Currency}' does not exist.",
                "currency",
                "currency-exists",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCurrency))!, "Create the currency first."),
                ErrorArgs.Of(("currency", c.Currency))));
        }

        if (c.UnitPrice <= 0m || Decimals(c.UnitPrice) > 6)
        {
            errors.Add(Invalid("unitPrice", "0.000001", null, Name<SetSourcing>()));
        }

        WholeInRange(c.LeadTimeDays, MaxLeadTime, "leadTimeDays", errors, Name<SetSourcing>());
        NonNegative6(c.MinimumQuantity, "minimumQuantity", errors, Name<SetSourcing>());
        NonNegative6(c.OrderMultiple, "orderMultiple", errors, Name<SetSourcing>());

        var stream = PlanningStreams.Sourcing(company, c.ItemNo, c.VendorId);
        var state = IsCode(c.ItemNo) ? reads.Get<SourcingState>(stream) : null;
        if (state is { Versions.Count: > 0 } && c.ValidFrom <= state.Versions[^1].ValidFrom)
        {
            var last = Day(state.Versions[^1].ValidFrom);
            errors.Add(new TypedError(
                PlanningErrors.SourcingVersionPast,
                $"A new sourcing version starts after {last}.",
                "validFrom",
                "sourcing-version-after-last",
                new SuggestedCommand(Name<SetSourcing>(), $"Set the sourcing with a valid-from date after {last}."),
                ErrorArgs.Of(("lastValidFrom", last))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var version = new SourcingVersion(c.ValidFrom, c.UnitPrice, c.Currency, c.LeadTimeDays, c.MinimumQuantity, c.OrderMultiple, c.Blocked);
        return Decision.Save(stream, new SourcingState(c.ItemNo, c.VendorId, [.. state?.Versions ?? [], version]));
    }

    public static Decision SetCutPattern(SetCutPattern c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (!CompanyExists(reads))
        {
            return Decision.Refuse(CompanyNotFound());
        }

        var errors = new List<TypedError>();
        var item = Item(company, c.ItemNo, "itemNo", reads, errors);
        var pieces = c.Pieces ?? [];
        for (var i = 0; i < pieces.Count; i++)
        {
            var piece = pieces[i];
            if (piece is null)
            {
                errors.Add(Invalid($"pieces[{i}].itemNo", null, null, Name<SetCutPattern>()));
                continue;
            }

            if (piece.Width <= 0m || Decimals(piece.Width) > 3)
            {
                errors.Add(Invalid($"pieces[{i}].width", "0.001", null, Name<SetCutPattern>()));
            }

            if (piece.Count < 1)
            {
                errors.Add(Invalid($"pieces[{i}].count", "1", null, Name<SetCutPattern>()));
            }
        }

        if (item is null || errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The alternative's latest certified version that is not closed (the latest valid-from); the command reads no date.
        var alternative = c.Alternative ?? "";
        var bom = IsCode(alternative) ? reads.Get<BomState>(ManufacturingStreams.Bom(company, c.ItemNo, alternative)) : null;
        if (bom is null)
        {
            return Decision.Refuse(new TypedError(
                PlanningErrors.BomAlternativeUnknown,
                $"{c.ItemNo} has no BOM with alternative {alternative}.",
                "alternative",
                "pattern-alternative-exists",
                new SuggestedCommand(PlanningHandlers.Name<SaveBomVersion>(), "Save a BOM version with this alternative, or choose an existing one."),
                ErrorArgs.Of(("item", c.ItemNo), ("alternative", alternative))));
        }

        var version = bom.Versions.Where(v => v.Status == VersionStatus.Certified).OrderBy(v => v.ValidFrom).LastOrDefault();
        var inputItem = version is { Kind: BomKind.CoProduct, Lines.Count: 1 } v1 && IsCode(v1.Lines[0].ComponentItemNo)
            ? reads.Get<ItemState>(InventoryStreams.Item(company, v1.Lines[0].ComponentItemNo))
            : null;
        if (CutPatterns.InputProblem(version, inputItem) is { } reason)
        {
            return Decision.Refuse(CutPatterns.InputInvalid(reason));
        }

        if (CutPatterns.OutputProblem(version!, c.ItemNo, pieces) is { } field)
        {
            return Decision.Refuse(CutPatterns.OutputUnknown(field));
        }

        return Decision.Save(
            PlanningStreams.CutPattern(company, c.ItemNo, alternative),
            new CutPatternState(
                c.ItemNo,
                alternative,
                [.. pieces],
                c.Blocked,
                pieces.Sum(p => p.Width * p.Count),
                version!.Lines[0].QuantityPer,
                version.Lines[0].ComponentItemNo,
                version.VersionCode));
    }

    internal static bool IsCode(string? value) => FinanceCodes.IsValid(value);

    internal static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    internal static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    internal static int Decimals(decimal value)
    {
        var scaled = value;
        var decimals = 0;
        while (scaled != decimal.Truncate(scaled) && decimals < 29)
        {
            scaled *= 10;
            decimals++;
        }

        return decimals;
    }

    private static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    private static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCompany))!, "Create the company first."));

    private static bool CurrencyExists(CompanyId company, string? code, IReadContext reads)
    {
        if (!IsCode(code))
        {
            return false;
        }

        var baseCurrency = reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.BaseCurrency);
        return string.Equals(baseCurrency, code, StringComparison.Ordinal)
            || reads.Use<CurrencyState, bool>(FinanceStreams.Currency(company, code!), s => s is not null);
    }

    private static ItemState? Item(CompanyId company, string? no, string field, IReadContext reads, List<TypedError> errors)
    {
        var item = IsCode(no) ? reads.Get<ItemState>(InventoryStreams.Item(company, no!)) : null;
        if (item is null)
        {
            errors.Add(ItemNotFound(no, field));
            return null;
        }

        if (item.Blocked)
        {
            errors.Add(new TypedError(InventoryErrors.ItemBlocked, $"Item {item.No} is blocked.", field, "item-not-blocked", args: ErrorArgs.Of(("item", item.No))));
            return null;
        }

        return item;
    }

    internal static TypedError ItemNotFound(string? item, string field) => new(
        InventoryErrors.ItemNotFound,
        $"There is no item '{item}'.",
        field,
        "item-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateItem))!, "Create the item first."),
        ErrorArgs.Of(("item", item)));

    internal static TypedError LocationNotFound(string? location, string field) => new(
        InventoryErrors.LocationNotFound,
        $"There is no location '{location}'.",
        field,
        "location-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateLocation))!, "Create the location first."),
        ErrorArgs.Of(("location", location)));

    private static TypedError Invalid(string field, string? min, string? max, string? command = null) => new(
        PlanningErrors.ParameterInvalid,
        max is null ? $"{field} must be at least {min ?? "0"}, with at most 6 decimals." : $"{field} must be from {min} to {max}.",
        field,
        "planning-parameter-range",
        new SuggestedCommand(command ?? Name<SetItemPlanningParameters>(), "Correct the value and run the command again."),
        ErrorArgs.Of(("min", min), ("max", max)));

    private static void WholeInRange(int value, int max, string field, List<TypedError> errors, string? command = null)
    {
        if (value < 0 || value > max)
        {
            errors.Add(Invalid(field, "0", max.ToString(CultureInfo.InvariantCulture), command));
        }
    }

    private static void NonNegative6(decimal? value, string field, List<TypedError> errors, string? command = null)
    {
        if (value is { } v && (v < 0m || Decimals(v) > 6))
        {
            errors.Add(Invalid(field, "0", null, command));
        }
    }

    private static void Nominal(bool refused, string field, string item, List<TypedError> errors)
    {
        if (refused)
        {
            errors.Add(new TypedError(
                PlanningErrors.NominalNeedsLengthItem,
                $"{field} is only for an item whose quantity is a length and whose lots carry that dimension; {item} is not.",
                field,
                "nominal-needs-length-item",
                new SuggestedCommand(Name<UpdateItem>(), "Make the item a length item with that lot dimension, or leave the field empty."),
                ErrorArgs.Of(("item", item))));
        }
    }
}

/// <summary>The rules a cut pattern meets against a BOM version (docs/specs/planning.md "Planning records", P2): pure.</summary>
internal static class CutPatterns
{
    /// <summary>The reason the version's input does not suit a pattern (<c>kind</c>, <c>inputs</c>, <c>not-length</c>, <c>no-width</c>), or null.</summary>
    public static string? InputProblem(BomVersionState? version, ItemState? input)
    {
        if (version is not { Kind: BomKind.CoProduct })
        {
            return "kind";
        }

        if (version.Lines.Count != 1)
        {
            return "inputs";
        }

        if (input is null || !input.LengthIsQuantity || input.Tracking != ItemTracking.Lot)
        {
            return "not-length";
        }

        return input.LotAttributes?.Width == true ? null : "no-width";
    }

    /// <summary>The field of the first piece that is not an output of the version (<c>pieces[i].itemNo</c>), <c>itemNo</c> when the planned item is no piece, or null.</summary>
    public static string? OutputProblem(BomVersionState version, string itemNo, IReadOnlyList<CutPatternPiece> pieces)
    {
        for (var i = 0; i < pieces.Count; i++)
        {
            if (!version.Outputs.Any(o => string.Equals(o.ItemNo, pieces[i].ItemNo, StringComparison.Ordinal)))
            {
                return $"pieces[{i}].itemNo";
            }
        }

        return pieces.Any(p => string.Equals(p.ItemNo, itemNo, StringComparison.Ordinal)) ? null : "itemNo";
    }

    /// <summary>True when <paramref name="pattern"/> can be cut on <paramref name="version"/> (the same three rules, the same input item, erratum PE26, and the planned item's pieces per batch equal to its output per batch, erratum PE32).</summary>
    public static bool Matches(CutPatternState pattern, BomVersionState? version, ItemState? input) =>
        version is not null
        && InputProblem(version, input) is null
        && string.Equals(version.Lines[0].ComponentItemNo, pattern.InputItemNo, StringComparison.Ordinal)
        && OutputProblem(version, pattern.ItemNo, pattern.Pieces) is null
        && pattern.Pieces.Where(p => string.Equals(p.ItemNo, pattern.ItemNo, StringComparison.Ordinal)).Sum(p => (decimal)p.Count)
            == version.Outputs.Where(o => string.Equals(o.ItemNo, pattern.ItemNo, StringComparison.Ordinal)).Sum(o => o.QuantityPerBatch);

    public static TypedError InputInvalid(string reason) => new(
        PlanningErrors.PatternInputInvalid,
        $"A cutting pattern needs a co-product BOM with one input, a lot-tracked length item with width ({reason}).",
        "alternative",
        "pattern-one-length-input-with-width",
        new SuggestedCommand(PlanningHandlers.Name<SaveBomVersion>(), "Save and certify a BOM version with one such input."),
        ErrorArgs.Of(("reason", reason)));

    public static TypedError OutputUnknown(string field) => new(
        PlanningErrors.PatternOutputUnknown,
        field == "itemNo" ? "The planned item must be one of the pieces." : "A piece is not an output of the BOM version.",
        field,
        "pattern-pieces-are-outputs",
        new SuggestedCommand(PlanningHandlers.Name<SaveBomVersion>(), "Save a BOM version with that output, or remove the piece."));
}
