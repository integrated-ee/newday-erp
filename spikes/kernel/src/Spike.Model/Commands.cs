namespace Spike.Model;

/// <summary>Two of the four global dimensions, enough for the spike workloads.</summary>
public sealed record Dimensions(string? Department, string? Project)
{
    public static readonly Dimensions None = new(null, null);
}

public sealed record InvoiceLine(string Account, decimal Quantity, decimal UnitPrice, decimal VatRate, Dimensions Dimensions);

/// <summary>Base of every spike command. <see cref="CommandId"/> is the idempotency key.</summary>
public abstract record Command(Guid CommandId)
{
    public abstract string Kind { get; }
}

public sealed record PostSalesInvoice(
    Guid CommandId, Guid CustomerId, string Series, DateOnly PostingDate, string Currency,
    IReadOnlyList<InvoiceLine> Lines) : Command(CommandId)
{
    public override string Kind => "sales.post-invoice";
}

public sealed record PostPurchaseInvoice(
    Guid CommandId, Guid VendorId, string Series, DateOnly PostingDate, string Currency,
    IReadOnlyList<InvoiceLine> Lines) : Command(CommandId)
{
    public override string Kind => "purchase.post-invoice";
}

public sealed record PostPayment(
    Guid CommandId, Guid PartyId, bool Incoming, DateOnly PostingDate, string Currency, decimal Amount) : Command(CommandId)
{
    public override string Kind => "payment.post";
}

public sealed record UpdatePartyName(Guid CommandId, Guid PartyId, string NewName) : Command(CommandId)
{
    public override string Kind => "party.update";
}

public sealed record PostShipment(
    Guid CommandId, Guid ItemId, Guid LocationId, decimal Quantity, DateOnly PostingDate) : Command(CommandId)
{
    public override string Kind => "inventory.post-shipment";
}

/// <summary>
/// Background costing work that touches the same item/location rows as shipments: sets the item's
/// unit cost (e.g. the outcome of a FIFO or landed-cost run) and revalues its stock on hand at it.
/// The posting date is carried in the command, never taken from the clock.
/// </summary>
public sealed record RunCostAdjustment(Guid CommandId, Guid ItemId, decimal NewUnitCost, DateOnly PostingDate) : Command(CommandId)
{
    public override string Kind => "costing.adjust";
}

public sealed record ImportExchangeRates(
    Guid CommandId, DateOnly RateDate, IReadOnlyDictionary<string, decimal> Rates) : Command(CommandId)
{
    public override string Kind => "currency.import-rates";
}

/// <summary>
/// Goods received into stock at their purchase cost. Creates a cost layer: at once under
/// FIFO-at-posting, or when the costing worker gets to it under the costing split.
/// </summary>
public sealed record PostReceipt(
    Guid CommandId, Guid ItemId, Guid LocationId, decimal Quantity, decimal UnitCost, DateOnly PostingDate) : Command(CommandId)
{
    public override string Kind => "inventory.post-receipt";
}

/// <summary>Closes the accounting period that starts on <paramref name="PeriodStart"/>. Refused while any cost is pending.</summary>
public sealed record ClosePeriod(Guid CommandId, DateOnly PeriodStart) : Command(CommandId)
{
    public override string Kind => "period.close";
}

/// <summary>
/// One movement of an item at a location, as the costing engine sees it: the stock stream version
/// that recorded it, inbound or outbound, the quantity, and its value — the purchase value of a
/// receipt, or the provisional value a shipment posted at.
/// </summary>
public sealed record StockMovement(long Version, bool Inbound, decimal Quantity, decimal Value, DateOnly PostingDate);

/// <summary>
/// Issued by the costing worker, never by a user: assigns actual cost to the movements of one item
/// and location with stock stream versions <see cref="FromVersion"/> + 1 onwards, in order, and
/// appends the adjustment. Refused unless the movements continue exactly where costing stands,
/// so running it twice, or with other batch boundaries, changes nothing.
/// </summary>
public sealed record ApplyCost(Guid CommandId, Guid ItemId, Guid LocationId, long FromVersion, IReadOnlyList<StockMovement> Movements) : Command(CommandId)
{
    public override string Kind => "worker.cost-apply";
    public long ToVersion => FromVersion + Movements.Count;
}
