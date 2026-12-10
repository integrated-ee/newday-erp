using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// BOMs and routings with versions (docs/specs/manufacturing.md §2, MF10–MF16): a version is saved as a draft (replaced
/// while it is one), certified (immutable and usable) and closed (no longer used). Certifying or closing a BOM version
/// updates the production graph (<see cref="ProductionGraph"/>). Pure.
/// </summary>
internal static class BomHandlers
{
    private const decimal MaxScrap = 100m;
    private const int ScrapDecimals = 2;
    private const int MaxOperationNo = 9999;

    // --- BOMs ----------------------------------------------------------------------------------------------------------

    public static Decision SaveBomVersion(SaveBomVersion c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (ManufacturingRules.Item(company, c.ItemNo, reads) is null)
        {
            errors.Add(ManufacturingRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        CheckVersionCode(c.VersionCode, errors);
        var lines = c.Lines ?? [];
        if (lines.Count == 0)
        {
            errors.Add(new TypedError(ManufacturingErrors.BomLinesRequired, "A BOM version needs at least one line.", "lines", "bom-lines-required"));
        }

        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (ManufacturingRules.Item(company, line.ComponentItemNo, reads) is null)
            {
                errors.Add(ManufacturingRules.ItemNotFound(line.ComponentItemNo, ManufacturingRules.At("lines", i, "componentItemNo")));
            }

            if (!ManufacturingRules.Positive6(line.QuantityPer))
            {
                errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "The quantity must be above 0 with at most 6 decimals.", ManufacturingRules.At("lines", i, "quantityPer"), "bom-quantity-format"));
            }

            if (line.ScrapPercent < 0 || line.ScrapPercent > MaxScrap || ManufacturingRules.Decimals(line.ScrapPercent) > ScrapDecimals)
            {
                errors.Add(new TypedError(ManufacturingErrors.BomScrapInvalid, "The scrap percentage must be 0–100 with at most 2 decimals.", ManufacturingRules.At("lines", i, "scrapPercent"), "bom-scrap-format"));
            }

            if (line.LocationCode is { } location && !(ManufacturingRules.IsCode(location) && reads.Use<LocationState, bool>(InventoryStreams.Location(company, location), l => l is not null)))
            {
                errors.Add(new TypedError(InventoryErrors.LocationNotFound, $"There is no location '{location}'.", ManufacturingRules.At("lines", i, "locationCode"), "location-exists", args: ErrorArgs.Of(("location", location))));
            }
        }

        if (c.ProvisionalUnitCost is { } provisional && !ManufacturingRules.NonNegative6(provisional))
        {
            errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "The provisional unit cost must be at least 0 with at most 6 decimals.", "provisionalUnitCost", "provisional-cost-format"));
        }

        if (c.Alternative is { } alternative && !ManufacturingRules.IsCode(alternative))
        {
            errors.Add(new TypedError(ManufacturingErrors.VersionCodeInvalid, $"'{alternative}' is not a valid BOM alternative.", "alternative", "bom-alternative-format"));
        }

        var outputs = c.Outputs ?? [];
        if (c.Kind == BomKind.CoProduct)
        {
            CheckOutputs(company, c.ItemNo, lines, outputs, reads, errors);
            CheckAllocation(c.Allocation, outputs, errors);
        }
        else if (c.Allocation is not null)
        {
            errors.Add(new TypedError(ManufacturingErrors.BomPrimaryOutput, "Only a co-product BOM has an allocation.", "allocation", "allocation-on-co-product-only"));
        }
        else if (outputs.Count > 0)
        {
            errors.Add(new TypedError(ManufacturingErrors.BomPrimaryOutput, "Only a co-product BOM lists outputs.", "outputs", "outputs-on-co-product-only"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = ManufacturingStreams.Bom(company, c.ItemNo, AlternativeOf(c.Alternative));
        var state = reads.Get<BomState>(stream);
        if (state?.Versions.FirstOrDefault(v => v.VersionCode == c.VersionCode) is { Status: not VersionStatus.Draft })
        {
            return Decision.Refuse(BomCertified(c.ItemNo, c.VersionCode));
        }

        return Decision.Emit(stream, new BomVersionSaved(c.ItemNo, c.VersionCode, c.ValidFrom, c.Kind, [.. lines], c.Kind == BomKind.CoProduct ? [.. outputs] : [], c.OverOutputTolerancePercent)
        {
            Alternative = c.Alternative is null ? null : AlternativeOf(c.Alternative),
            Allocation = c.Kind == BomKind.CoProduct ? c.Allocation : null,
            ProvisionalUnitCost = c.ProvisionalUnitCost,
        });
    }

    /// <summary>The BOM alternative a command names; null and blank mean <c>1</c> (erratum E25).</summary>
    internal static string AlternativeOf(string? alternative) => string.IsNullOrWhiteSpace(alternative) ? "1" : alternative.Trim();

    /// <summary>A co-product BOM's allocation (M3): the price list's prices are at least 0 and name outputs of the BOM; weights likewise.</summary>
    internal static void CheckAllocation(BomAllocation? allocation, IReadOnlyList<BomOutput> outputs, List<TypedError> errors)
    {
        if (allocation is null)
        {
            return;
        }

        var items = outputs.Select(o => o.ItemNo).ToHashSet(StringComparer.Ordinal);
        var lists = allocation.PriceList ?? [];
        for (var i = 0; i < lists.Count; i++)
        {
            for (var j = 0; j < lists[i].Prices.Count; j++)
            {
                var price = lists[i].Prices[j];
                if (!items.Contains(price.ItemNo) || !ManufacturingRules.NonNegative6(price.Price))
                {
                    errors.Add(new TypedError(
                        ManufacturingErrors.BomQuantityInvalid,
                        "A price list names an output of the BOM with a price of at least 0 and at most 6 decimals.",
                        $"allocation.priceList[{i}].prices[{j}]",
                        "allocation-price-format"));
                }
            }
        }

        if (allocation.Method == AllocationMethod.SalesValue && lists.Count == 0)
        {
            errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "Sales value allocation needs a price list.", "allocation.priceList", "sales-value-price-list"));
        }

        var weights = allocation.Weights ?? [];
        for (var i = 0; i < weights.Count; i++)
        {
            if (!items.Contains(weights[i].ItemNo) || !ManufacturingRules.NonNegative6(weights[i].Weight))
            {
                errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "A weight names an output of the BOM and is at least 0 with at most 6 decimals.", $"allocation.weights[{i}]", "allocation-weight-format"));
            }
        }
    }

    private static void CheckOutputs(CompanyId company, string itemNo, IReadOnlyList<BomLine> lines, IReadOnlyList<BomOutput> outputs, IReadContext reads, List<TypedError> errors)
    {
        if (outputs.Count == 0 || outputs[0].ItemNo != itemNo)
        {
            errors.Add(new TypedError(ManufacturingErrors.BomPrimaryOutput, "The first output of a co-product BOM is the BOM's own item.", "outputs[0].itemNo", "primary-output-is-item"));
        }

        var inputs = lines.Select(l => l.ComponentItemNo).ToHashSet(StringComparer.Ordinal);
        for (var i = 0; i < outputs.Count; i++)
        {
            var output = outputs[i];
            if (i > 0 && ManufacturingRules.Item(company, output.ItemNo, reads) is null)
            {
                errors.Add(ManufacturingRules.ItemNotFound(output.ItemNo, ManufacturingRules.At("outputs", i, "itemNo")));
            }

            if (!ManufacturingRules.Positive6(output.QuantityPerBatch))
            {
                errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "The quantity must be above 0 with at most 6 decimals.", ManufacturingRules.At("outputs", i, "quantityPerBatch"), "bom-quantity-format"));
            }

            if (output.Weight is { } weight && !ManufacturingRules.NonNegative6(weight))
            {
                errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "The weight must be at least 0 with at most 6 decimals.", ManufacturingRules.At("outputs", i, "weight"), "bom-weight-format"));
            }

            if (output.ProvisionalUnitCost is { } provisional && !ManufacturingRules.NonNegative6(provisional))
            {
                errors.Add(new TypedError(ManufacturingErrors.BomQuantityInvalid, "The provisional unit cost must be at least 0 with at most 6 decimals.", ManufacturingRules.At("outputs", i, "provisionalUnitCost"), "provisional-cost-format"));
            }

            switch (output.Role)
            {
                case BomOutputRole.Returned when output.ReturnsComponent is null || !inputs.Contains(output.ReturnsComponent):
                    errors.Add(new TypedError(
                        ManufacturingErrors.BomReturnedComponentInvalid,
                        "A returned output gives back one of the BOM's input items.",
                        ManufacturingRules.At("outputs", i, "returnsComponent"),
                        "returned-output-of-an-input"));
                    break;
                case BomOutputRole.ByProduct when output.FixedValue is not { } value || !ManufacturingRules.NonNegative6(value):
                    errors.Add(new TypedError(ManufacturingErrors.BomFixedValueRequired, "Every by-product has a fixed value of at least 0.", ManufacturingRules.At("outputs", i, "fixedValue"), "by-product-fixed-value"));
                    break;
            }
        }

        if (!outputs.Any(o => o.Role == BomOutputRole.CoProduct && (o.Weight ?? 1m) > 0))
        {
            errors.Add(new TypedError(ManufacturingErrors.BomNoCoProduct, "A co-product BOM needs at least one co-product with a weight above 0.", "outputs", "co-product-weighted"));
        }
    }

    public static Decision CertifyBomVersion(CertifyBomVersion c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var (stream, state, version) = BomVersion(company, c.ItemNo, AlternativeOf(c.Alternative), c.VersionCode, reads);
        if (version is null)
        {
            return Decision.Refuse(BomNotFound(c.ItemNo, c.VersionCode));
        }

        if (version.Status != VersionStatus.Draft)
        {
            return Decision.Refuse(BomCertified(c.ItemNo, c.VersionCode));
        }

        var errors = new List<TypedError>();
        for (var i = 0; i < version.Lines.Count; i++)
        {
            if (ManufacturingRules.Item(company, version.Lines[i].ComponentItemNo, reads) is { Blocked: true } blocked)
            {
                errors.Add(new TypedError(
                    InventoryErrors.ItemBlocked,
                    $"Item {blocked.No} is blocked.",
                    ManufacturingRules.At("lines", i, "componentItemNo"),
                    "component-not-blocked",
                    args: ErrorArgs.Of(("item", blocked.No))));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var certified = new BomVersionCertified(c.ItemNo, c.VersionCode, reads.Context.Actor.Id);
        var graph = ProductionGraph.Add(company, Edges(c.ItemNo, version), version.ValidFrom, reads);
        if (graph.Cycle is { } cycle)
        {
            // The line naming the item that may not join the cycle, else the first line into it.
            var line = version.Lines.Select((l, i) => (l, i)).FirstOrDefault(x => x.l.ComponentItemNo == cycle.Item, (default!, -1)).i is var own and >= 0
                ? own
                : version.Lines.Select((l, i) => (l, i)).FirstOrDefault(x => cycle.Members.Contains(x.l.ComponentItemNo)).i;
            return Decision.Refuse(new TypedError(
                ManufacturingErrors.BomCycleMethod,
                $"{cycle.Item} would be part of a production cycle ({cycle.Path}); only items with average cost can be.",
                ManufacturingRules.At("lines", line, "componentItemNo"),
                "cycle-members-average",
                args: ErrorArgs.Of(("item", cycle.Item), ("path", cycle.Path))));
        }

        return WhereUsed(company, c.ItemNo, version, true, graph.Save(Decision.Emit(stream, certified)));
    }

    public static Decision CloseBomVersion(CloseBomVersion c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var (stream, state, version) = BomVersion(company, c.ItemNo, AlternativeOf(c.Alternative), c.VersionCode, reads);
        if (version is null)
        {
            return Decision.Refuse(BomNotFound(c.ItemNo, c.VersionCode));
        }

        if (version.Status != VersionStatus.Certified)
        {
            return Decision.Refuse(StatusInvalid(c.VersionCode, version.Status));
        }

        // Graph edges are append-only (review ruling R2): closing a version leaves the graph as it is.
        var closed = new BomVersionClosed(c.ItemNo, c.VersionCode);
        return WhereUsed(company, c.ItemNo, version, false, Decision.Emit(stream, closed));
    }

    /// <summary>Saves the where-used record of each component of the version (certified, or no longer when closed).</summary>
    private static Decision WhereUsed(CompanyId company, string itemNo, BomVersionState version, bool certified, Decision decision)
    {
        foreach (var component in version.Lines.GroupBy(l => l.ComponentItemNo, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            decision = decision.AndSave(
                ManufacturingStreams.WhereUsed(company, component.Key, itemNo, version.VersionCode),
                new BomWhereUsedState(component.Key, itemNo, version.VersionCode, component.Sum(l => l.QuantityPer), certified));
        }

        return decision;
    }

    /// <summary>
    /// The made-from edges of a version (§2, review ruling R3): a standard BOM's item is made from every component; in a
    /// co-product BOM every co-product is made from every input, a returned output only from the component it returns, and
    /// a by-product from nothing (its value does not depend on cost).
    /// </summary>
    internal static IReadOnlyList<(string Item, IReadOnlyList<string> From)> Edges(string itemNo, BomVersionState version)
    {
        IReadOnlyList<string> inputs = [.. version.Lines.Select(l => l.ComponentItemNo).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
        if (version.Kind != BomKind.CoProduct)
        {
            return [(itemNo, inputs)];
        }

        var edges = new List<(string, IReadOnlyList<string>)>();
        foreach (var output in version.Outputs)
        {
            switch (output.Role)
            {
                case BomOutputRole.CoProduct:
                    edges.Add((output.ItemNo, inputs));
                    break;
                case BomOutputRole.Returned when output.ReturnsComponent is { } returned:
                    edges.Add((output.ItemNo, [returned]));
                    break;
            }
        }

        return edges;
    }

    /// <summary>The certified version used on a date: the latest valid-from on or before it; null when there is none.</summary>
    internal static BomVersionState? Used(BomState? state, DateOnly date) =>
        state?.Versions.Where(v => v.Status == VersionStatus.Certified && v.ValidFrom <= date).OrderByDescending(v => v.ValidFrom).FirstOrDefault();

    private static (StreamId Stream, BomState? State, BomVersionState? Version) BomVersion(CompanyId company, string itemNo, string alternative, string versionCode, IReadContext reads)
    {
        if (!ManufacturingRules.IsCode(itemNo))
        {
            return (default, null, null);
        }

        if (!ManufacturingRules.IsCode(alternative))
        {
            return (default, null, null);
        }

        var stream = ManufacturingStreams.Bom(company, itemNo, alternative);
        var state = reads.Get<BomState>(stream);
        return (stream, state, state?.Versions.FirstOrDefault(v => v.VersionCode == versionCode));
    }

    private static void CheckVersionCode(string code, List<TypedError> errors)
    {
        if (!ManufacturingRules.IsCode(code))
        {
            errors.Add(new TypedError(ManufacturingErrors.VersionCodeInvalid, $"'{code}' is not a valid version code.", "versionCode", "version-code-format"));
        }
    }

    private static TypedError BomCertified(string item, string version) => new(
        ManufacturingErrors.BomVersionCertified,
        $"BOM version {version} of {item} is certified and cannot change.",
        "versionCode",
        "certified-version-immutable",
        new SuggestedCommand(ManufacturingRules.Name<SaveBomVersion>(), "Save the change as a new BOM version."),
        ErrorArgs.Of(("item", item), ("version", version)));

    private static TypedError BomNotFound(string item, string version) => new(
        ManufacturingErrors.BomNotFound,
        $"{item} has no BOM version {version}.",
        "versionCode",
        "bom-version-exists",
        args: ErrorArgs.Of(("item", item), ("version", version)));

    private static TypedError StatusInvalid(string version, VersionStatus status) => new(
        ManufacturingErrors.VersionStatusInvalid,
        $"Version {version} is {status}.",
        "versionCode",
        "version-status",
        args: ErrorArgs.Of(("version", version), ("status", status.ToString())));

    // --- routings ------------------------------------------------------------------------------------------------------

    public static Decision SaveRoutingVersion(SaveRoutingVersion c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (ManufacturingRules.Item(company, c.ItemNo, reads) is null)
        {
            errors.Add(ManufacturingRules.ItemNotFound(c.ItemNo, "itemNo"));
        }

        CheckVersionCode(c.VersionCode, errors);
        if (!ManufacturingRules.Positive6(c.StandardLotSize))
        {
            errors.Add(new TypedError(ManufacturingErrors.RoutingLotSizeInvalid, "The standard lot size must be above 0 with at most 6 decimals.", "standardLotSize", "lot-size-format"));
        }

        var operations = c.Operations ?? [];
        if (operations.Count == 0)
        {
            errors.Add(new TypedError(ManufacturingErrors.RoutingOperationsRequired, "A routing version needs at least one operation.", "operations", "routing-operations-required"));
        }

        var numbers = new HashSet<int>();
        for (var i = 0; i < operations.Count; i++)
        {
            CheckOperation(company, operations[i], i, numbers, reads, errors);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = ManufacturingStreams.Routing(company, c.ItemNo);
        var state = reads.Get<RoutingState>(stream);
        if (state?.Versions.FirstOrDefault(v => v.VersionCode == c.VersionCode) is { Status: not VersionStatus.Draft })
        {
            return Decision.Refuse(RoutingCertified(c.ItemNo, c.VersionCode));
        }

        return Decision.Emit(stream, new RoutingVersionSaved(c.ItemNo, c.VersionCode, c.ValidFrom, c.StandardLotSize, [.. operations]));
    }

    private static void CheckOperation(CompanyId company, RoutingOperation operation, int i, HashSet<int> numbers, IReadContext reads, List<TypedError> errors)
    {
        var at = ManufacturingRules.At("operations", i);
        if (operation.OperationNo is < 1 or > MaxOperationNo)
        {
            errors.Add(new TypedError(ManufacturingErrors.RoutingOperationNoInvalid, "An operation number is 1–9999.", at + ".operationNo", "operation-no-range"));
        }
        else if (!numbers.Add(operation.OperationNo))
        {
            errors.Add(new TypedError(
                ManufacturingErrors.RoutingOperationDuplicate,
                $"Operation {operation.OperationNo} appears twice.",
                at + ".operationNo",
                "operation-no-unique",
                args: ErrorArgs.Of(("operationNo", ManufacturingRules.Number(operation.OperationNo)))));
        }

        var workCenter = ManufacturingRules.IsCode(operation.WorkCenterCode)
            ? reads.Use<WorkCenterState, (WorkCenterKind Kind, bool Blocked)?>(ManufacturingStreams.WorkCenter(company, operation.WorkCenterCode), w => w is null ? null : (w.Kind, w.Blocked))
            : null;
        if (workCenter is not { } center)
        {
            errors.Add(MasterDataHandlers.NotFound(operation.WorkCenterCode, at + ".workCenterCode"));
            return;
        }

        if (center.Blocked)
        {
            errors.Add(new TypedError(
                ManufacturingErrors.WorkCenterBlocked, $"Work center {operation.WorkCenterCode} is blocked.", at + ".workCenterCode", "work-center-not-blocked", args: ErrorArgs.Of(("workCenter", operation.WorkCenterCode))));
        }

        if (center.Kind == WorkCenterKind.Subcontract)
        {
            if (operation.SetupHours != 0 || operation.RunHours != 0)
            {
                errors.Add(new TypedError(ManufacturingErrors.RoutingHoursNotUsed, "A subcontract operation has no hours.", at, "hours-at-internal-only"));
            }

            if (operation.SubcontractPrice is not { } price || !ManufacturingRules.NonNegative6(price))
            {
                errors.Add(new TypedError(ManufacturingErrors.RoutingSubcontractPriceNotUsed, "A subcontract operation needs a price of at least 0 with at most 6 decimals.", at, "subcontract-price"));
            }
        }
        else
        {
            if (operation.SubcontractPrice is not null)
            {
                errors.Add(new TypedError(ManufacturingErrors.RoutingSubcontractPriceNotUsed, "Only a subcontract operation has a price.", at, "price-at-subcontract-only"));
            }

            if (!ManufacturingRules.NonNegative6(operation.SetupHours) || !ManufacturingRules.NonNegative6(operation.RunHours) || !ManufacturingRules.NonNegative6(operation.CrewSize))
            {
                errors.Add(new TypedError(ManufacturingErrors.RoutingHoursNotUsed, "Hours and crew size are at least 0 with at most 6 decimals.", at, "hours-format"));
            }
        }
    }

    public static Decision CertifyRoutingVersion(CertifyRoutingVersion c, IReadContext reads) =>
        RoutingStatus(c.ItemNo, c.VersionCode, VersionStatus.Draft, reads, () => new RoutingVersionCertified(c.ItemNo, c.VersionCode, reads.Context.Actor.Id));

    public static Decision CloseRoutingVersion(CloseRoutingVersion c, IReadContext reads) =>
        RoutingStatus(c.ItemNo, c.VersionCode, VersionStatus.Certified, reads, () => new RoutingVersionClosed(c.ItemNo, c.VersionCode));

    private static Decision RoutingStatus(string itemNo, string versionCode, VersionStatus from, IReadContext reads, Func<Event> next)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var stream = ManufacturingRules.IsCode(itemNo) ? ManufacturingStreams.Routing(company, itemNo) : (StreamId?)null;
        var version = stream is { } s ? reads.Get<RoutingState>(s)?.Versions.FirstOrDefault(v => v.VersionCode == versionCode) : null;
        if (version is null)
        {
            return Decision.Refuse(new TypedError(
                ManufacturingErrors.RoutingNotFound,
                $"{itemNo} has no routing version {versionCode}.",
                "versionCode",
                "routing-version-exists",
                new SuggestedCommand(ManufacturingRules.Name<SaveRoutingVersion>(), "Save the routing version first."),
                ErrorArgs.Of(("item", itemNo), ("version", versionCode))));
        }

        if (version.Status != from)
        {
            return Decision.Refuse(from == VersionStatus.Draft ? RoutingCertified(itemNo, versionCode) : StatusInvalid(versionCode, version.Status));
        }

        return Decision.Emit(stream!.Value, next());
    }

    /// <summary>The certified routing version used on a date, or null.</summary>
    internal static RoutingVersionState? Used(RoutingState? state, DateOnly date) =>
        state?.Versions.Where(v => v.Status == VersionStatus.Certified && v.ValidFrom <= date).OrderByDescending(v => v.ValidFrom).FirstOrDefault();

    private static TypedError RoutingCertified(string item, string version) => new(
        ManufacturingErrors.RoutingVersionCertified,
        $"Routing version {version} of {item} is certified and cannot change.",
        "versionCode",
        "certified-version-immutable",
        new SuggestedCommand(ManufacturingRules.Name<SaveRoutingVersion>(), "Save the change as a new routing version."),
        ErrorArgs.Of(("item", item), ("version", version)));

    // --- folds ---------------------------------------------------------------------------------------------------------

    public static BomState? Fold(BomState? state, Event e) => e switch
    {
        BomVersionSaved s => Put(state ?? new BomState(s.ItemNo, s.Alternative ?? "1", []), new BomVersionState(s.VersionCode, s.ValidFrom, s.Kind, VersionStatus.Draft, s.Lines, s.Outputs, null, s.OverOutputTolerancePercent, s.Allocation) { ProvisionalUnitCost = s.ProvisionalUnitCost }),
        BomVersionCertified c when state is not null => Change(state, c.VersionCode, v => v with { Status = VersionStatus.Certified, CertifiedBy = c.CertifiedBy }),
        BomVersionClosed c when state is not null => Change(state, c.VersionCode, v => v with { Status = VersionStatus.Closed }),
        _ => state,
    };

    public static RoutingState? Fold(RoutingState? state, Event e) => e switch
    {
        RoutingVersionSaved s => Put(state ?? new RoutingState(s.ItemNo, []), new RoutingVersionState(s.VersionCode, s.ValidFrom, VersionStatus.Draft, s.StandardLotSize, s.Operations, null)),
        RoutingVersionCertified c when state is not null => Change(state, c.VersionCode, v => v with { Status = VersionStatus.Certified, CertifiedBy = c.CertifiedBy }),
        RoutingVersionClosed c when state is not null => Change(state, c.VersionCode, v => v with { Status = VersionStatus.Closed }),
        _ => state,
    };

    private static BomState Put(BomState state, BomVersionState version) =>
        state with { Versions = Replace(state.Versions, version, v => v.VersionCode == version.VersionCode) };

    private static RoutingState Put(RoutingState state, RoutingVersionState version) =>
        state with { Versions = Replace(state.Versions, version, v => v.VersionCode == version.VersionCode) };

    private static BomState Change(BomState state, string code, Func<BomVersionState, BomVersionState> change) =>
        state with { Versions = [.. state.Versions.Select(v => v.VersionCode == code ? change(v) : v)] };

    private static RoutingState Change(RoutingState state, string code, Func<RoutingVersionState, RoutingVersionState> change) =>
        state with { Versions = [.. state.Versions.Select(v => v.VersionCode == code ? change(v) : v)] };

    private static T[] Replace<T>(IReadOnlyList<T> list, T item, Func<T, bool> same)
    {
        var copy = list.ToList();
        var index = copy.FindIndex(x => same(x));
        if (index < 0)
        {
            copy.Add(item);
        }
        else
        {
            copy[index] = item;
        }

        return [.. copy];
    }
}
