using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// Material reservations of production orders (docs/specs/manufacturing.md, "Material reservations", I-M8). The quantities
/// live on Inventory's stock streams (<see cref="StockReservations"/>), so every change reads and writes the stream with a
/// version read; the order's stream records what each change reserved and its shortage.
/// </summary>
internal static class Reservations
{
    /// <summary>A reservation line put into the order's list, replacing the component line's earlier one.</summary>
    public static IReadOnlyList<ProductionReservationLine> Put(IReadOnlyList<ProductionReservationLine> list, ProductionReservationLine line) =>
        [.. list.Where(r => r.ComponentLineNo != line.ComponentLineNo), line];

    /// <summary>A component line's open quantity: expected − consumed, at least 0.</summary>
    public static decimal Open(ProductionComponent component) => Math.Max(0m, component.ExpectedQuantity - component.ConsumedQuantity);

    /// <summary>
    /// Release and reopen: each planned component line with something open reserves what the company's reservation rule
    /// answers (<see cref="ManufacturingSlots.ReserveMaterial"/>, docs/specs/reservation-due-date-numbering-rules.md
    /// decision 8), asked per line in line order over the free stock after the earlier lines. The built-in rule reserves
    /// the planned lots first, each up to min(planned, that lot's available) (docs/specs/planning.md P3), then min(what is
    /// still open, available) of any lot at its location; the rest is the line's shortage. Never refuses for want of stock.
    /// </summary>
    public static Decision ReserveAll(CompanyId company, ProductionOrderState order, ReserveMaterialTrigger trigger, DateOnly postingDate, Decision decision, IReadContext reads)
    {
        var work = new StockReservations(company, reads);
        var stream = ProductionStreams.Order(company, order.No);
        foreach (var component in order.Components.Where(x => !x.Unplanned))
        {
            var open = Open(component);
            if (open == 0m)
            {
                continue;
            }

            var request = ReservationFacts.Gather(company, trigger, order, component, postingDate, work);
            var lots = reads.Provide(ManufacturingSlots.ReserveMaterial, request).Lots;
            var total = lots.Sum(l => l.Quantity);
            work.Set(component.ItemNo, component.LocationCode, order.No, component.LineNo, lots);
            var single = lots.Select(l => l.Lot).Distinct().Count() == 1 ? lots[0].Lot : null;
            decision = decision.AndEmit(
                stream,
                new ProductionMaterialReserved(order.No, component.LineNo, component.ItemNo, component.LocationCode, total, single, open - total) { Rule = ReservationRules.Bound(reads) });
        }

        return work.AddTo(decision);
    }

    /// <summary>Close and cancel: every component line's reservation goes to 0.</summary>
    public static Decision ReleaseAll(CompanyId company, ProductionOrderState order, Decision decision, IReadContext reads)
    {
        var work = new StockReservations(company, reads);
        var stream = ProductionStreams.Order(company, order.No);
        foreach (var component in order.Components)
        {
            if (work.Of(component.ItemNo, component.LocationCode, order.No, component.LineNo).Count > 0 || order.Reservations.Any(r => r.ComponentLineNo == component.LineNo))
            {
                work.Set(component.ItemNo, component.LocationCode, order.No, component.LineNo, []);
                decision = decision.AndEmit(stream, new ProductionReservationReleased(order.No, component.LineNo));
            }
        }

        return work.AddTo(decision);
    }

    /// <summary>
    /// A quantity change of a released order: a line's reservation is lowered to its new open quantity (no lot first, then
    /// lots in ordinal order); a line below its new open quantity is raised by what the company's reservation rule answers
    /// (trigger change; the built-in rule adds what is open and available, of no lot). <paramref name="changed"/> is the
    /// order as the change leaves it, for the rule's request.
    /// </summary>
    public static Decision Resize(CompanyId company, ProductionOrderState order, ProductionOrderState changed, IReadOnlyList<ProductionComponent> components, DateOnly postingDate, Decision decision, IReadContext reads)
    {
        var work = new StockReservations(company, reads);
        var stream = ProductionStreams.Order(company, order.No);
        foreach (var component in components.Where(x => !x.Unplanned))
        {
            var open = Open(component);
            var lots = work.Of(component.ItemNo, component.LocationCode, order.No, component.LineNo);
            var held = lots.Sum(l => l.Quantity);
            var before = order.Reservations.FirstOrDefault(r => r.ComponentLineNo == component.LineNo);
            string? rule = null;
            if (held > open)
            {
                work.DrawDown(component.ItemNo, component.LocationCode, order.No, component.LineNo, null, held - open);
            }
            else if (held < open)
            {
                var request = ReservationFacts.Gather(company, ReserveMaterialTrigger.Change, changed, component, postingDate, work);
                work.Set(component.ItemNo, component.LocationCode, order.No, component.LineNo, reads.Provide(ManufacturingSlots.ReserveMaterial, request).Lots);
                rule = ReservationRules.Bound(reads);
            }

            var now = work.Of(component.ItemNo, component.LocationCode, order.No, component.LineNo);
            var quantity = now.Sum(l => l.Quantity);
            if (before is not null && before.Quantity == quantity && before.Shortage == open - quantity)
            {
                continue;
            }

            decision = decision.AndEmit(stream, new ProductionMaterialReserved(
                order.No, component.LineNo, component.ItemNo, component.LocationCode, quantity, now.Count == 1 ? now[0].Lot : null, open - quantity) { Rule = rule });
        }

        return work.AddTo(decision);
    }

    /// <summary>
    /// The reservation a consumption line may use besides what is available (I-M8, "own consumption"): the component
    /// line's reservation at the line's location; null for an unplanned line.
    /// </summary>
    public static IReadOnlyList<LotReservation>? Own(StockReservations work, ProductionOrderState order, int componentLine, string item, string location) =>
        order.Components.Any(x => x.LineNo == componentLine && x.ItemNo == item) ? work.Of(item, location, order.No, componentLine) : null;

    /// <summary><c>production.reserve</c>: sets a component line's reservation to the quantity, of one lot or of any.</summary>
    public static Decision Reserve(ReserveProductionMaterial c, IReadContext reads)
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

        if (order.Components.FirstOrDefault(x => x.LineNo == c.ComponentLineNo) is not { } component)
        {
            return Decision.Refuse(ComponentNotFound(order.No, c.ComponentLineNo));
        }

        if (!ManufacturingRules.NonNegative6(c.Quantity))
        {
            return Decision.Refuse(ProductionOrders.QuantityInvalid());
        }

        var open = Open(component);
        if (c.Quantity > open)
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.ReservationOverExpected,
                $"Line {c.ComponentLineNo} of {order.No} has {Plain(open)} open; it cannot reserve {Plain(c.Quantity)}.",
                "quantity",
                "reservation-within-open",
                args: ErrorArgs.Of(("open", Plain(open)), ("requested", Plain(c.Quantity)))));
        }

        var lot = string.IsNullOrWhiteSpace(c.Lot) ? null : c.Lot;
        var work = new StockReservations(company, reads);
        var available = work.Available(component.ItemNo, component.LocationCode, order.No, component.LineNo, lot);
        if (c.Quantity > available)
        {
            return Decision.Refuse(new TypedError(
                ProductionErrors.ReservationUnavailable,
                $"{Plain(available)} of {component.ItemNo}{(lot is null ? "" : " lot " + lot)} is available at {component.LocationCode}.",
                "quantity",
                "reservation-within-available",
                args: ErrorArgs.Of(("available", Plain(available)), ("item", component.ItemNo), ("location", component.LocationCode), ("lot", lot))));
        }

        work.Set(component.ItemNo, component.LocationCode, order.No, component.LineNo, [new LotReservation(lot, c.Quantity)]);
        var decision = Decision.Emit(
            ProductionStreams.Order(company, order.No),
            new ProductionMaterialReserved(order.No, component.LineNo, component.ItemNo, component.LocationCode, c.Quantity, lot, open - c.Quantity));
        return work.AddTo(decision);
    }

    /// <summary><c>production.release-reservation</c>: sets a component line's reservation to 0.</summary>
    public static Decision ReleaseReservation(ReleaseProductionReservation c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (ProductionOrders.Load(company, c.OrderNo, reads) is not { } order)
        {
            return Decision.Refuse(ProductionOrders.NotFound(c.OrderNo));
        }

        if (order.Components.FirstOrDefault(x => x.LineNo == c.ComponentLineNo) is not { } component)
        {
            return Decision.Refuse(ComponentNotFound(order.No, c.ComponentLineNo));
        }

        var work = new StockReservations(company, reads);
        work.Set(component.ItemNo, component.LocationCode, order.No, component.LineNo, []);
        return work.AddTo(Decision.Emit(ProductionStreams.Order(company, order.No), new ProductionReservationReleased(order.No, component.LineNo)));
    }

    private static string Plain(decimal value) => ManufacturingRules.Number(value / 1.000000000000000000000000000000000m);

    private static TypedError ComponentNotFound(string orderNo, int lineNo) => new(
        ProductionErrors.ComponentNotFound,
        $"{orderNo} has no component line {lineNo}.",
        "componentLineNo",
        "component-on-order",
        args: ErrorArgs.Of(("line", ManufacturingRules.Number(lineNo))));
}
