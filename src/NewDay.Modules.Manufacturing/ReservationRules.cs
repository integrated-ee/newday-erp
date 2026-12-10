using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

// The material reservation rule (docs/specs/reservation-due-date-numbering-rules.md Model §1, #549, ADR 0041 item 5): the
// decision rule manufacturing.reserve-material, its records, the built-in rule, the check, the gatherer and the shipped
// provider manufacturing.reserve-none.

/// <summary>Why <c>manufacturing.reserve-material</c> is asked.</summary>
public enum ReserveMaterialTrigger
{
    /// <summary><c>production.release-order</c>.</summary>
    Release,

    /// <summary><c>production.reopen-order</c>.</summary>
    Reopen,

    /// <summary><c>production.change-order</c> of a released order, for a line whose reservation is below its new open quantity.</summary>
    Change,
}

/// <summary>
/// The request of <c>manufacturing.reserve-material</c>: one component line of the order being released, reopened or
/// changed, with the free stock at its location as the command sees it after the earlier lines (decision 9).
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="Trigger">Release, reopen or change.</param>
/// <param name="OrderNo">The production order.</param>
/// <param name="OrderItemNo">The order's output item.</param>
/// <param name="StartDate">The order's start date.</param>
/// <param name="DueDate">The order's due date, or null.</param>
/// <param name="PostingDate">The command's posting date.</param>
/// <param name="ComponentLineNo">The component line.</param>
/// <param name="ItemNo">The line's item.</param>
/// <param name="LocationCode">The line's location.</param>
/// <param name="ExpectedQuantity">The line's expected quantity.</param>
/// <param name="ConsumedQuantity">What the line has consumed.</param>
/// <param name="Open">max(0, expected − consumed).</param>
/// <param name="Held">The line's reservation now, by lot (null: any lot); empty on release and reopen.</param>
/// <param name="PlannedLots">The order's planned lots of this line, in order.</param>
/// <param name="Free">What the line could hold at the location, its own reservation counted back.</param>
/// <param name="Lots">The lots on hand at the location, ordinal by lot, each with what the line could hold of it.</param>
[ContractName("manufacturing.reserve-material-request")]
public sealed record ReserveMaterialRequest(
    CompanyId Company,
    ReserveMaterialTrigger Trigger,
    string OrderNo,
    string OrderItemNo,
    DateOnly StartDate,
    DateOnly? DueDate,
    DateOnly PostingDate,
    int ComponentLineNo,
    string ItemNo,
    string LocationCode,
    decimal ExpectedQuantity,
    decimal ConsumedQuantity,
    decimal Open,
    IReadOnlyList<LotReservation> Held,
    IReadOnlyList<ReserveMaterialPlannedLot> PlannedLots,
    decimal Free,
    IReadOnlyList<ReserveMaterialLot> Lots) : IRuleRequest;

/// <summary>A planned lot of the component line.</summary>
/// <param name="Lot">The lot.</param>
/// <param name="Quantity">The planned quantity.</param>
public sealed record ReserveMaterialPlannedLot(string Lot, decimal Quantity);

/// <summary>A lot on hand at the line's location.</summary>
/// <param name="Lot">The lot.</param>
/// <param name="OnHand">Its quantity on hand at the location, any bin.</param>
/// <param name="Free">What the line could hold of it, its own reservation of it counted back.</param>
public sealed record ReserveMaterialLot(string Lot, decimal OnHand, decimal Free);

/// <summary>The result of <c>manufacturing.reserve-material</c>: the line's new reservation by lot; a null lot is any lot.</summary>
/// <param name="Lots">The reservation by lot.</param>
[ContractName("manufacturing.reserve-material-result")]
public sealed record ReserveMaterialResult(IReadOnlyList<LotReservation> Lots);

/// <summary>Manufacturing's decision rule slots.</summary>
public static partial class ManufacturingSlots
{
    /// <summary>
    /// <c>manufacturing.reserve-material</c> (docs/specs/reservation-due-date-numbering-rules.md Model §1): what one
    /// component line reserves when its order is released, reopened or its quantity raised. A decision rule; its built-in
    /// rule is the planned lots first, then any lot, up to what is open and free.
    /// </summary>
    public static readonly ProviderSlot<ReserveMaterialRequest, ReserveMaterialResult> ReserveMaterial =
        ProviderSlot.Chained<ReserveMaterialRequest, ReserveMaterialResult>("manufacturing.reserve-material", ReservationRules.BuiltIn, ReservationRules.Check);
}

/// <summary>The built-in reservation rule and the check of a provider's answer (Model §1). Pure; never throws on an answer.</summary>
public static class ReservationRules
{
    /// <summary>Check 1.</summary>
    public const string MalformedLots = "Each lot appears once, with a quantity above 0 and at most 6 decimals.";

    /// <summary>Check 2.</summary>
    public const string LotNotOnHand = "A lot must be on hand at the line's location.";

    /// <summary>Check 3.</summary>
    public const string LotOverFree = "A lot's reservation must be within what is free of that lot.";

    /// <summary>Check 4.</summary>
    public const string OverOpenOrFree = "The reservation must be within the line's open quantity and what is free at the location.";

    /// <summary>Check 5.</summary>
    public const string ChangeLowers = "A change may not lower what the line already holds.";

    /// <summary>
    /// The built-in rule: on release and reopen, the line's planned lots first, each up to its quantity and what is free
    /// of the lot, then any lot, up to min(open, free); on a change, what the line holds plus what is open and free
    /// beyond it, of any lot.
    /// </summary>
    /// <param name="request">The request.</param>
    public static ReserveMaterialResult BuiltIn(ReserveMaterialRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Trigger == ReserveMaterialTrigger.Change)
        {
            var held = request.Held.Sum(l => l.Quantity);
            var more = Math.Min(request.Open - held, Math.Max(0m, request.Free - held));
            if (more <= 0m)
            {
                return new ReserveMaterialResult(request.Held);
            }

            return request.Held.Any(l => l.Lot is null)
                ? new ReserveMaterialResult([.. request.Held.Select(l => l.Lot is null ? l with { Quantity = l.Quantity + more } : l)])
                : new ReserveMaterialResult([.. request.Held, new LotReservation(null, more)]);
        }

        var total = Math.Min(request.Open, request.Free);
        var lots = new List<LotReservation>();
        var taken = 0m;
        var fromLot = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var planned in request.PlannedLots)
        {
            var lotFree = request.Lots.FirstOrDefault(l => string.Equals(l.Lot, planned.Lot, StringComparison.Ordinal))?.Free ?? 0m;
            var lotLeft = lotFree - fromLot.GetValueOrDefault(planned.Lot);
            var take = Math.Max(0m, Math.Min(Math.Min(planned.Quantity, lotLeft), total - taken));
            if (take > 0m)
            {
                // A lot planned twice is one entry, so the answer passes the check as any provider's must (RDN201).
                var index = lots.FindIndex(l => string.Equals(l.Lot, planned.Lot, StringComparison.Ordinal));
                if (index < 0)
                {
                    lots.Add(new LotReservation(planned.Lot, take));
                }
                else
                {
                    lots[index] = lots[index] with { Quantity = lots[index].Quantity + take };
                }

                fromLot[planned.Lot] = fromLot.GetValueOrDefault(planned.Lot) + take;
                taken += take;
            }
        }

        if (total > taken)
        {
            lots.Add(new LotReservation(null, total - taken));
        }

        return new ReserveMaterialResult(lots);
    }

    /// <summary>The check of a provider's answer: null when acceptable, else the first failing check's text.</summary>
    /// <param name="request">The request.</param>
    /// <param name="result">The provider's answer; a null result, list or entry fails check 1.</param>
    public static string? Check(ReserveMaterialRequest request, ReserveMaterialResult result)
    {
        if (request is null || result?.Lots is not { } answer || answer.Any(l => l is null))
        {
            return MalformedLots;
        }

        // 1. Each lot (null counts as one) once, above 0, at most 6 decimals.
        if (answer.GroupBy(l => l.Lot ?? "\0", StringComparer.Ordinal).Any(g => g.Count() > 1)
            || answer.Any(l => l.Quantity <= 0m || decimal.Round(l.Quantity, 6) != l.Quantity))
        {
            return MalformedLots;
        }

        // 2. A named lot is on hand at the line's location.
        var lots = (request.Lots ?? []).Where(l => l?.Lot is not null).GroupBy(l => l.Lot, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        if (answer.Any(l => l.Lot is not null && !lots.ContainsKey(l.Lot)))
        {
            return LotNotOnHand;
        }

        // 3. A named lot within what is free of it.
        if (answer.Any(l => l.Lot is not null && l.Quantity > lots[l.Lot].Free))
        {
            return LotOverFree;
        }

        // 4. The sum within min(open, free).
        if (answer.Sum(l => l.Quantity) > Math.Min(request.Open, request.Free))
        {
            return OverOpenOrFree;
        }

        // 5. A change never lowers a lot the line holds (lowering is draw-down, ADR 0041 item 10).
        if (request.Trigger == ReserveMaterialTrigger.Change)
        {
            foreach (var held in (request.Held ?? []).Where(l => l is not null).GroupBy(l => l.Lot ?? "\0", StringComparer.Ordinal))
            {
                var now = answer.Where(l => (l.Lot ?? "\0") == held.Key).Sum(l => l.Quantity);
                if (now < held.Sum(l => l.Quantity))
                {
                    return ChangeLowers;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// The marker of a reservation the rule was asked for (decision 11): the bound provider's name when the company's
    /// binding names one other than <c>built-in</c>, else null. Reads the binding record, which the rule ask reads anyway.
    /// </summary>
    internal static string? Bound(IReadContext reads)
    {
        var provider = reads.Get<RuleBindingState>(RuleBindings.RecordOf(reads.Context.Company, ManufacturingSlots.ReserveMaterial.Name))?.Provider;
        return provider is null || provider == RuleBindings.BuiltIn ? null : provider;
    }
}

/// <summary>
/// Gathers the request of <c>manufacturing.reserve-material</c> for one component line (decision 9). Reads nothing new:
/// the order is loaded and the stock stream is the one <see cref="StockReservations"/> reads anyway.
/// </summary>
internal static class ReservationFacts
{
    public static ReserveMaterialRequest Gather(
        CompanyId company,
        ReserveMaterialTrigger trigger,
        ProductionOrderState order,
        ProductionComponent component,
        DateOnly postingDate,
        StockReservations work)
    {
        var held = trigger == ReserveMaterialTrigger.Change ? work.Of(component.ItemNo, component.LocationCode, order.No, component.LineNo) : [];
        var stock = work.Stock(component.ItemNo, component.LocationCode);
        var lots = (stock?.Buckets ?? [])
            .Where(b => b.Lot is not null)
            .GroupBy(b => b.Lot!, StringComparer.Ordinal)
            .Select(g => (Lot: g.Key, OnHand: g.Sum(b => b.Quantity)))
            .Where(l => l.OnHand > 0m)
            .OrderBy(l => l.Lot, StringComparer.Ordinal)
            .Select(l => new ReserveMaterialLot(l.Lot, l.OnHand, work.Available(component.ItemNo, component.LocationCode, order.No, component.LineNo, l.Lot)))
            .ToArray();
        return new ReserveMaterialRequest(
            company,
            trigger,
            order.No,
            order.ItemNo,
            order.StartDate,
            order.DueDate,
            postingDate,
            component.LineNo,
            component.ItemNo,
            component.LocationCode,
            component.ExpectedQuantity,
            component.ConsumedQuantity,
            Reservations.Open(component),
            held,
            [.. order.PlannedLots.Where(p => p.ComponentLineNo == component.LineNo).Select(p => new ReserveMaterialPlannedLot(p.Lot, p.Quantity))],
            work.Available(component.ItemNo, component.LocationCode, order.No, component.LineNo, null),
            lots);
    }
}

/// <summary>
/// <c>manufacturing.reserve-none</c> (decision 12): release and reopen reserve nothing, so every line shows its full
/// shortage; a change keeps what the line holds. For a company whose reservations an outside allocator sets with
/// <c>production.reserve</c>. Reads nothing.
/// </summary>
internal sealed class ReserveNoneProvider : IChainedProvider<ReserveMaterialRequest, ReserveMaterialResult>
{
    /// <summary>The provider's name.</summary>
    public const string Name = "manufacturing.reserve-none";

    /// <summary>The provider's name, title and description (Labels).</summary>
    public static RuleProviderDefinition Definition { get; } = new(
        Name,
        ModuleTexts.Of("Reserve nothing automatically", "Ära reserveeri automaatselt"),
        ModuleTexts.Of(
            "Release reserves nothing; a person or an outside planner sets reservations with *Reserve material*.",
            "Väljastamisel ei reserveerita midagi; reserveeringud teeb inimene või väline planeerija käsuga *Reserveeri materjal*."));

    public ReserveMaterialResult Provide(ReserveMaterialRequest request, ReserveMaterialResult previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.Trigger == ReserveMaterialTrigger.Change ? new ReserveMaterialResult(request.Held) : new ReserveMaterialResult([]);
    }
}
