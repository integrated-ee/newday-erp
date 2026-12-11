using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The production order handlers (docs/specs/manufacturing.md, "Production orders"): create, change, release, cancel,
/// close, reopen and progress. Pure. The order stream <c>production-order/{company}:{no}</c> is folded from its events; each
/// release, change, progress, close and reopen also writes a production movement row with what the production cost
/// stream needs.
/// </summary>
internal static class ProductionOrders
{
    public static Decision Create(CreateProductionOrder c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var item = ManufacturingRules.Item(company, c.ItemNo, reads);
        if (item is null)
        {
            errors.Add(ManufacturingRules.ItemNotFound(c.ItemNo, "itemNo"));
        }
        else if (item.Blocked)
        {
            // A blocked item gets no new production order (planning MRP73b); its components are not checked (PE45).
            errors.Add(new TypedError(InventoryErrors.ItemBlocked, $"Item {item.No} is blocked.", "itemNo", "item-not-blocked", args: ErrorArgs.Of(("item", item.No))));
        }

        if (!ManufacturingRules.IsCode(c.LocationCode) || reads.Get<LocationState>(InventoryStreams.Location(company, c.LocationCode)) is null)
        {
            errors.Add(new TypedError(InventoryErrors.LocationNotFound, $"There is no location '{c.LocationCode}'.", "locationCode", "location-exists", args: ErrorArgs.Of(("location", c.LocationCode))));
        }

        BomVersionState? bom = null;
        var alternative = BomHandlers.AlternativeOf(c.BomAlternative ?? item?.DefaultBomAlternative);
        if (item is not null)
        {
            bom = ManufacturingRules.IsCode(alternative) ? BomHandlers.Used(reads.Get<BomState>(ManufacturingStreams.Bom(company, item.No, alternative)), c.StartDate) : null;
            if (bom is null)
            {
                errors.Add(new TypedError(
                    ProductionErrors.BomMissing,
                    $"{item.No} has no certified BOM version of alternative {alternative} valid on {ManufacturingRules.Day(c.StartDate)}.",
                    c.BomAlternative is null ? "itemNo" : "bomAlternative",
                    "certified-bom-on-start",
                    new SuggestedCommand(ManufacturingRules.Name<CertifyBomVersion>(), "Certify a BOM version valid on the start date."),
                    ErrorArgs.Of(("item", item.No), ("date", ManufacturingRules.Day(c.StartDate)), ("alternative", alternative))));
            }
            else if (item.CostingMethod is not (CostingMethod.Standard or CostingMethod.Fifo or CostingMethod.Specific) && !CycleMembers.IsMember(company, item.No, reads))
            {
                errors.Add(new TypedError(
                    ProductionErrors.AverageOutput,
                    $"{item.No} uses {item.CostingMethod} costing; an actual-cost output must use FIFO or specific costing.",
                    "itemNo",
                    "output-has-layers",
                    new SuggestedCommand("item.change-costing-method", "Change the item's costing method to FIFO."),
                    ErrorArgs.Of(("item", item.No))));
            }
        }

        // A co-product BOM is per batch (erratum E24): the order gives its batches, or a quantity of the primary output.
        var coProduct = bom?.Kind == BomKind.CoProduct;
        decimal? batches = null;
        if (coProduct)
        {
            var perBatch = bom!.Outputs.Count > 0 ? bom.Outputs[0].QuantityPerBatch : 1m;
            batches = c.Batches ?? (perBatch > 0m && c.Quantity > 0m ? ManufacturingRules.Round(c.Quantity / perBatch, ManufacturingRules.Decimals6) : null);
            if (batches is not { } b || !ManufacturingRules.Positive6(b))
            {
                errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "A co-product order needs a number of batches above 0 with at most 6 decimals.", c.Batches is null ? "quantity" : "batches", "batches-positive"));
            }
            BomHandlers.CheckAllocation(c.Allocation, bom!.Outputs, errors);
        }
        else if (!ManufacturingRules.Positive6(c.Quantity) || (item?.Tracking == ItemTracking.Serial && c.Quantity != decimal.Truncate(c.Quantity)))
        {
            errors.Add(QuantityInvalid());
        }
        else if (c.Batches is not null)
        {
            errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "Only a co-product order is planned in batches.", "batches", "batches-on-co-product-only"));
        }

        if (c.SourceRef is { Length: > PlannedLots.MaxSourceRef })
        {
            errors.Add(new TypedError(
                ProductionErrors.SourceRefInvalid,
                $"The source can be at most {PlannedLots.MaxSourceRef} characters.",
                "sourceRef",
                "max-length",
                new SuggestedCommand(ManufacturingRules.Name<CreateProductionOrder>(), $"Create the order with a source of at most {PlannedLots.MaxSourceRef} characters, or without one."),
                ErrorArgs.Of(("max", "50"))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var routing = BomHandlers.Used(reads.Get<RoutingState>(ManufacturingStreams.Routing(company, item!.No)), c.StartDate);
        var scale = batches ?? c.Quantity;
        var components = Components(bom!, c.LocationCode, scale);
        if (PlannedLots.Check(company, c.PlannedLots, components, reads) is { Count: > 0 } lotErrors)
        {
            return Decision.Refuse(lotErrors);
        }

        var operations = Operations(routing, scale);
        ProductionOutput[] outputs = coProduct
            ? [.. bom!.Outputs.Select((o, i) => new ProductionOutput(
                i + 1,
                o.ItemNo,
                ManufacturingRules.Round(o.QuantityPerBatch * scale, ManufacturingRules.Decimals6),
                o.Role,
                0m,
                o.Role == BomOutputRole.CoProduct ? null : o.FixedValue ?? 0m)
            {
                ReturnsComponent = o.Role == BomOutputRole.Returned ? o.ReturnsComponent : null,
                ProvisionalUnitCost = o.ProvisionalUnitCost ?? bom.ProvisionalUnitCost,
            })]
            : [new ProductionOutput(1, item.No, c.Quantity, BomOutputRole.CoProduct, 1m, null) { ProvisionalUnitCost = bom!.ProvisionalUnitCost }];
        if (coProduct)
        {
            var weights = Weights(bom!, c.Allocation, c.StartDate);
            outputs = [.. outputs.Select((o, i) => o with { Weight = weights[i] })];
        }

        var quantity = coProduct ? outputs[0].PlannedQuantity : c.Quantity;
        var series = InventoryNumberSeries.For(reads, ProductionNumberSeries.OrderKind, ProductionNumberSeries.Order, ManufacturingRules.Name<CreateProductionOrder>(), c.StartDate, null, c.LocationCode);
        return Decision.WithNumber(series, number =>
        {
            var no = number.Value;
            var created = new ProductionOrderCreated(no, item.No, c.LocationCode, c.StartDate, c.DueDate, quantity, c.Sharing, bom!.VersionCode, routing?.VersionCode, components, operations, outputs)
            {
                OverOutputTolerancePercent = bom.OverOutputTolerancePercent,
                BomAlternative = alternative == "1" ? null : alternative,
                Batches = batches,
                Allocation = c.Allocation,
                PlannedLots = [.. c.PlannedLots ?? []],
                SourceRef = string.IsNullOrWhiteSpace(c.SourceRef) ? null : c.SourceRef.Trim(),
            };
            return Decision.Emit(ProductionStreams.Order(company, no), created);
        });
    }

    /// <summary>
    /// A co-product order's weight per unit of each output (the Model, "Co-products and by-products"): sales value takes the
    /// price from the price list version valid on <paramref name="date"/>; physical and ratio take the order's override,
    /// else the BOM output's weight, else 1. By-products and returned outputs weigh 0: their fixed value is credited to the
    /// joint material instead.
    /// </summary>
    internal static decimal[] Weights(BomVersionState bom, BomAllocation? overriding, DateOnly date)
    {
        var allocation = overriding ?? bom.Allocation;
        var method = allocation?.Method ?? AllocationMethod.Physical;
        var prices = method == AllocationMethod.SalesValue
            ? (allocation?.PriceList ?? bom.Allocation?.PriceList ?? []).Where(v => v.ValidFrom <= date).OrderBy(v => v.ValidFrom).LastOrDefault()?.Prices ?? []
            : [];
        return [.. bom.Outputs.Select(o => o.Role != BomOutputRole.CoProduct
            ? 0m
            : method == AllocationMethod.SalesValue
                ? prices.FirstOrDefault(p => p.ItemNo == o.ItemNo)?.Price ?? 0m
                : overriding?.Weights?.FirstOrDefault(w => w.ItemNo == o.ItemNo)?.Weight ?? o.Weight ?? 1m)];
    }

    /// <summary>The co-products a sales-value allocation has no price for on <paramref name="date"/>.</summary>
    internal static IEnumerable<string> MissingPrices(BomVersionState bom, BomAllocation? overriding, DateOnly date)
    {
        var allocation = overriding ?? bom.Allocation;
        if (allocation?.Method != AllocationMethod.SalesValue)
        {
            return [];
        }

        var prices = (allocation.PriceList ?? bom.Allocation?.PriceList ?? []).Where(v => v.ValidFrom <= date).OrderBy(v => v.ValidFrom).LastOrDefault()?.Prices ?? [];
        return bom.Outputs.Where(o => o.Role == BomOutputRole.CoProduct && !prices.Any(p => p.ItemNo == o.ItemNo)).Select(o => o.ItemNo).Distinct(StringComparer.Ordinal);
    }

    /// <summary>The order's BOM version, of its alternative.</summary>
    internal static BomVersionState? BomOf(CompanyId company, ProductionOrderState order, IReadContext reads) =>
        reads.Get<BomState>(ManufacturingStreams.Bom(company, order.ItemNo, order.BomAlternative ?? "1"))?.Versions.FirstOrDefault(v => v.VersionCode == order.BomVersion);

    internal static ProductionComponent[] Components(BomVersionState bom, string location, decimal quantity) =>
        [.. bom.Lines.Select((l, i) => new ProductionComponent(
            i + 1,
            l.ComponentItemNo,
            l.LocationCode ?? location,
            ManufacturingRules.Round(l.QuantityPer * (1m + (l.ScrapPercent / 100m)) * quantity, ManufacturingRules.Decimals6)))];

    internal static ProductionOperation[] Operations(RoutingVersionState? routing, decimal quantity) =>
        [.. (routing?.Operations ?? []).Select(o => new ProductionOperation(
            o.OperationNo,
            o.WorkCenterCode,
            ManufacturingRules.Round(o.SetupHours + (o.RunHours * quantity), ManufacturingRules.Decimals6),
            o.CrewSize,
            o.SubcontractPrice))];

    public static Decision Change(ChangeProductionOrder c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(NotFound(c.OrderNo));
        }

        if (!CanChange(order))
        {
            return Decision.Refuse(order.Status == ProductionOrderStatus.Closed ? Closed(order.No) : NotReleased(order.No));
        }

        var errors = new List<TypedError>();
        var quantity = c.Quantity ?? order.Quantity;
        var item = ManufacturingRules.Item(company, order.ItemNo, reads);

        // A co-product order is planned in batches (erratum E39): its batches change, never its quantity.
        var coProduct = order.Batches is not null;
        var coBom = coProduct ? BomOf(company, order, reads) : null;
        if (coProduct && c.Quantity is not null)
        {
            errors.Add(new TypedError(
                ProductionErrors.CoProductQuantity,
                $"{order.No} is a co-product order planned in batches; change its batches, not its quantity.",
                "quantity",
                "co-product-change-batches",
                new SuggestedCommand(ManufacturingRules.Name<ChangeProductionOrder>(), "Change the order's batches."),
                ErrorArgs.Of(("order", order.No))));
        }
        else if (!coProduct && c.Batches is not null)
        {
            errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "Only a co-product order is planned in batches.", "batches", "batches-on-co-product-only"));
        }
        else if (c.Batches is { } b && !ManufacturingRules.Positive6(b))
        {
            errors.Add(new TypedError(ProductionErrors.QuantityInvalid, "A co-product order needs a number of batches above 0 with at most 6 decimals.", "batches", "batches-positive"));
        }

        ProductionOutput[] outputs = [.. order.Outputs.Select((o, i) => i == 0 ? o with { PlannedQuantity = quantity } : o)];
        if (coProduct && c.Batches is { } batches && errors.Count == 0)
        {
            if (coBom is null)
            {
                errors.Add(new TypedError(
                    ManufacturingErrors.BomNotFound,
                    $"BOM version {order.BomVersion} of {order.ItemNo} was not found.",
                    "batches",
                    "bom-version-exists",
                    args: ErrorArgs.Of(("item", order.ItemNo), ("version", order.BomVersion))));
            }
            else
            {
                outputs = [.. order.Outputs.Select((o, i) => i < coBom.Outputs.Count
                    ? o with { PlannedQuantity = ManufacturingRules.Round(coBom.Outputs[i].QuantityPerBatch * batches, ManufacturingRules.Decimals6) }
                    : o)];
                quantity = outputs[0].PlannedQuantity;
                foreach (var shortfall in outputs.Where(o => o.PlannedQuantity < o.OutputQuantity))
                {
                    errors.Add(new TypedError(
                        ProductionErrors.QuantityBelowOutput,
                        $"{order.No} has output {ManufacturingRules.Number(shortfall.OutputQuantity)} of {shortfall.ItemNo}; its batches cannot plan less.",
                        "batches",
                        "quantity-not-below-output",
                        args: ErrorArgs.Of(("output", ManufacturingRules.Number(shortfall.OutputQuantity)), ("item", shortfall.ItemNo))));
                }
            }
        }

        // The scale the BOM and routing are planned at: the batches of a co-product order, else the quantity.
        var scale = coProduct ? c.Batches : c.Quantity;
        if (c.Quantity is { } q && (!ManufacturingRules.Positive6(q) || (item?.Tracking == ItemTracking.Serial && q != decimal.Truncate(q))))
        {
            errors.Add(QuantityInvalid());
        }

        var output = order.Outputs.Count > 0 ? order.Outputs[0].OutputQuantity : 0m;
        if (c.Quantity is { } below && below < output)
        {
            errors.Add(new TypedError(
                ProductionErrors.QuantityBelowOutput,
                $"{order.No} has output {ManufacturingRules.Number(output)}; the quantity cannot go below it.",
                "quantity",
                "quantity-not-below-output",
                args: ErrorArgs.Of(("output", ManufacturingRules.Number(output)))));
        }

        if (order.Status == ProductionOrderStatus.Released && CheckDate(order, c.PostingDate, reads) is { } dateError)
        {
            errors.Add(dateError);
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        IReadOnlyList<ProductionComponent> components;
        if (c.Components is { } given)
        {
            components = [.. given.Select(g => new ProductionComponent(
                g.LineNo,
                g.ItemNo,
                g.LocationCode ?? order.LocationCode,
                g.ExpectedQuantity,
                order.Components.FirstOrDefault(o => o.LineNo == g.LineNo)?.ConsumedQuantity ?? 0m,
                order.Components.FirstOrDefault(o => o.LineNo == g.LineNo)?.Unplanned ?? false))];
        }
        else if (scale is { } byScale)
        {
            var bom = coBom ?? BomOf(company, order, reads);
            var planned = bom is null ? [] : Components(bom, order.LocationCode, byScale);
            components = [.. order.Components.Select(o => planned.FirstOrDefault(p => p.LineNo == o.LineNo && !o.Unplanned) is { } p
                ? o with { ExpectedQuantity = p.ExpectedQuantity }
                : o)];
        }
        else
        {
            components = order.Components;
        }

        IReadOnlyList<ProductionOperation> operations;
        if (c.Operations is { } ops)
        {
            operations = [.. ops.Select(g => new ProductionOperation(
                g.OperationNo,
                g.WorkCenterCode,
                g.ExpectedHours,
                g.CrewSize,
                g.SubcontractPrice,
                order.Operations.FirstOrDefault(o => o.OperationNo == g.OperationNo)?.ActualHours ?? 0m)
            {
                DoneQuantity = order.Operations.FirstOrDefault(o => o.OperationNo == g.OperationNo)?.DoneQuantity ?? 0m,
            })];
        }
        else if (scale is { } opScale && order.RoutingVersion is { } routingCode)
        {
            var routing = reads.Get<RoutingState>(ManufacturingStreams.Routing(company, order.ItemNo))?.Versions.FirstOrDefault(v => v.VersionCode == routingCode);
            var planned = Operations(routing, opScale);
            operations = [.. order.Operations.Select(o => planned.FirstOrDefault(p => p.OperationNo == o.OperationNo) is { } p ? o with { ExpectedHours = p.ExpectedHours } : o)];
        }
        else
        {
            operations = order.Operations;
        }

        var stream = ProductionStreams.Order(company, order.No);
        var changed = new ProductionOrderChanged(order.No, c.PostingDate, quantity, components, operations, outputs)
        {
            StartDate = c.StartDate,
            DueDate = c.DueDate,
            Batches = coProduct ? c.Batches : null,
            MovementVersion = order.Status == ProductionOrderStatus.Released ? order.Movements + 1 : 0,
            // The handler decides which planned lots the changed order keeps (PE50); the fold only copies them.
            PlannedLots = PlannedLots.Kept(order.PlannedLots, order.Components, components),
        };
        var decision = Decision.Emit(stream, changed);
        if (order.Status == ProductionOrderStatus.Released)
        {
            var next = Fold(order, changed)!;
            decision = decision.AndSave(
                ProductionStreams.Movement(company, order.No, changed.MovementVersion),
                new ProductionMovementRow(order.No, changed.MovementVersion, ProductionMovementKind.Change, c.PostingDate, null, []) { Detail = Detail(next, reads) });
            decision = Reservations.Resize(company, order, next, components, c.PostingDate, decision, reads);
        }

        return decision;
    }

    public static Decision Release(ReleaseProductionOrder c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(NotFound(c.OrderNo));
        }

        if (!CanRelease(order))
        {
            return Decision.Refuse(new TypedError(ProductionErrors.OrderNotDraft, $"{order.No} is {Wire(order.Status)}; only a draft is released.", "orderNo", "release-draft", args: ErrorArgs.Of(("order", order.No))));
        }

        var item = ManufacturingRules.Item(company, order.ItemNo, reads)!;
        var errors = new List<TypedError>();
        if (ManufacturingRules.CheckPeriod(company, c.PostingDate, ManufacturingRules.Name<ReleaseProductionOrder>(), reads) is { } period)
        {
            errors.Add(period);
        }

        CostSheet? sheet = null;
        string? costVersion = null;
        if (item.CostingMethod == CostingMethod.Standard)
        {
            var standard = reads.Get<StandardCostState>(StandardCostStreams.StandardCost(company, item.No));
            var active = standard?.ActiveVersion is { } activeCode ? standard.Entries.FirstOrDefault(e => e.VersionCode == activeCode) : null;
            if (active is null)
            {
                errors.Add(new TypedError(
                    InventoryErrors.ItemStandardCostMissing,
                    $"{item.No} is a standard item without an active standard.",
                    "orderNo",
                    "standard-active",
                    new SuggestedCommand(ManufacturingRules.Name<ActivateStandardCost>(), "Activate a standard for the item."),
                    ErrorArgs.Of(("item", item.No))));
            }
            else
            {
                sheet = active.Sheet ?? new CostSheet([], []);
                costVersion = active.VersionCode;
            }
        }

        var setup = reads.Get<ManufacturingPostingSetupState>(ManufacturingStreams.PostingSetup(company, item.ProductGroup));
        if (setup is null)
        {
            errors.Add(new TypedError(
                ManufacturingErrors.SetupMissing,
                $"Product group {item.ProductGroup} has no manufacturing posting setup.",
                "orderNo",
                "manufacturing-setup-exists",
                new SuggestedCommand(ManufacturingRules.Name<SetManufacturingPostingSetup>(), "Set the manufacturing posting setup of the group."),
                ErrorArgs.Of(("group", item.ProductGroup))));
        }

        // A sales-value co-product needs a price on the release date (M3): a missing one would weigh it 0.
        var coBom = order.Batches is not null && BomOf(company, order, reads) is { Kind: BomKind.CoProduct } found ? found : null;
        if (coBom is not null)
        {
            foreach (var missing in MissingPrices(coBom, order.Allocation, c.PostingDate))
            {
                errors.Add(new TypedError(
                    ProductionErrors.CoProductPriceMissing,
                    $"Co-product {missing} has no price in the price list valid on {ManufacturingRules.Day(c.PostingDate)}.",
                    "orderNo",
                    "sales-value-price-on-release",
                    new SuggestedCommand(ManufacturingRules.Name<SaveBomVersion>(), "Add the item's price to the BOM's price list."),
                    ErrorArgs.Of(("item", missing), ("date", ManufacturingRules.Day(c.PostingDate)), ("order", order.No))));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = ProductionStreams.Order(company, order.No);
        var version = order.Movements + 1;
        // A co-product order takes its weights on the release date: the price list version valid then (sales value).
        IReadOnlyList<decimal>? weights = coBom is not null ? Weights(coBom, order.Allocation, c.PostingDate) : null;
        var released = new ProductionOrderReleased(order.No, c.PostingDate, sheet, item.ProductGroup, setup!.WipAccount) { Setup = setup, MovementVersion = version, CostVersion = costVersion, OutputWeights = weights };
        var next = Fold(order, released)!;
        var decision = Decision.Emit(stream, released)
            .AndSave(ProductionStreams.Movement(company, order.No, version), new ProductionMovementRow(order.No, version, ProductionMovementKind.Release, c.PostingDate, null, []) { Detail = Detail(next, reads) })
            .AndSave(ProductionStreams.Pending(company, order.No), new ProductionPendingRow(order.No, true));
        return Reservations.ReserveAll(company, next, ReserveMaterialTrigger.Release, c.PostingDate, decision, reads);
    }

    public static Decision Cancel(CancelProductionOrder c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(NotFound(c.OrderNo));
        }

        if (!CanChange(order))
        {
            return Decision.Refuse(order.Status == ProductionOrderStatus.Closed ? Closed(order.No) : NotReleased(order.No));
        }

        if (!CanCancel(order))
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.OrderHasPostings,
                $"{order.No} has postings and cannot be cancelled; close it instead.",
                "orderNo",
                "cancel-without-postings",
                new SuggestedCommand(ManufacturingRules.Name<CloseProductionOrder>(), "Close the order."),
                ErrorArgs.Of(("order", order.No))));
        }

        var decision = Decision.Emit(ProductionStreams.Order(company, order.No), new ProductionOrderCancelled(order.No));
        return Reservations.ReleaseAll(company, order, decision, reads);
    }

    public static Decision Close(CloseProductionOrder c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(NotFound(c.OrderNo));
        }

        if (!IsReleased(order))
        {
            return Decision.Refuse(order.Status == ProductionOrderStatus.Closed
                ? Closed(order.No)
                : new TypedError(
                    ProductionErrors.OrderNotReleased,
                    $"{order.No} is {Wire(order.Status)}; only a released order is closed.",
                    "orderNo",
                    "close-released",
                    new SuggestedCommand(ManufacturingRules.Name<CancelProductionOrder>(), "Cancel the draft instead."),
                    ErrorArgs.Of(("order", order.No))));
        }

        if (order.LastDate is { } last && c.PostingDate < last)
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.CloseBeforePosting,
                $"{order.No}'s last posting is on {ManufacturingRules.Day(last)}; the close cannot be dated before it.",
                "postingDate",
                "close-after-postings",
                args: ErrorArgs.Of(("lastDate", ManufacturingRules.Day(last)))));
        }

        if (ManufacturingRules.CheckPeriod(company, c.PostingDate, ManufacturingRules.Name<CloseProductionOrder>(), reads) is { } period)
        {
            return Decision.Refuse(period);
        }

        var version = order.Movements + 1;
        var closed = new ProductionOrderClosed(order.No, c.PostingDate) { MovementVersion = version };
        var next = Fold(order, closed)!;
        var decision = Decision.Emit(ProductionStreams.Order(company, order.No), closed)
            .AndSave(ProductionStreams.Movement(company, order.No, version), new ProductionMovementRow(order.No, version, ProductionMovementKind.Close, c.PostingDate, null, []) { Detail = Detail(next, reads) });
        return Reservations.ReleaseAll(company, order, decision, reads);
    }

    public static Decision Reopen(ReopenProductionOrder c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(NotFound(c.OrderNo));
        }

        if (!CanReopen(order))
        {
            return Decision.Refuse(new TypedError(ProductionErrors.OrderNotClosed, $"{order.No} is not closed.", "orderNo", "reopen-closed", args: ErrorArgs.Of(("order", order.No))));
        }

        if (order.LastDate is { } last && c.PostingDate < last)
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.ReopenBeforeClose,
                $"{order.No} was closed on {ManufacturingRules.Day(last)}; it cannot be reopened before that.",
                "postingDate",
                "reopen-after-close",
                args: ErrorArgs.Of(("lastDate", ManufacturingRules.Day(last)))));
        }

        if (ManufacturingRules.CheckPeriod(company, c.PostingDate, ManufacturingRules.Name<ReopenProductionOrder>(), reads) is { } period)
        {
            return Decision.Refuse(period);
        }

        var version = order.Movements + 1;
        var reopened = new ProductionOrderReopened(order.No, c.PostingDate) { MovementVersion = version };
        var next = Fold(order, reopened)!;
        var decision = Decision.Emit(ProductionStreams.Order(company, order.No), reopened)
            .AndSave(ProductionStreams.Movement(company, order.No, version), new ProductionMovementRow(order.No, version, ProductionMovementKind.Reopen, c.PostingDate, null, []) { Detail = Detail(next, reads) })
            .AndSave(ProductionStreams.Pending(company, order.No), new ProductionPendingRow(order.No, true));
        return Reservations.ReserveAll(company, next, ReserveMaterialTrigger.Reopen, c.PostingDate, decision, reads);
    }

    public static Decision ReportProgress(ReportProductionProgress c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(NotFound(c.OrderNo));
        }

        if (CheckPostable(order) is { } status)
        {
            return Decision.Refuse(status);
        }

        if (!UsesProgress(order))
        {
            return Decision.Refuse(new TypedError(ProductionErrors.ProgressNotUsed, $"{order.No} shares cost by plan; progress is not used.", "orderNo", "progress-equivalent-units", args: ErrorArgs.Of(("order", order.No))));
        }

        if (c.Progress < 0m || c.Progress > 1m || ManufacturingRules.Decimals(c.Progress) > 6)
        {
            return Decision.Refuse(new TypedError(ProductionErrors.ProgressInvalid, "Progress is between 0 and 1 with at most 6 decimals.", "progress", "progress-fraction"));
        }

        if (CheckDate(order, c.PostingDate, reads) is { } dateError)
        {
            return Decision.Refuse(dateError);
        }

        var version = order.Movements + 1;
        var reported = new ProductionProgressReported(order.No, c.PostingDate, c.Progress) { MovementVersion = version };
        var next = Fold(order, reported)!;
        return Decision.Emit(ProductionStreams.Order(company, order.No), reported)
            .AndSave(ProductionStreams.Movement(company, order.No, version), new ProductionMovementRow(order.No, version, ProductionMovementKind.Progress, c.PostingDate, null, []) { Detail = Detail(next, reads) });
    }

    // --- shared checks ------------------------------------------------------------------------------------------------

    internal static ProductionOrderState? Load(CompanyId company, string? no, IReadContext reads) =>
        string.IsNullOrEmpty(no) ? null : reads.Get<ProductionOrderState>(ProductionStreams.Order(company, no));

    internal static TypedError NotFound(string? no) => new(ProductionErrors.OrderNotFound, $"There is no production order '{no}'.", "orderNo", "order-exists", args: ErrorArgs.Of(("order", no)));

    internal static TypedError NotReleased(string no) => new(
        ProductionErrors.OrderNotReleased,
        $"{no} is not released.",
        "orderNo",
        "order-released",
        new SuggestedCommand(ManufacturingRules.Name<ReleaseProductionOrder>(), "Release the order first."),
        ErrorArgs.Of(("order", no)));

    internal static TypedError Closed(string no, string field = "orderNo") => new(
        ProductionErrors.OrderClosed,
        $"{no} is closed.",
        field,
        "order-open",
        new SuggestedCommand(ManufacturingRules.Name<ReopenProductionOrder>(), "Reopen the order."),
        ErrorArgs.Of(("order", no)));

    internal static TypedError QuantityInvalid() =>
        new(ProductionErrors.QuantityInvalid, "The quantity must be above 0 with at most 6 decimals, whole for serial outputs.", "quantity", "quantity-positive");

    // The status predicates the handlers check before they refuse; the production-order record's hidden flags and action
    // conditions call the same functions (production-web.md, "Hidden members"), never a copy of the rule.

    /// <summary>True when the order may be changed (and is not refused cancel for its status): draft or released.</summary>
    internal static bool CanChange(ProductionOrderState order) => order.Status is ProductionOrderStatus.Draft or ProductionOrderStatus.Released;

    /// <summary>True when the order may be cancelled: draft or released with no posting ever.</summary>
    internal static bool CanCancel(ProductionOrderState order) => CanChange(order) && !order.HasPostings;

    /// <summary>True when the order may be released: a draft.</summary>
    internal static bool CanRelease(ProductionOrderState order) => order.Status == ProductionOrderStatus.Draft;

    /// <summary>True when the order takes postings, reservations and a close: released.</summary>
    internal static bool IsReleased(ProductionOrderState order) => order.Status == ProductionOrderStatus.Released;

    /// <summary>True when the order may be reopened: closed.</summary>
    internal static bool CanReopen(ProductionOrderState order) => order.Status == ProductionOrderStatus.Closed;

    /// <summary>True when the order shares cost by equivalent units, so progress is reported on it.</summary>
    internal static bool UsesProgress(ProductionOrderState order) => order.Sharing == ProductionSharing.EquivalentUnits;

    /// <summary>True when progress may be reported now: released and in equivalent units.</summary>
    internal static bool CanReportProgress(ProductionOrderState order) => IsReleased(order) && UsesProgress(order);

    /// <summary>The status refusal of a posting, or null when the order is released.</summary>
    internal static TypedError? CheckPostable(ProductionOrderState order) => order.Status switch
    {
        ProductionOrderStatus.Released => null,
        ProductionOrderStatus.Closed => Closed(order.No),
        _ => NotReleased(order.No),
    };

    /// <summary>The date refusal of a posting: before the start, backdated, or a closed period; null when the date is fine.</summary>
    internal static TypedError? CheckDate(ProductionOrderState order, DateOnly date, IReadContext reads, string? commandName = null)
    {
        if (date < order.StartDate)
        {
            return new TypedError(
                ProductionErrors.PostingBeforeOrder,
                $"{order.No} starts on {ManufacturingRules.Day(order.StartDate)}; a posting cannot be dated before it.",
                "postingDate",
                "posting-after-start",
                args: ErrorArgs.Of(("startDate", ManufacturingRules.Day(order.StartDate))));
        }

        if (order.LastDate is { } last && date < last)
        {
            return new TypedError(
                ProductionErrors.Backdated,
                $"The order already has a posting on {ManufacturingRules.Day(last)}; post on or after that date.",
                "postingDate",
                "posting-not-backdated",
                args: ErrorArgs.Of(("lastDate", ManufacturingRules.Day(last))));
        }

        return commandName is null ? null : ManufacturingRules.CheckPeriod(reads.Context.Company, date, commandName, reads);
    }

    internal static string Wire(ProductionOrderStatus status) => status switch
    {
        ProductionOrderStatus.Draft => "draft",
        ProductionOrderStatus.Released => "released",
        ProductionOrderStatus.Closed => "closed",
        _ => "cancelled",
    };

    /// <summary>What a movement row carries of the order.</summary>
    internal static ProductionMovementDetail Detail(ProductionOrderState order, IReadContext reads)
    {
        var company = reads.Context.Company;
        var item = ManufacturingRules.Item(company, order.ItemNo, reads);
        var allowances = new List<ProductionAllowance>();
        var bom = BomOf(company, order, reads);
        for (var i = 0; i < (bom?.Lines.Count ?? 0); i++)
        {
            var line = bom!.Lines[i];
            allowances.Add(new ProductionAllowance(i + 1, null, line.QuantityPer * (1m + (line.ScrapPercent / 100m)), 0m, line.AbnormalTolerancePercent));
        }

        if (order.RoutingVersion is { } routingCode
            && reads.Get<RoutingState>(ManufacturingStreams.Routing(company, order.ItemNo))?.Versions.FirstOrDefault(v => v.VersionCode == routingCode) is { } routing)
        {
            foreach (var operation in routing.Operations)
            {
                allowances.Add(new ProductionAllowance(null, operation.OperationNo, operation.RunHours, operation.SetupHours, operation.AbnormalTolerancePercent));
            }
        }

        return new ProductionMovementDetail(
            order.Sharing,
            order.Outputs,
            order.CostSheet,
            order.Setup,
            item?.CostingMethod == CostingMethod.Standard,
            allowances,
            order.Progress,
            Dimensions.None,
            order.ProductGroup ?? item?.ProductGroup ?? string.Empty)
        {
            CostVersion = order.CostVersion,
            Batches = order.Batches,
        };
    }

    // --- the order stream's fold ----------------------------------------------------------------------------------------

    public static ProductionOrderState? Fold(ProductionOrderState? state, Event e) => e switch
    {
        ProductionOrderCreated c => new ProductionOrderState(
            c.OrderNo, c.ItemNo, c.LocationCode, ProductionOrderStatus.Draft, c.StartDate, c.DueDate, c.Quantity, c.Sharing, c.BomVersion, c.RoutingVersion,
            c.Components, c.Operations, c.Outputs, null, null, c.OverOutputTolerancePercent)
        {
            BomAlternative = c.BomAlternative,
            Batches = c.Batches,
            Allocation = c.Allocation,
            PlannedLots = c.PlannedLots ?? [],
            SourceRef = c.SourceRef,
        },
        ProductionOrderChanged c when state is not null => state with
        {
            Quantity = c.Quantity,
            Components = c.Components,
            // Events written before PE50 carry no planned lots: their kept lots are computed as the handler then did.
            PlannedLots = c.PlannedLots ?? PlannedLots.Kept(state.PlannedLots, state.Components, c.Components),
            Operations = c.Operations,
            Outputs = c.Outputs,
            Batches = c.Batches ?? state.Batches,
            StartDate = c.StartDate ?? state.StartDate,
            DueDate = c.DueDate ?? state.DueDate,
            LastDate = state.Status == ProductionOrderStatus.Released ? Later(state.LastDate, c.PostingDate) : state.LastDate,
            Movements = c.MovementVersion > 0 ? c.MovementVersion : state.Movements,
        },
        ProductionOrderReleased r when state is not null => state with
        {
            Status = ProductionOrderStatus.Released,
            CostSheet = r.CostSheet,
            CostVersion = r.CostVersion,
            Outputs = r.OutputWeights is { } w && w.Count == state.Outputs.Count ? [.. state.Outputs.Select((o, i) => o with { Weight = w[i] })] : state.Outputs,
            Setup = r.Setup,
            ProductGroup = r.ProductGroup,
            LastDate = Later(state.LastDate, r.PostingDate),
            Movements = r.MovementVersion,
        },
        ProductionOrderCancelled when state is not null => state with { Status = ProductionOrderStatus.Cancelled },
        ProductionOrderClosed cl when state is not null => state with { Status = ProductionOrderStatus.Closed, LastDate = Later(state.LastDate, cl.PostingDate), Movements = cl.MovementVersion },
        ProductionOrderReopened ro when state is not null => state with { Status = ProductionOrderStatus.Released, LastDate = Later(state.LastDate, ro.PostingDate), Movements = ro.MovementVersion },
        ProductionProgressReported p when state is not null => state with { Progress = p.Progress, LastDate = Later(state.LastDate, p.PostingDate), Movements = p.MovementVersion },
        ProductionPosted p when state is not null => Apply(state, p.Kind, p.Lines, 1m) with
        {
            HasPostings = true,
            LastDate = Later(state.LastDate, p.PostingDate),
            Movements = p.MovementVersion,
        },
        ProductionPostingReversed r when state is not null => Apply(state, r.Kind, r.Lines, 1m) with
        {
            LastDate = Later(state.LastDate, r.PostingDate),
            Movements = r.MovementVersion,
        },
        ProductionSubcontractReceived r when state is not null => Subcontracted(state, r.OperationNo, r.Quantity, r.Value, r.ForUnit, r.PostingDate, r.MovementVersion),
        ProductionSubcontractReceiptReversed r when state is not null => Subcontracted(state, r.OperationNo, -r.Quantity, -r.Value, r.ForUnit, r.PostingDate, r.MovementVersion),
        ProductionSubcontractInvoiced i when state is not null => Subcontracted(state, i.OperationNo, 0m, i.Difference, i.ForUnit, null, i.MovementVersion),
        ProductionMaterialReserved m when state is not null => state with
        {
            Reservations = Reservations.Put(state.Reservations, new ProductionReservationLine(m.ComponentLineNo, m.Quantity, m.Shortage, m.Rule)),
        },
        ProductionReservationReleased rr when state is not null => state with
        {
            Reservations = [.. state.Reservations.Where(r => r.ComponentLineNo != rr.ComponentLineNo)],
        },
        _ => state,
    };

    private static DateOnly? Later(DateOnly? a, DateOnly b) => a is { } x && x > b ? x : b;

    /// <summary>
    /// A subcontract receipt (or its reversal, negated, or an invoice difference with no quantity) on the order: the
    /// operation's done quantity and the posted subcontracting cost, shared or the named unit's (docs/specs/manufacturing.md M4).
    /// An invoice difference (<paramref name="date"/> null) does not move the order's last date: it is dated by the invoice,
    /// which never waits for production, and must not make later postings backdated (review M2, erratum E65).
    /// </summary>
    private static ProductionOrderState Subcontracted(ProductionOrderState state, int operationNo, decimal quantity, decimal value, ProductionUnit? unit, DateOnly? date, long version)
    {
        var operations = state.Operations.Select(o => o.OperationNo == operationNo ? o with { DoneQuantity = o.DoneQuantity + quantity } : o).ToArray();
        var cost = new CostElements(Subcontracting: value);
        return state with
        {
            Operations = operations,
            PostedShared = unit is null ? Elements.Add(state.PostedShared, cost) : state.PostedShared,
            PostedUnits = unit is null ? state.PostedUnits : AddUnit([.. state.PostedUnits], unit, cost),
            HasPostings = true,
            LastDate = date is { } d ? Later(state.LastDate, d) : state.LastDate,
            Movements = version,
        };
    }

    /// <summary>Adds posted (or reversed, negated) lines to the order's totals.</summary>
    private static ProductionOrderState Apply(ProductionOrderState state, ProductionPostingKind kind, IReadOnlyList<ProductionPostedLine> lines, decimal sign)
    {
        var components = state.Components.ToList();
        var operations = state.Operations.ToList();
        var outputs = state.Outputs.ToList();
        var shared = state.PostedShared;
        var units = state.PostedUnits.ToList();
        var outputUnits = state.OutputUnits.ToList();
        var postedOutputs = state.PostedOutputs;
        var weight = state.PostedWeight;
        var byProducts = state.PostedByProducts;
        var consumed = state.PostedComponents.ToList();
        var returned = state.PostedReturned.ToList();
        foreach (var line in lines)
        {
            switch (kind)
            {
                case ProductionPostingKind.Consumption:
                    if (line.ItemNo is { } consumedItem)
                    {
                        consumed = AddTotal(consumed, consumedItem, sign * line.Quantity, sign * line.Value.Total);
                    }

                    var index = components.FindIndex(c => c.LineNo == line.ComponentLineNo);
                    if (index >= 0)
                    {
                        components[index] = components[index] with { ConsumedQuantity = components[index].ConsumedQuantity + (sign * line.Quantity) };
                    }
                    else if (line.ComponentLineNo is { } no)
                    {
                        components.Add(new ProductionComponent(no, line.ItemNo!, state.LocationCode, 0m, sign * line.Quantity, true));
                    }

                    break;

                case ProductionPostingKind.Time:
                    var op = operations.FindIndex(o => o.OperationNo == line.OperationNo);
                    if (op >= 0)
                    {
                        operations[op] = operations[op] with { ActualHours = operations[op].ActualHours + (sign * line.Hours) };
                    }

                    break;

                case ProductionPostingKind.Output:
                    var output = outputs.FindIndex(o => o.LineNo == (line.OutputLineNo ?? 1));
                    if (output >= 0)
                    {
                        outputs[output] = outputs[output] with { OutputQuantity = outputs[output].OutputQuantity + (sign * line.Quantity) };
                        weight += sign * line.Quantity * outputs[output].Weight;
                        if (outputs[output].Role != BomOutputRole.CoProduct || line.CycleOutput)
                        {
                            byProducts += sign * line.Value.Total;
                        }

                        if (outputs[output].Role == BomOutputRole.Returned && outputs[output].ReturnsComponent is { } component)
                        {
                            returned = AddTotal(returned, component, sign * line.Quantity, sign * line.Value.Total);
                        }
                    }

                    postedOutputs += sign * line.Value.Total;
                    if (UnitOf(line) is { } unit)
                    {
                        outputUnits = AddUnit(outputUnits, unit, new CostElements(Material: sign * line.Quantity));
                    }

                    continue;
            }

            if (line.ForUnit is { } forUnit)
            {
                units = AddUnit(units, forUnit, Elements.Negate(Elements.Negate(line.Value)));
            }
            else
            {
                shared = Elements.Add(shared, line.Value);
            }
        }

        return state with
        {
            Components = components,
            Operations = operations,
            Outputs = outputs,
            PostedShared = shared,
            PostedUnits = units,
            PostedOutputs = postedOutputs,
            PostedWeight = weight,
            PostedByProducts = byProducts,
            OutputUnits = outputUnits,
            PostedComponents = consumed,
            PostedReturned = returned,
        };
    }

    private static List<ProductionItemTotal> AddTotal(List<ProductionItemTotal> totals, string item, decimal quantity, decimal value)
    {
        var index = totals.FindIndex(t => t.ItemNo == item);
        if (index >= 0)
        {
            totals[index] = totals[index] with { Quantity = totals[index].Quantity + quantity, Value = totals[index].Value + value };
        }
        else
        {
            totals.Add(new ProductionItemTotal(item, quantity, value));
        }

        return totals;
    }

    /// <summary>The unit an output line is (its lot or serial), or null for an untracked output.</summary>
    internal static ProductionUnit? UnitOf(ProductionPostedLine line) =>
        line.ItemNo is null ? null
        : line.Serials is [var serial] ? new ProductionUnit(line.ItemNo, Serial: serial)
        : line.Lot is { } lot ? new ProductionUnit(line.ItemNo, Lot: lot)
        : null;

    internal static List<ProductionUnitPool> AddUnit(List<ProductionUnitPool> pools, ProductionUnit unit, CostElements value)
    {
        var copy = pools.ToList();
        var index = copy.FindIndex(p => p.Unit == unit);
        if (index >= 0)
        {
            copy[index] = copy[index] with { Pool = Elements.Add(copy[index].Pool, value) };
        }
        else
        {
            copy.Add(new ProductionUnitPool(unit, value));
        }

        return copy;
    }
}
