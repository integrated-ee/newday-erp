using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The production postings (docs/specs/manufacturing.md, "Production postings"): consumption, time, output and their
/// reversal. Each draws a number from <c>MP</c>, appends <c>production.posted</c> to the order stream (a version read, so
/// an order's postings serialise), saves the posting record and the order's next production movement row, moves stock
/// through Inventory's posting API and posts one entry. Pure; never reads a cost stream (MF165).
/// </summary>
internal static class ProductionPostings
{
    private const string WipText = "WIP";

    // --- consumption ------------------------------------------------------------------------------------------------------

    public static Decision Consumption(PostProductionConsumption c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (ProductionOrders.Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(ProductionOrders.NotFound(c.OrderNo));
        }

        if (ProductionOrders.CheckPostable(order) is { } status)
        {
            return Decision.Refuse(status);
        }

        var name = ManufacturingRules.Name<PostProductionConsumption>();
        var errors = new List<TypedError>();
        if (ProductionOrders.CheckDate(order, c.PostingDate, reads, name) is { } dateError)
        {
            errors.Add(dateError);
        }

        if (c.Lines is not { Count: > 0 })
        {
            errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "A consumption has at least one line.", "lines", "lines-required"));
            return Decision.Refuse(errors);
        }

        var setup = order.Setup!;
        var wip = setup.WipAccount;
        var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order.No);
        // An output returned from the order may be consumed by it (M3b: the component it returns is the same item).
        var outputItems = order.Outputs.Where(o => o.Role != BomOutputRole.Returned).Select(o => o.ItemNo).ToHashSet(StringComparer.Ordinal);
        var reservations = new StockReservations(company, reads);
        var stockLines = new List<OutboundStockLine>();
        var meta = new List<(int ComponentLine, string Item, bool Planned, ProductionUnit? Unit, string? Lot, IReadOnlyList<string>? Serials)>();
        var nextUnplanned = order.Components.Count == 0 ? 1 : order.Components.Max(x => x.LineNo) + 1;
        var newEdges = new List<string>();
        for (var i = 0; i < c.Lines.Count; i++)
        {
            var line = c.Lines[i];
            var at = ManufacturingRules.At("lines", i);
            string item;
            string location;
            int componentLine;
            bool planned;
            if (line.ComponentLineNo is { } lineNo)
            {
                var component = order.Components.FirstOrDefault(x => x.LineNo == lineNo);
                if (component is null)
                {
                    errors.Add(new TypedError(ProductionErrors.ComponentNotFound, $"{order.No} has no component line {lineNo}.", at + ".componentLineNo", "component-on-order", args: ErrorArgs.Of(("line", ManufacturingRules.Number(lineNo)))));
                    continue;
                }

                item = component.ItemNo;
                location = line.LocationCode ?? component.LocationCode;
                componentLine = lineNo;
                planned = !component.Unplanned;
            }
            else if (line.ItemNo is { } unplanned)
            {
                item = unplanned;
                location = line.LocationCode ?? order.LocationCode;
                var existing = order.Components.FirstOrDefault(x => x.ItemNo == unplanned && x.Unplanned)
                    ?? order.Components.FirstOrDefault(x => x.ItemNo == unplanned);
                if (existing is not null)
                {
                    componentLine = existing.LineNo;
                    planned = !existing.Unplanned;
                }
                else if (meta.FirstOrDefault(m => m.Item == unplanned && !m.Planned) is { Item: not null } seen)
                {
                    componentLine = seen.ComponentLine;
                    planned = false;
                }
                else
                {
                    componentLine = nextUnplanned++;
                    planned = false;
                    newEdges.Add(unplanned);
                }
            }
            else
            {
                errors.Add(new TypedError(ProductionErrors.ComponentNotFound, "A line names a component line or an item.", at + ".componentLineNo", "component-or-item"));
                continue;
            }

            if (outputItems.Contains(item))
            {
                errors.Add(new TypedError(
                    ProductionErrors.ComponentIsOutput,
                    $"{item} is an output of {order.No}; an order does not consume its own output.",
                    at + ".itemNo",
                    "component-not-output",
                    args: ErrorArgs.Of(("item", item))));
                continue;
            }

            if (line.ForUnit is { } unit && CheckUnit(company, order, unit, at, reads) is { } unitError)
            {
                errors.Add(unitError);
                continue;
            }

            foreach (var (quantity, serials) in Split(line.Quantity, line.Serials))
            {
                stockLines.Add(new OutboundStockLine(item, location, quantity, line.Bin, line.Lot, serials, wip, Dimensions.None, null, at, at + (line.ComponentLineNo is null ? ".itemNo" : ".componentLineNo"), wip, reference)
                {
                    OwnReservation = Reservations.Own(reservations, order, componentLine, item, location),
                    OwnReservationKey = string.Create(CultureInfo.InvariantCulture, $"{order.No}:{componentLine}"),
                });
                meta.Add((componentLine, item, planned, line.ForUnit, line.Lot, serials));
            }
        }

        ProductionGraph.Result? graph = null;
        if (errors.Count == 0 && newEdges.Count > 0)
        {
            // Every co-product of the order is made from what it consumes (M3, MF132).
            IReadOnlyList<(string Item, IReadOnlyList<string> From)> edges = [.. order.Outputs.Where(o => o.Role == BomOutputRole.CoProduct).Select(o => o.ItemNo).DefaultIfEmpty(order.ItemNo).Distinct(StringComparer.Ordinal).Select(i => (i, (IReadOnlyList<string>)newEdges))];
            graph = ProductionGraph.Add(company, edges, c.PostingDate, reads);
            if (graph.Cycle is { } cycle)
            {
                var index = c.Lines.Select((l, i) => (l, i)).FirstOrDefault(x => x.l.ItemNo is { } it && cycle.Members.Contains(it)).i;
                errors.Add(new TypedError(
                    ProductionErrors.CycleMethod,
                    $"{cycle.Item} would be part of a production cycle ({cycle.Path}); only items with average cost can be.",
                    ManufacturingRules.At("lines", index, "itemNo"),
                    "cycle-members-average",
                    args: ErrorArgs.Of(("item", cycle.Item), ("path", cycle.Path))));
            }
        }

        var byNature = new List<(int Index, string Account)>();
        string? capitalisation = null;
        if (errors.Count == 0)
        {
            for (var k = 0; k < stockLines.Count; k++)
            {
                if (ManufacturingRules.Item(company, stockLines[k].ItemNo, reads) is { } component
                    && InventoryStreamsRead.Setup(company, component.ProductGroup, reads)?.ProductionConsumptionAccount is { } account)
                {
                    byNature.Add((k, account));
                }
            }

            if (byNature.Count > 0)
            {
                capitalisation = reads.Get<ManufacturingSettingsState>(ManufacturingStreams.Settings(company))?.CapitalisationAccount;
                if (capitalisation is null)
                {
                    errors.Add(CapitalisationMissing(stockLines[byNature[0].Index].Path));
                }
            }
        }

        var plan = errors.Count == 0 ? StockPostings.Outbound(c.PostingDate, stockLines, name, reads, errors) : null;
        if (errors.Count > 0 || plan is null)
        {
            return Decision.Refuse(errors);
        }

        var rules = MaterialPercentRules(company, order, c.PostingDate, reads);
        var currency = ManufacturingRules.AccountingCurrency(reads);
        var cycleMembers = CycleMembers.OfOrder(company, order, c.Lines?.Select(l => l.ItemNo) ?? [], reads);
        var series = InventoryNumberSeries.For(reads, ProductionNumberSeries.PostingKind, ProductionNumberSeries.Posting, ManufacturingRules.Name<PostProductionConsumption>(), null, c.PostingDate, null);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var moved = plan.Post(no, StockMovementKind.Consumption);
            var values = moved.Lines.Select(l => -l.Value).ToArray();
            var plannedMaterial = values.Where((_, k) => meta[k].Planned).Sum();

            // Material overhead: per rule round(rate% × Σ planned material), shared over the planned lines by the cumulative rule.
            var overheadPerLine = new decimal[values.Length];
            var absorption = new List<(string Account, decimal Amount)>();
            foreach (var rule in rules)
            {
                var total = ManufacturingRules.Round(rule.Rate * plannedMaterial / 100m, currency.Decimals);
                if (total == 0m)
                {
                    continue;
                }

                absorption.Add((rule.AbsorptionAccount, total));
                decimal cumulative = 0m, before = 0m;
                for (var k = 0; k < values.Length; k++)
                {
                    if (!meta[k].Planned)
                    {
                        continue;
                    }

                    cumulative += values[k];
                    var upTo = plannedMaterial == 0m ? 0m : ManufacturingRules.Round(total * cumulative / plannedMaterial, currency.Decimals);
                    overheadPerLine[k] += upTo - before;
                    before = upTo;
                }
            }

            var posted = new List<ProductionPostedLine>();
            var stock = new List<ProductionStockLine>();
            var refs = new List<StockLineRef?>();
            for (var k = 0; k < values.Length; k++)
            {
                var m = meta[k];
                var p = moved.Lines[k];
                posted.Add(new ProductionPostedLine(k + 1, m.Item, m.ComponentLine, null, null, -p.Quantity, 0m, new CostElements(values[k], overheadPerLine[k]), m.Lot, m.Serials, m.Unit));
                stock.Add(new ProductionStockLine(k + 1, p.ItemNo, p.LocationCode, p.Version, p.Line, -p.Quantity, values[k], stockLines[k].Bin, m.Lot, m.Serials));
                refs.Add(new StockLineRef(p.ItemNo, p.LocationCode, p.Version, p.Line));
            }

            var entry = new List<JournalLine>();
            AddWip(entry, wip, posted, reference, no, currency);
            foreach (var (account, amount) in absorption)
            {
                entry.Add(Line(account, -amount, null, no, ManufacturingRules.Name<PostProductionConsumption>(), currency));
            }

            foreach (var (index, account) in byNature)
            {
                entry.Add(Line(account, values[index], null, no, "by nature", currency));
                entry.Add(Line(capitalisation!, -values[index], null, no, "capitalisation", currency));
            }

            var inventory = moved.Lines.Select(l => l.InventoryLine(no, currency)).ToList();
            var difference = -(entry.Sum(l => l.Amount.Amount) + inventory.Sum(l => l.Amount.Amount));
            if (difference != 0m)
            {
                entry.Add(Line(moved.Lines[0].AdjustmentAccount, difference, null, no, "difference", currency));
            }

            var decision = Finish(company, order, no, ProductionPostingKind.Consumption, c.PostingDate, posted, stock, refs, entry, moved, inventory, [], null, cycleMembers);

            // Released by use (I-M8): each line lowers its component line's reservation by what it consumed. The reservation
            // lives at the component line's own location, so a consumption from another location (a subcontractor's, G-SUB)
            // lowers it there too (erratum E67).
            for (var k = 0; k < stockLines.Count; k++)
            {
                var stockLine = stockLines[k];
                var home = order.Components.FirstOrDefault(x => x.LineNo == meta[k].ComponentLine && x.ItemNo == stockLine.ItemNo)?.LocationCode ?? stockLine.LocationCode;
                if (home == stockLine.LocationCode
                    ? stockLine.OwnReservation is { Count: > 0 }
                    : reservations.Of(stockLine.ItemNo, home, order.No, meta[k].ComponentLine).Count > 0)
                {
                    reservations.DrawDown(stockLine.ItemNo, home, order.No, meta[k].ComponentLine, meta[k].Lot, stockLine.Quantity);
                }
            }

            decision = reservations.AddTo(decision);
            return graph is null ? decision : graph.Save(decision);
        });
    }

    // --- time -----------------------------------------------------------------------------------------------------------

    public static Decision Time(PostProductionTime c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (ProductionOrders.Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(ProductionOrders.NotFound(c.OrderNo));
        }

        if (ProductionOrders.CheckPostable(order) is { } status)
        {
            return Decision.Refuse(status);
        }

        var name = ManufacturingRules.Name<PostProductionTime>();
        var errors = new List<TypedError>();
        if (ProductionOrders.CheckDate(order, c.PostingDate, reads, name) is { } dateError)
        {
            errors.Add(dateError);
        }

        var settings = reads.Get<ManufacturingSettingsState>(ManufacturingStreams.Settings(company));
        var currency = ManufacturingRules.AccountingCurrency(reads);
        var lines = new List<(ProductionTimeLine Line, ProductionOperation Operation, decimal Labour, decimal Machine, IReadOnlyList<(OverheadRuleVersion Rule, string Code, decimal Amount)> Overheads, decimal LabourHours)>();
        for (var i = 0; i < (c.Lines?.Count ?? 0); i++)
        {
            var line = c.Lines![i];
            var at = ManufacturingRules.At("lines", i);
            var operation = order.Operations.FirstOrDefault(o => o.OperationNo == line.OperationNo);
            if (operation is null)
            {
                errors.Add(new TypedError(ProductionErrors.OperationNotFound, $"{order.No} has no operation {line.OperationNo}.", at + ".operationNo", "operation-on-order", args: ErrorArgs.Of(("operation", ManufacturingRules.Number(line.OperationNo)))));
                continue;
            }

            var center = reads.Get<WorkCenterState>(ManufacturingStreams.WorkCenter(company, operation.WorkCenterCode));
            if (center is null)
            {
                errors.Add(MasterDataHandlers.NotFound(operation.WorkCenterCode, at + ".operationNo"));
                continue;
            }

            if (center.Kind == WorkCenterKind.Subcontract)
            {
                errors.Add(new TypedError(
                    ProductionErrors.OperationIsSubcontracted,
                    $"Operation {operation.OperationNo} is done by a subcontractor; time is not posted on it.",
                    at + ".operationNo",
                    "time-on-internal-operation",
                    new SuggestedCommand("purchase.create-order", "Order the operation from the subcontractor."),
                    ErrorArgs.Of(("operation", ManufacturingRules.Number(operation.OperationNo)))));
                continue;
            }

            var labourHours = line.LabourHours ?? (line.Hours * operation.CrewSize);
            if ((line.Hours <= 0m && labourHours <= 0m) || line.Hours < 0m || labourHours < 0m || ManufacturingRules.Decimals(line.Hours) > 6 || ManufacturingRules.Decimals(labourHours) > 6)
            {
                errors.Add(new TypedError(ProductionErrors.HoursInvalid, "Hours must be above 0 with at most 6 decimals.", at + ".hours", "hours-positive"));
                continue;
            }

            if (line.ForUnit is { } unit && CheckUnit(company, order, unit, at, reads) is { } unitError)
            {
                errors.Add(unitError);
                continue;
            }

            if (WorkCenterRates.On(center.Rates, c.PostingDate) is not { } rate)
            {
                errors.Add(new TypedError(
                    ManufacturingErrors.WorkCenterNoRate,
                    $"Work center {center.Code} has no rate valid on {ManufacturingRules.Day(c.PostingDate)}.",
                    at + ".operationNo",
                    "work-center-rate-on-date",
                    new SuggestedCommand(ManufacturingRules.Name<UpdateWorkCenter>(), "Add a rate version valid on the date."),
                    ErrorArgs.Of(("workCenter", center.Code), ("date", ManufacturingRules.Day(c.PostingDate)))));
                continue;
            }

            var overheads = HourRules(company, center.Code, c.PostingDate, reads)
                .Select(r => (r.Rule, r.Code, ManufacturingRules.Round(line.Hours * r.Rule.Rate, currency.Decimals)))
                .ToArray();
            lines.Add((line, operation, ManufacturingRules.Round(labourHours * rate.LabourRate, currency.Decimals), ManufacturingRules.Round(line.Hours * rate.MachineRate, currency.Decimals), overheads, labourHours));
        }

        if (c.Lines is not { Count: > 0 })
        {
            errors.Add(new TypedError(ProductionErrors.HoursInvalid, "A time posting has at least one line.", "lines", "lines-required"));
        }

        if (settings is null && errors.Count == 0)
        {
            errors.Add(new TypedError(ManufacturingErrors.SetupMissing, "The manufacturing settings are not set.", "orderNo", "manufacturing-settings-exist", new SuggestedCommand(ManufacturingRules.Name<SetManufacturingSettings>(), "Set the manufacturing settings.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order.No);
        var cycleMembers = CycleMembers.OfOrder(company, order, [], reads);
        var series = InventoryNumberSeries.For(reads, ProductionNumberSeries.PostingKind, ProductionNumberSeries.Posting, ManufacturingRules.Name<PostProductionTime>(), null, c.PostingDate, null);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var posted = new List<ProductionPostedLine>();
            var entry = new List<JournalLine>();
            var fixedHours = new List<FixedOverheadHours>();
            var absorptions = new List<(string Account, decimal Amount)>();
            for (var k = 0; k < lines.Count; k++)
            {
                var (line, operation, labour, machine, overheads, labourHours) = lines[k];
                var overhead = overheads.Sum(o => o.Amount);
                posted.Add(new ProductionPostedLine(k + 1, null, null, operation.OperationNo, null, line.Quantity ?? 0m, line.Hours, new CostElements(0m, 0m, labour, machine, overhead), null, null, line.ForUnit) { LabourHours = labourHours });
                absorptions.AddRange(overheads.Select(o => (o.Rule.AbsorptionAccount, o.Amount)));
                fixedHours.AddRange(overheads.Where(o => o.Rule.Behaviour == OverheadBehaviour.Fixed).Select(o => new FixedOverheadHours(o.Code, line.Hours, o.Amount)));
            }

            AddWip(entry, order.Setup!.WipAccount, posted, reference, no, currency);
            var labourTotal = posted.Sum(p => p.Value.Labour);
            var machineTotal = posted.Sum(p => p.Value.Machine);
            if (labourTotal != 0m)
            {
                entry.Add(Line(settings!.AppliedLabourAccount, -labourTotal, null, no, "labour", currency));
            }

            if (machineTotal != 0m)
            {
                entry.Add(Line(settings!.AppliedMachineAccount, -machineTotal, null, no, "machine", currency));
            }

            foreach (var group in absorptions.GroupBy(a => a.Account, StringComparer.Ordinal))
            {
                var amount = group.Sum(a => a.Amount);
                if (amount != 0m)
                {
                    entry.Add(Line(group.Key, -amount, null, no, "overhead", currency));
                }
            }

            var decision = Finish(company, order, no, ProductionPostingKind.Time, c.PostingDate, posted, [], [], entry, null, [], fixedHours, null, cycleMembers);
            decision = FixedOverhead.AddAbsorption(company, order, c.PostingDate, posted, decision, reads);
            return FixedOverhead.AddHours(company, order.No, c.PostingDate, fixedHours, 1m, decision, reads);
        });
    }

    // --- output ---------------------------------------------------------------------------------------------------------

    public static Decision Output(PostProductionOutput c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (ProductionOrders.Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(ProductionOrders.NotFound(c.OrderNo));
        }

        if (ProductionOrders.CheckPostable(order) is { } status)
        {
            return Decision.Refuse(status);
        }

        var name = ManufacturingRules.Name<PostProductionOutput>();
        var errors = new List<TypedError>();
        if (ProductionOrders.CheckDate(order, c.PostingDate, reads, name) is { } dateError)
        {
            errors.Add(dateError);
        }

        var setup = order.Setup!;
        var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order.No);
        var currency = ManufacturingRules.AccountingCurrency(reads);
        var stockLines = new List<InboundStockLine>();
        var meta = new List<(ProductionOutput Output, decimal Quantity, string? Lot, IReadOnlyList<string>? Serials)>();
        var requested = new Dictionary<int, decimal>();
        for (var i = 0; i < (c.Lines?.Count ?? 0); i++)
        {
            var line = c.Lines![i];
            var at = ManufacturingRules.At("lines", i);
            var output = order.Outputs.FirstOrDefault(o => o.LineNo == (line.OutputLineNo ?? 1));
            if (output is null)
            {
                errors.Add(new TypedError(ProductionErrors.OutputLineNotFound, $"{order.No} has no output line {line.OutputLineNo}.", at + ".outputLineNo", "output-on-order"));
                continue;
            }

            if (!ManufacturingRules.Positive6(line.Quantity))
            {
                errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "The quantity must be above 0 with at most 6 decimals.", at + ".quantity", "quantity-positive"));
                continue;
            }

            requested[output.LineNo] = requested.GetValueOrDefault(output.LineNo) + line.Quantity;
            var allowed = output.PlannedQuantity * (1m + (order.OverOutputTolerancePercent / 100m));
            if (output.Role == BomOutputRole.CoProduct && order.Outputs.Count == 1 && output.OutputQuantity + requested[output.LineNo] > allowed)
            {
                errors.Add(new TypedError(
                    ProductionErrors.OverOutput,
                    $"{Plain(line.Quantity)} more is above the {Plain(allowed)} allowed: {Plain(output.PlannedQuantity)} planned, {Plain(output.OutputQuantity)} output so far.",
                    at + ".quantity",
                    "output-within-plan",
                    new SuggestedCommand(ManufacturingRules.Name<ChangeProductionOrder>(), "Raise the order's quantity."),
                    ErrorArgs.Of(("planned", Plain(output.PlannedQuantity)), ("output", Plain(output.OutputQuantity)), ("requested", Plain(line.Quantity)), ("allowed", Plain(allowed)))));
                continue;
            }

            foreach (var (quantity, serials) in Split(line.Quantity, line.Serials))
            {
                stockLines.Add(new InboundStockLine(output.ItemNo, order.LocationCode, quantity, 0m, line.Bin, line.Lot, line.LotExpiry, serials, setup.WipAccount, Dimensions.None, null, at, at + ".outputLineNo", setup.WipAccount, null, reference) { LotAttributes = line.LotAttributes });
                meta.Add((output, quantity, line.Lot, serials));
            }
        }

        if (c.Lines is not { Count: > 0 })
        {
            errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "An output has at least one line.", "lines", "lines-required"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Values: a standard output at the standard value rule of its own item (the stock posting values it); a by-product
        // or returned output at its fixed value (M3); any other at its provisional value, from the shared pool less the
        // by-products' fixed value.
        var item = ManufacturingRules.Item(company, order.ItemNo, reads)!;
        var standards = new CostElements?[stockLines.Count];
        var fixedValues = new decimal?[stockLines.Count];
        var cycleOutputs = new bool[stockLines.Count];
        var returned = order.PostedReturned.ToDictionary(r => r.ItemNo, r => (r.Quantity, r.Value), StringComparer.Ordinal);
        for (var k = 0; k < stockLines.Count; k++)
        {
            var output = meta[k].Output;
            cycleOutputs[k] = CycleMembers.IsMember(company, output.ItemNo, reads);
            if (output.Role == BomOutputRole.Returned && output.ReturnsComponent is { } component)
            {
                // M3b: a returned output at the component's unit value in the order so far, cumulatively over its returns.
                var consumed = order.PostedComponents.FirstOrDefault(p => p.ItemNo == component);
                var (doneQuantity, doneValue) = returned.GetValueOrDefault(component);
                var quantity = doneQuantity + meta[k].Quantity;
                var upTo = consumed is null || consumed.Quantity == 0m ? 0m : ManufacturingRules.Round(quantity * consumed.Value / consumed.Quantity, currency.Decimals);
                fixedValues[k] = upTo - doneValue;
                returned[component] = (quantity, upTo);
            }
            else if (output.Role != BomOutputRole.CoProduct)
            {
                fixedValues[k] = ManufacturingRules.Round(meta[k].Quantity * (output.FixedValue ?? 0m), currency.Decimals);
            }
            else if (cycleOutputs[k])
            {
                // M3b: any other cycle output at the stream's last settled unit cost, else the BOM's provisional unit cost.
                var unit = CycleMembers.LastSettledUnitCost(company, output.ItemNo, order.LocationCode, c.PostingDate, reads) ?? output.ProvisionalUnitCost;
                if (unit is not { } u)
                {
                    errors.Add(new TypedError(
                        ProductionErrors.ProvisionalCostMissing,
                        $"{output.ItemNo} is part of a production cycle and has no settled or provisional unit cost.",
                        ManufacturingRules.At("lines", k),
                        "cycle-output-valued",
                        new SuggestedCommand(ManufacturingRules.Name<SaveBomVersion>(), "Give the BOM a provisionalUnitCost."),
                        ErrorArgs.Of(("item", output.ItemNo))));
                    continue;
                }

                fixedValues[k] = ManufacturingRules.Round(meta[k].Quantity * u, currency.Decimals);
            }
            else if ((output.ItemNo == item.No ? item : ManufacturingRules.Item(company, output.ItemNo, reads)) is { CostingMethod: CostingMethod.Standard } standardItem)
            {
                standards[k] = StandardCosts.Active(company, standardItem.No, reads)?.Elements ?? Elements.Zero;
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var provisional = new decimal[stockLines.Count];
        var provisionalElements = new CostElements[stockLines.Count];
        var byProducts = order.PostedByProducts + fixedValues.Sum(v => v ?? 0m);
        var weight = order.PostedWeight;
        var shared = order.PostedShared with { Material = order.PostedShared.Material - byProducts };
        var sharedTotal = shared.Total;
        var progress = order.Sharing == ProductionSharing.EquivalentUnits ? order.Progress ?? 1m : 1m;
        var units = order.OutputUnits.ToList();
        var wipLeft = Elements.Sum([order.PostedShared, .. order.PostedUnits.Select(u => u.Pool)]).Total - order.PostedOutputs - fixedValues.Sum(v => v ?? 0m);
        for (var k = 0; k < stockLines.Count; k++)
        {
            var (output, quantity, lot, serials) = meta[k];
            if (fixedValues[k] is { } fixedValue)
            {
                provisional[k] = fixedValue;
                provisionalElements[k] = Elements.With(CostElement.Material, fixedValue);
                continue;
            }

            var w = quantity * output.Weight;
            var remainingAfter = order.Outputs.Sum(o => Math.Max(0m, o.PlannedQuantity - o.OutputQuantity - meta.Take(k + 1).Where(m => m.Output.LineNo == o.LineNo).Sum(m => m.Quantity)) * o.Weight);
            var d = weight + w + (progress * remainingAfter);
            var share = d == 0m ? 0m : ManufacturingRules.Round(sharedTotal * (weight + w) / d, currency.Decimals) - ManufacturingRules.Round(sharedTotal * weight / d, currency.Decimals);
            weight += w;
            if (standards[k] is not null)
            {
                continue;
            }

            var direct = 0m;
            var unit = serials is [var s] ? new ProductionUnit(output.ItemNo, Serial: s) : lot is { } l ? new ProductionUnit(output.ItemNo, Lot: l) : null;
            if (unit is not null && order.PostedUnits.FirstOrDefault(u => u.Unit == unit) is { } pool)
            {
                var before = units.FirstOrDefault(u => u.Unit == unit)?.Pool.Material ?? 0m;
                direct = before == 0m ? pool.Pool.Total : 0m;
                units = ProductionOrders.AddUnit(units, unit, new CostElements(Material: quantity));
            }

            var value = Math.Min(Math.Max(0m, share + direct), Math.Max(0m, wipLeft));
            wipLeft -= value;
            provisional[k] = value;
            provisionalElements[k] = Elements.Split(value, Elements.Add(shared, order.PostedUnits.FirstOrDefault(u => u.Unit == unit)?.Pool ?? Elements.Zero), currency.Decimals);
        }

        stockLines = [.. stockLines.Select((l, k) => l with { Value = provisional[k] })];
        var plan = StockPostings.Inbound(c.PostingDate, stockLines, name, reads, errors);
        if (errors.Count > 0 || plan is null)
        {
            return Decision.Refuse(errors);
        }

        var nature = InventoryStreamsRead.Setup(company, item.ProductGroup, reads)?.ProductionConsumptionAccount;
        var capitalisation = nature is null ? null : reads.Get<ManufacturingSettingsState>(ManufacturingStreams.Settings(company))?.CapitalisationAccount;
        if (nature is not null && capitalisation is null)
        {
            return Decision.Refuse(CapitalisationMissing("lines[0]"));
        }

        var perUnit = PerUnitRules(company, order, c.PostingDate, reads);
        var cycleMembers = CycleMembers.OfOrder(company, order, [], reads);
        var series = InventoryNumberSeries.For(reads, ProductionNumberSeries.PostingKind, ProductionNumberSeries.Posting, ManufacturingRules.Name<PostProductionOutput>(), null, c.PostingDate, null);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var moved = plan.Post(no, StockMovementKind.Output);
            var posted = new List<ProductionPostedLine>();
            var stock = new List<ProductionStockLine>();
            var entry = new List<JournalLine>();
            var perUnitAbsorption = new List<(string Account, decimal Amount)>();
            for (var k = 0; k < moved.Lines.Count; k++)
            {
                var p = moved.Lines[k];
                var (output, quantity, lot, serials) = meta[k];
                CostElements value;
                if (standards[k] is { } standard)
                {
                    var v = new decimal[6];
                    var s = Elements.ToArray(standard);
                    for (var e = 1; e < 6; e++)
                    {
                        v[e] = ManufacturingRules.Round(quantity * s[e], currency.Decimals);
                    }

                    v[0] = p.Value - v[1..].Sum();
                    value = Elements.Of(v);
                }
                else
                {
                    value = provisionalElements[k];
                }

                posted.Add(new ProductionPostedLine(k + 1, output.ItemNo, null, null, output.LineNo, quantity, 0m, value, lot, serials, null) { CycleOutput = cycleOutputs[k] });
                stock.Add(new ProductionStockLine(k + 1, p.ItemNo, p.LocationCode, p.Version, p.Line, quantity, p.Value, stockLines[k].Bin, lot, serials));
                foreach (var rule in perUnit)
                {
                    var amount = ManufacturingRules.Round(rule.Rate * quantity, currency.Decimals);
                    if (amount != 0m)
                    {
                        perUnitAbsorption.Add((rule.AbsorptionAccount, amount));
                    }
                }
            }

            // Per-unit overhead goes into WIP first (a cost line), then the output credits WIP.
            var perUnitTotal = perUnitAbsorption.Sum(a => a.Amount);
            if (perUnitTotal != 0m)
            {
                entry.Add(Line(order.Setup!.WipAccount, perUnitTotal, reference, no, WipText, currency));
                foreach (var group in perUnitAbsorption.GroupBy(a => a.Account, StringComparer.Ordinal))
                {
                    entry.Add(Line(group.Key, -group.Sum(a => a.Amount), null, no, "overhead", currency));
                }
            }

            foreach (var element in Enum.GetValues<CostElement>())
            {
                var amount = posted.Sum(p => Elements.Get(p.Value, element));
                if (amount != 0m)
                {
                    entry.Add(Line(order.Setup!.WipAccount, -amount, reference, no, WipText, currency));
                }
            }

            if (nature is not null)
            {
                var total = moved.Lines.Sum(l => l.Value);
                entry.Add(Line(capitalisation!, total, null, no, "capitalisation", currency));
                entry.Add(Line(nature, -total, null, no, "by nature", currency));
            }

            var inventory = moved.Lines.Select(l => l.InventoryLine(no, currency)).ToList();
            var extra = perUnitTotal == 0m ? (IReadOnlyList<ProductionPostedLine>)[] : [new ProductionPostedLine(moved.Lines.Count + 1, null, null, null, null, 0m, 0m, new CostElements(ManufacturingOverhead: perUnitTotal), null, null, null)];
            var outputRefs = moved.Lines.Select(l => (StockLineRef?)new StockLineRef(l.ItemNo, l.LocationCode, l.Version, l.Line)).ToArray();
            return Finish(company, order, no, ProductionPostingKind.Output, c.PostingDate, posted, stock, outputRefs, entry, moved, inventory, [], extra, cycleMembers);
        });
    }

    // --- reversal -------------------------------------------------------------------------------------------------------

    /// <summary>
    /// True when a posting of the order may be reversed: the order is not closed (a posting's order is never a draft or
    /// cancelled). The production-posting record's <c>orderOpen</c> flag calls it.
    /// </summary>
    internal static bool OrderOpen(ProductionOrderState order) => order.Status != ProductionOrderStatus.Closed;

    public static Decision Reverse(ReverseProductionPosting c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var posting = string.IsNullOrEmpty(c.DocumentNo) ? null : reads.Get<ProductionPostingState>(ProductionStreams.Posting(company, c.DocumentNo));
        if (posting is null)
        {
            return Decision.Refuse(new TypedError(ProductionErrors.PostingNotFound, $"There is no production posting '{c.DocumentNo}'.", "documentNo", "posting-exists", args: ErrorArgs.Of(("document", c.DocumentNo))));
        }

        var order = ProductionOrders.Load(company, posting.OrderNo, reads)!;
        if (!OrderOpen(order))
        {
            return Decision.Refuse(ProductionOrders.Closed(order.No, "documentNo"));
        }

        if (posting.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError(ProductionErrors.PostingAlreadyReversed, $"{posting.DocumentNo} is already reversed.", "documentNo", "reverse-once", args: ErrorArgs.Of(("document", posting.DocumentNo))));
        }

        if (c.PostingDate < posting.PostingDate)
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.ReverseBeforePosting,
                $"{posting.DocumentNo} is dated {ManufacturingRules.Day(posting.PostingDate)}; its reversal cannot be dated before it.",
                "postingDate",
                "reverse-after-posting",
                args: ErrorArgs.Of(("date", ManufacturingRules.Day(posting.PostingDate)))));
        }

        var name = ManufacturingRules.Name<ReverseProductionPosting>();
        if (posting.FixedHours.Count > 0
            && FixedOverhead.CheckReversalBeforeClosedReturnMonth(company, order.No, c.PostingDate, posting.PostingDate, posting.FixedHours, reads) is { } closedReturnError)
        {
            return Decision.Refuse(closedReturnError);
        }

        if (ProductionOrders.CheckDate(order, c.PostingDate, reads, name) is { } dateError)
        {
            return Decision.Refuse(dateError);
        }

        var errors = new List<TypedError>();
        var currency = ManufacturingRules.AccountingCurrency(reads);
        var wip = order.Setup!.WipAccount;
        var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order.No);
        StockPostingPlan? plan = null;
        switch (posting.Kind)
        {
            case ProductionPostingKind.Consumption:
                plan = StockPostings.ReverseOutbound(
                    c.PostingDate,
                    [.. posting.Stock.Select(s => new ReversedStockLine(s.ItemNo, s.LocationCode, s.Quantity, s.Value, s.Bin, s.Lot, s.Serials, s.Version, s.StockLine, wip, Dimensions.None, null, wip, reference))],
                    name,
                    "documentNo",
                    reads,
                    errors);
                break;

            case ProductionPostingKind.Output when posting.Stock.Count > 0:
                plan = StockPostings.OutboundFixed(
                    c.PostingDate,
                    [.. posting.Stock.Select((s, k) => new FixedOutboundStockLine(s.ItemNo, s.LocationCode, s.Quantity, s.Value, s.Bin, s.Lot, s.Serials, new StockLineRef(s.ItemNo, s.LocationCode, s.Version, s.StockLine), wip, Dimensions.None, null, ManufacturingRules.At("lines", k), "documentNo", wip, reference))],
                    name,
                    reads,
                    errors);

                // A unit that has left stock cannot be reversed: the reversal needs it back (MF100).
                for (var i = 0; i < errors.Count; i++)
                {
                    if (errors[i].Code == InventoryErrors.SerialNotInStock && errors[i].Args?.GetValueOrDefault("serial") is { } serial
                        && posting.Stock.FirstOrDefault(s => s.Serials?.Contains(serial) == true) is { } held)
                    {
                        errors[i] = new TypedError(
                            InventoryErrors.Insufficient,
                            $"Serial number {serial} of {held.ItemNo} has left stock at {held.LocationCode}; {posting.DocumentNo} cannot be reversed.",
                            "documentNo",
                            "no-negative-stock",
                            args: ErrorArgs.Of(("item", held.ItemNo), ("location", held.LocationCode), ("bin", held.Bin), ("lot", held.Lot), ("serial", serial), ("available", "0"), ("requested", "1")));
                    }
                    else if (errors[i].Code == InventoryErrors.Insufficient && errors[i].Field != "documentNo")
                    {
                        // Part of the output was sold (MF128): the posting as a whole cannot be reversed.
                        errors[i] = new TypedError(errors[i].Code, errors[i].Message, "documentNo", errors[i].Rule, errors[i].Suggestion, errors[i].Args);
                    }
                }

                break;
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var version = order.Movements + 1;
        var negated = posting.Lines.Select(l => l with { Quantity = -l.Quantity, Hours = -l.Hours, Value = Elements.Negate(l.Value), LabourHours = -l.LabourHours }).ToArray();
        var moved = plan?.Post(posting.DocumentNo, StockMovementKind.Reversal);
        var entry = posting.Entry.Select(l => l.Line(currency, -1m)).ToList();
        var inventory = moved?.Lines.Select(l => l.InventoryLine(posting.DocumentNo, currency)).ToList() ?? [];
        var difference = -(entry.Sum(l => l.Amount.Amount) + inventory.Sum(l => l.Amount.Amount));
        IReadOnlyList<ProductionPostedLine> rowLines = negated;
        if (moved is { Lines.Count: > 0 })
        {
            // Decided per line, not on the total: parts that add up to zero are posted too. A standard line differs by its own
            // rounding, which goes to its item's adjustment account.
            foreach (var rounding in moved.Lines.Where(l => l.Difference != 0m && l.AdjustmentAccount != wip).GroupBy(l => l.AdjustmentAccount, StringComparer.Ordinal))
            {
                var amount = rounding.Sum(l => l.Difference);
                entry.Add(Line(rounding.Key, amount, null, posting.DocumentNo, "difference", currency));
                difference -= amount;
            }

            // Any other take is valued at what its stream holds, V, not at the posted X (an output whose layer was taken, or
            // whose average moved): V − X belongs to the order (review M4, errata E18 and E63). It posts to WIP with the
            // order's reference and is a cost line of the order's reversal row, so the order's WIP still equals charged minus
            // attributed.
            if (difference != 0m)
            {
                entry.Add(Line(wip, difference, reference, posting.DocumentNo, "difference", currency));
                var next = negated.Length == 0 ? 1 : negated.Max(l => l.Line) + 1;
                rowLines = [.. negated, new ProductionPostedLine(next, null, null, null, null, 0m, 0m, new CostElements(Material: difference), null, null, null)];
            }
        }

        var refs = moved?.Lines.Select(l => (StockLineRef?)new StockLineRef(l.ItemNo, l.LocationCode, l.Version, l.Line)).ToArray() ?? [];
        var reversed = new ProductionPostingReversed(posting.DocumentNo, order.No, c.PostingDate, version) { Lines = negated, Kind = posting.Kind };
        var decision = Decision.Emit(ProductionStreams.Order(company, order.No), reversed)
            .AndSave(ProductionStreams.Posting(company, posting.DocumentNo), posting with { ReversedOn = c.PostingDate })
            .AndSave(
                ProductionStreams.Movement(company, order.No, version),
                new ProductionMovementRow(order.No, version, ProductionMovementKind.Reversal, c.PostingDate, posting.DocumentNo, rowLines)
                {
                    StockLines = refs,
                    // What each output's units took, so its reversal difference is its own (#910); a standard line's rounding is not the order's.
                    StockValues = posting.Kind == ProductionPostingKind.Output && moved is not null ? [.. moved.Lines.Select(l => -l.Value - l.Difference)] : [],
                    Reverses = posting.MovementVersion,
                    ReversedKind = posting.Kind,
                })
            .AndSave(ProductionStreams.Pending(company, order.No), new ProductionPendingRow(order.No, true));
        foreach (var e in moved?.Events ?? [])
        {
            decision = decision.AndEmit(e.Stream, e.Event);
        }

        var lines = entry.Concat(inventory).Where(l => l.Amount.Amount != 0m).ToArray();
        if (lines.Length > 0)
        {
            decision = decision.AndPost(new JournalEntry(c.PostingDate, lines, posting.DocumentNo));
        }

        if (posting.Kind == ProductionPostingKind.Time)
        {
            decision = FixedOverhead.AddAbsorption(company, order, c.PostingDate, negated, decision, reads);
        }

        if (posting.FixedHours.Count > 0)
        {
            // A reversal in the posting's own month nets into its hours; a reversal of an earlier month's posting is a
            // correction of the reversal's month, kept apart from its hours (#623, decision 97). The original month's row
            // and settlement are not touched.
            decision = FixedOverhead.Month(c.PostingDate) == FixedOverhead.Month(posting.PostingDate)
                ? FixedOverhead.AddHours(company, order.No, c.PostingDate, posting.FixedHours, -1m, decision, reads)
                : FixedOverhead.AddCorrection(company, order.No, c.PostingDate, posting.PostingDate, posting.FixedHours, decision, reads);
        }

        return CycleMembers.Index(company, order.No, c.PostingDate, CycleMembers.OfOrder(company, order, posting.Lines.Select(l => l.ItemNo), reads), decision);
    }

    // --- shared -----------------------------------------------------------------------------------------------------------

    /// <summary>The events, records, rows and entry of a posting.</summary>
    private static Decision Finish(
        CompanyId company,
        ProductionOrderState order,
        string no,
        ProductionPostingKind kind,
        DateOnly date,
        IReadOnlyList<ProductionPostedLine> posted,
        IReadOnlyList<ProductionStockLine> stock,
        IReadOnlyList<StockLineRef?> refs,
        List<JournalLine> entry,
        StockPostingResult? moved,
        List<JournalLine> inventory,
        IReadOnlyList<FixedOverheadHours> fixedHours,
        IReadOnlyList<ProductionPostedLine>? extraCostLines = null,
        IReadOnlyList<string>? cycleMembers = null)
    {
        var version = order.Movements + 1;
        var allLines = extraCostLines is { Count: > 0 } ? [.. posted, .. extraCostLines] : posted;
        var event_ = new ProductionPosted(no, order.No, kind, date, version, allLines);
        var currency = entry.Concat(inventory).FirstOrDefault()?.Amount.Currency;
        var decision = Decision.Emit(ProductionStreams.Order(company, order.No), event_)
            .AndSave(
                ProductionStreams.Posting(company, no),
                new ProductionPostingState(no, order.No, kind, date, null, allLines) { Stock = stock, Entry = [.. entry.Select(ProductionEntryLine.Of)], MovementVersion = version, FixedHours = fixedHours })
            .AndSave(ProductionStreams.Movement(company, order.No, version), new ProductionMovementRow(order.No, version, Map(kind), date, no, allLines) { StockLines = refs })
            .AndSave(ProductionStreams.Pending(company, order.No), new ProductionPendingRow(order.No, true));
        foreach (var e in moved?.Events ?? [])
        {
            decision = decision.AndEmit(e.Stream, e.Event);
        }

        var lines = entry.Concat(inventory).Where(l => l.Amount.Amount != 0m).ToArray();
        if (lines.Length > 0 && currency is not null)
        {
            decision = decision.AndPost(new JournalEntry(date, lines, no));
        }

        return CycleMembers.Index(company, order.No, date, cycleMembers ?? [], decision);
    }

    private static ProductionMovementKind Map(ProductionPostingKind kind) => kind switch
    {
        ProductionPostingKind.Consumption => ProductionMovementKind.Consumption,
        ProductionPostingKind.Time => ProductionMovementKind.Time,
        _ => ProductionMovementKind.Output,
    };

    /// <summary>The WIP debits of cost lines: per element and unit, with the production reference.</summary>
    private static void AddWip(List<JournalLine> entry, string wip, IReadOnlyList<ProductionPostedLine> posted, CostObjectRef reference, string no, Currency currency)
    {
        foreach (var unit in posted.Select(p => p.ForUnit).Distinct())
        {
            foreach (var element in Enum.GetValues<CostElement>())
            {
                var amount = posted.Where(p => p.ForUnit == unit).Sum(p => Elements.Get(p.Value, element));
                if (amount != 0m)
                {
                    entry.Add(Line(wip, amount, reference, no, WipText, currency));
                }
            }
        }
    }

    internal static JournalLine Line(string account, decimal amount, CostObjectRef? reference, string no, string text, Currency currency) =>
        new(account, new Money(amount, currency), Dimensions.None, Description: $"{no} {text}", CostObject: reference);

    /// <summary>A serial line split into one line per serial; any other line as it is.</summary>
    private static IEnumerable<(decimal Quantity, IReadOnlyList<string>? Serials)> Split(decimal quantity, IReadOnlyList<string>? serials)
    {
        if (serials is { Count: > 1 } && serials.Count == quantity)
        {
            foreach (var serial in serials)
            {
                yield return (1m, [serial]);
            }
        }
        else
        {
            yield return (quantity, serials);
        }
    }

    internal static TypedError? CheckUnit(CompanyId company, ProductionOrderState order, ProductionUnit unit, string at, IReadContext reads)
    {
        var item = order.Outputs.Any(o => o.ItemNo == unit.ItemNo) ? ManufacturingRules.Item(company, unit.ItemNo, reads) : null;
        var valid = item is not null
            && ((item.Tracking == ItemTracking.Serial && unit.Serial is not null && unit.Lot is null)
                || (item.Tracking == ItemTracking.Lot && unit.Lot is not null && unit.Serial is null));
        return valid ? null : new TypedError(
            ProductionErrors.UnitInvalid,
            $"{unit.ItemNo} is not an output of {order.No} tracked as named.",
            at + ".forUnit",
            "unit-of-output",
            args: ErrorArgs.Of(("item", unit.ItemNo)));
    }

    private static TypedError CapitalisationMissing(string field) => new(
        ProductionErrors.CapitalisationAccountMissing,
        "Consumption booked by nature needs a capitalisation account in the manufacturing settings.",
        field,
        "capitalisation-account-set",
        new SuggestedCommand(ManufacturingRules.Name<SetManufacturingSettings>(), "Set the capitalisation account."));

    /// <summary>A quantity as plain text without trailing zeros.</summary>
    internal static string Plain(decimal value) => ManufacturingRules.Number(value / 1.000000000000000000000000000000000m);

    /// <summary>The overhead rule versions valid on a date, with their codes.</summary>
    internal static IReadOnlyList<(OverheadRuleVersion Rule, string Code)> Rules(CompanyId company, DateOnly date, IReadContext reads)
    {
        var keys = reads.Get<RecordKeys>(ManufacturingStreams.OverheadRuleDirectory(company))?.Keys ?? [];
        var found = new List<(OverheadRuleVersion, string)>();
        foreach (var key in keys)
        {
            var rule = reads.Get<OverheadRuleState>(StreamId.For(ManufacturingStreams.OverheadRuleCategory, key));
            if (rule?.Versions.Where(v => v.ValidFrom <= date).MaxBy(v => v.ValidFrom) is { } valid)
            {
                found.Add((valid, rule.Code));
            }
        }

        return found;
    }

    private static IEnumerable<(OverheadRuleVersion Rule, string Code)> HourRules(CompanyId company, string workCenter, DateOnly date, IReadContext reads) =>
        Rules(company, date, reads).Where(r => r.Rule.Basis == OverheadBasis.WorkCenterHour && r.Rule.WorkCenterCode == workCenter);

    private static IReadOnlyList<OverheadRuleVersion> MaterialPercentRules(CompanyId company, ProductionOrderState order, DateOnly date, IReadContext reads) =>
        Scoped(company, order, date, OverheadBasis.MaterialPercent, reads);

    private static IReadOnlyList<OverheadRuleVersion> PerUnitRules(CompanyId company, ProductionOrderState order, DateOnly date, IReadContext reads) =>
        Scoped(company, order, date, OverheadBasis.PerUnit, reads);

    private static IReadOnlyList<OverheadRuleVersion> Scoped(CompanyId company, ProductionOrderState order, DateOnly date, OverheadBasis basis, IReadContext reads)
    {
        var group = order.ProductGroup ?? ManufacturingRules.Item(company, order.ItemNo, reads)?.ProductGroup;
        return [.. Rules(company, date, reads)
            .Select(r => r.Rule)
            .Where(r => r.Basis == basis && r.Scope is { } s && (s.ItemNo == order.ItemNo || (s.ItemNo is null && s.ProductGroup == group)))];
    }
}

/// <summary>Reads of Inventory records production needs.</summary>
internal static class InventoryStreamsRead
{
    /// <summary>The inventory posting setup of a product group, by a value read.</summary>
    public static InventoryPostingSetupState? Setup(CompanyId company, string group, IReadContext reads) =>
        FinanceCodes.IsValid(group) ? reads.Use<InventoryPostingSetupState, InventoryPostingSetupState?>(InventoryStreams.PostingSetup(company, group), s => s) : null;
}
