using NewDay.Kernel;

namespace NewDay.Modules.Sales;

/// <summary>A line of a sales invoice that names a shipment, as <see cref="SalesSlots.ShipmentMatch"/> is asked about it.</summary>
/// <param name="Index">The line's index in the command, from 0 (its errors name <c>lines[Index]</c>).</param>
/// <param name="ShipmentNo">The shipment named.</param>
/// <param name="ShipmentLineNo">The shipment line named; 0 when the line names none.</param>
/// <param name="Quantity">The quantity invoiced.</param>
/// <param name="ProductGroup">The line's product posting group (it must be the shipped item's, so revenue and cost agree).</param>
public sealed record ShipmentMatchLine(int Index, string ShipmentNo, int ShipmentLineNo, decimal Quantity, string ProductGroup);

/// <summary>A question to <see cref="SalesSlots.ShipmentMatch"/>: the lines of one invoice that name shipments, in line order.</summary>
/// <param name="CustomerId">The invoice's customer.</param>
/// <param name="Currency">The invoice's currency code.</param>
/// <param name="Lines">The matched lines; lines of one invoice add up.</param>
public sealed record ShipmentMatchRequest(Guid CustomerId, string Currency, IReadOnlyList<ShipmentMatchLine> Lines);

/// <summary>A matched line's answer (docs/specs/orders.md, "Invoicing from shipments").</summary>
/// <param name="Index">The line's index in the command.</param>
/// <param name="ShipmentDate">The shipment's posting date: the line's supply date when it gives none.</param>
public sealed record ShipmentMatch(int Index, DateOnly ShipmentDate);

/// <summary>The answer of <see cref="SalesSlots.ShipmentMatch"/>: one match per line, or the errors (each on its line's field).</summary>
/// <param name="Matches">The matches, in request order; empty when there are errors.</param>
/// <param name="Errors">The refusals.</param>
public sealed record ShipmentMatchAnswer(IReadOnlyList<ShipmentMatch> Matches, IReadOnlyList<TypedError> Errors);

/// <summary>The provider slots the sales module declares.</summary>
public static class SalesSlots
{
    /// <summary>
    /// Matches sales invoice lines to shipment lines (docs/specs/orders.md S2): the orders module provides it, checks each
    /// line (shipment, customer, currency, product group, quantity not yet invoiced) and gives the shipment's date. Sales
    /// owns the slot and never depends on orders. Declared chained from null so that "no provider" is an answer: without
    /// one a line with a shipment reference is refused <c>sales.shipment-matching-unavailable</c>. A later provider keeps
    /// every error: each refuses its line (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<ShipmentMatchRequest, ShipmentMatchAnswer?> ShipmentMatch =
        ProviderSlot.Chained<ShipmentMatchRequest, ShipmentMatchAnswer?>("sales.shipment-match", _ => null, keeps: answer => KeptAnswer.OfErrors(answer!.Errors));
}
