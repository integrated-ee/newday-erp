using Npgsql;
using Spike.Model;

namespace Spike.Paths.OwnTables;

// Event payloads. Every posting event carries its journal lines, so the ledger can be rebuilt from events.
internal sealed record DocumentPosted(Guid PartyId, string? Series, long? Number, IReadOnlyList<JournalLine> Lines);
internal sealed record ShipmentPosted(Guid ItemId, Guid LocationId, decimal Quantity, decimal Value, IReadOnlyList<JournalLine> Lines);
internal sealed record ItemCostAdjusted(Guid ItemId, decimal UnitCost, IReadOnlyList<JournalLine> Lines);
internal sealed record StockRevalued(Guid ItemId, Guid LocationId, decimal Value);
internal sealed record PartyRenamed(Guid PartyId, string Name);
internal sealed record ExchangeRatesImported(DateOnly RateDate, IReadOnlyDictionary<string, decimal> Rates);

/// <summary>An event to append at <see cref="Version"/> of its stream.</summary>
internal sealed record NewEvent(string StreamId, long Version, string Type, object Data);

/// <summary>A change to a validation projection row. Versioned writes must touch exactly the row version phase 1 read.</summary>
internal abstract record ProjectionWrite
{
    public abstract NpgsqlBatchCommand ToCommand();

    /// <summary>Rows the statement must touch; anything else means the read set check missed a change.</summary>
    public virtual int ExpectedRows => 1;
}

internal sealed record SetStock(Guid ItemId, Guid LocationId, decimal Quantity, decimal Value, long Version) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command(
        "UPDATE stock SET quantity = $3, value = $4, version = $5 WHERE item_id = $1 AND location_id = $2 AND version = $5 - 1",
        ItemId, LocationId, Quantity, Value, Version);
}

internal sealed record SetItemCost(Guid ItemId, decimal UnitCost, long Version) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command(
        "UPDATE item SET unit_cost = $2, version = $3 WHERE id = $1 AND version = $3 - 1", ItemId, UnitCost, Version);
}

internal sealed record SetPartyName(Guid PartyId, string Name, long Version) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command(
        "UPDATE party SET name = $2, version = $3 WHERE id = $1 AND version = $3 - 1", PartyId, Name, Version);
}

internal sealed record UpsertRate(string Currency, DateOnly RateDate, decimal Rate) : ProjectionWrite
{
    public override NpgsqlBatchCommand ToCommand() => Sql.Command(
        "INSERT INTO exchange_rate VALUES ($1, $2, $3) ON CONFLICT (currency, rate_date) DO UPDATE SET rate = excluded.rate",
        Currency, RateDate, Rate);
}

/// <summary>
/// What a handler decided: the events to append, the projection rows to change, the journal lines
/// to post (none for no entry) and an outbox message, or a refusal with an error code.
/// </summary>
internal sealed record Decision(
    IReadOnlyList<NewEvent> Events,
    IReadOnlyList<ProjectionWrite> Writes,
    IReadOnlyList<JournalLine> Lines,
    DateOnly PostingDate,
    string? OutboxTopic = null,
    string? Refusal = null)
{
    public static Decision Refuse(string code) => new([], [], [], default, null, code);
}

/// <summary>
/// A set of command handlers the two-phase executor runs. <see cref="Handlers"/> is the default;
/// a variant (e.g. the costing split) replaces the handlers of some commands and keeps the rest.
/// </summary>
internal interface ICommandHandlers
{
    IReadOnlyList<Read> Plan(Command command, IReadOnlyList<Location> locations);
    IEnumerable<string> WriteOnlyLocks(Command command);
    string? Series(Command command);
    Decision Decide(Command command, Snapshot snapshot);
}

/// <summary>The own-tables handlers as an <see cref="ICommandHandlers"/>.</summary>
internal sealed class DefaultHandlers : ICommandHandlers
{
    public static readonly DefaultHandlers Instance = new();
    public IReadOnlyList<Read> Plan(Command command, IReadOnlyList<Location> locations) => Handlers.Plan(command, locations);
    public IEnumerable<string> WriteOnlyLocks(Command command) => Handlers.WriteOnlyLocks(command);
    public string? Series(Command command) => Handlers.Series(command);
    public Decision Decide(Command command, Snapshot snapshot) => Handlers.Decide(command, snapshot);
}

/// <summary>
/// The command handlers: <see cref="Plan"/> says which rows a command reads, <see cref="Decide"/>
/// turns those rows into a decision. Both are pure — no I/O, no clock — so phase 1 and a rerun
/// after a conflict decide the same way on the same rows. Posting rules come from <see cref="Posting"/>.
/// </summary>
internal static class Handlers
{
    public const string SalesInvoicePosted = nameof(SalesInvoicePosted);
    public const string PurchaseInvoicePosted = nameof(PurchaseInvoicePosted);
    public const string PaymentPosted = nameof(PaymentPosted);
    public const string EInvoiceTopic = "e-invoice.send";

    public static IReadOnlyList<Read> Plan(Command command, IReadOnlyList<Location> locations) => command switch
    {
        PostSalesInvoice c => RateRead(c.Currency, c.PostingDate),
        PostPurchaseInvoice c => RateRead(c.Currency, c.PostingDate),
        PostPayment c => RateRead(c.Currency, c.PostingDate),
        UpdatePartyName c => [Read.Party(c.PartyId, forWrite: true)],
        PostShipment c => [Read.Item(c.ItemId, forWrite: false), Read.Stock(c.ItemId, c.LocationId, forWrite: true)],
        RunCostAdjustment c => [Read.Item(c.ItemId, forWrite: true), .. locations.Select(l => Read.Stock(c.ItemId, l.Id, forWrite: true))],
        ImportExchangeRates => [],
        _ => throw new NotSupportedException(command.Kind),
    };

    /// <summary>Locks for what a command writes without reading it: its number series, or the rates it imports.</summary>
    public static IEnumerable<string> WriteOnlyLocks(Command command) => command switch
    {
        _ when Series(command) is { } series => [Streams.Series(series)],
        ImportExchangeRates c => c.Rates.Keys.Select(Streams.Rate),
        _ => [],
    };

    /// <summary>The number series the command's document is numbered in, or null.</summary>
    public static string? Series(Command command) => command switch
    {
        PostSalesInvoice c => c.Series,
        PostPurchaseInvoice c => c.Series,
        _ => null,
    };

    public static Decision Decide(Command command, Snapshot s) => command switch
    {
        PostSalesInvoice c => Document(SalesInvoicePosted, c.CommandId, c.CustomerId, c.Series, c.PostingDate,
            Posting.SalesInvoice(c, s.Rate(c.Currency)), EInvoiceTopic),
        PostPurchaseInvoice c => Document(PurchaseInvoicePosted, c.CommandId, c.VendorId, c.Series, c.PostingDate,
            Posting.PurchaseInvoice(c, s.Rate(c.Currency))),
        PostPayment c => Document(PaymentPosted, c.CommandId, c.PartyId, null, c.PostingDate, Posting.Payment(c, s.Rate(c.Currency))),
        UpdatePartyName c => Rename(c, s),
        PostShipment c => Ship(c, s),
        RunCostAdjustment c => AdjustCost(c, s),
        ImportExchangeRates c => new(
            [new(Streams.Document("rates", c.CommandId), 1, nameof(ExchangeRatesImported), new ExchangeRatesImported(c.RateDate, c.Rates))],
            c.Rates.Select(r => (ProjectionWrite)new UpsertRate(r.Key, c.RateDate, r.Value)).ToList(), [], c.RateDate),
        _ => throw new NotSupportedException(command.Kind),
    };

    private static Read[] RateRead(string currency, DateOnly date) => currency == "EUR" ? [] : [Read.Rate(currency, date)];

    /// <summary>A new document stream. The number is drawn in phase 2 and filled in then.</summary>
    private static Decision Document(string type, Guid commandId, Guid partyId, string? series, DateOnly postingDate,
        IReadOnlyList<JournalLine> lines, string? outboxTopic = null) =>
        new([new(Streams.Document(type, commandId), 1, type, new DocumentPosted(partyId, series, null, lines))], [], lines, postingDate, outboxTopic);

    private static Decision Rename(UpdatePartyName c, Snapshot s)
    {
        if (s.Party(c.PartyId) is not { } party) return Decision.Refuse("party.not-found");
        var version = party.Version + 1;
        return new([new(Streams.Party(c.PartyId), version, nameof(PartyRenamed), new PartyRenamed(c.PartyId, c.NewName))],
            [new SetPartyName(c.PartyId, c.NewName, version)], [], default);
    }

    private static Decision Ship(PostShipment c, Snapshot s)
    {
        var (unitCost, _) = s.Item(c.ItemId);
        var stock = s.Stock(c.ItemId, c.LocationId);
        if (stock.Quantity < c.Quantity) return Decision.Refuse("stock.insufficient");
        var lines = Posting.Shipment(c, unitCost);
        var value = lines[0].Amount;
        var version = stock.Version + 1;
        return new(
            [new(Streams.Stock(c.ItemId, c.LocationId), version, nameof(ShipmentPosted), new ShipmentPosted(c.ItemId, c.LocationId, c.Quantity, value, lines))],
            [new SetStock(c.ItemId, c.LocationId, stock.Quantity - c.Quantity, stock.Value - value, version)],
            lines, c.PostingDate);
    }

    private static Decision AdjustCost(RunCostAdjustment c, Snapshot s)
    {
        var item = s.Item(c.ItemId);
        var stock = s.StockOf(c.ItemId);
        var (newValues, lines) = Posting.CostAdjustment(stock.Select(r => (r.Quantity, r.Value)).ToList(), c.NewUnitCost);
        var events = new List<NewEvent>
        {
            new(Streams.Item(c.ItemId), item.Version + 1, nameof(ItemCostAdjusted), new ItemCostAdjusted(c.ItemId, c.NewUnitCost, lines)),
        };
        var writes = new List<ProjectionWrite> { new SetItemCost(c.ItemId, c.NewUnitCost, item.Version + 1) };
        for (var i = 0; i < stock.Count; i++)
        {
            if (newValues[i] == stock[i].Value) continue;
            var version = stock[i].Version + 1;
            events.Add(new(Streams.Stock(c.ItemId, stock[i].Location), version, nameof(StockRevalued), new StockRevalued(c.ItemId, stock[i].Location, newValues[i])));
            writes.Add(new SetStock(c.ItemId, stock[i].Location, stock[i].Quantity, newValues[i], version));
        }
        return new(events, writes, lines, c.PostingDate);
    }
}
