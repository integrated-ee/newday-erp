using System.Globalization;
using Spike.Model;
using Spike.Paths.OwnTables;

namespace Spike.Paths.MartenStore;

// The Marten path posts the same events as own tables (Spike.Paths.OwnTables.Handlers). These are
// the extra ones it needs because its projections are built from events only: the seed data is
// appended as the first event of each stream instead of being inserted into tables.
internal sealed record PartyRegistered(Guid PartyId, string Name, bool IsCustomer);
internal sealed record ItemRegistered(Guid ItemId, string Code, decimal UnitCost);
internal sealed record StockOpened(Guid ItemId, Guid LocationId, decimal Quantity, decimal Value);
internal sealed record OpeningBalancePosted(IReadOnlyList<JournalLine> Lines);

// Inline projections ("self-aggregating snapshots"): Marten applies each appended event to the
// stream's document in the same transaction. These are the validation projections a handler reads.
// One document per stream; its id is the stream key, its version the stream version (mt_streams).

internal sealed class StockLevel
{
    public string Id { get; set; } = "";
    public Guid ItemId { get; set; }
    public Guid LocationId { get; set; }
    public decimal Quantity { get; set; }
    public decimal Value { get; set; }

    public static StockLevel Create(StockOpened e) => new() { ItemId = e.ItemId, LocationId = e.LocationId, Quantity = e.Quantity, Value = e.Value };

    public void Apply(ShipmentPosted e)
    {
        Quantity -= e.Quantity;
        Value -= e.Value;
    }

    public void Apply(StockRevalued e) => Value = e.Value;
}

internal sealed class ItemCost
{
    public string Id { get; set; } = "";
    public Guid ItemId { get; set; }
    public string Code { get; set; } = "";
    public decimal UnitCost { get; set; }

    public static ItemCost Create(ItemRegistered e) => new() { ItemId = e.ItemId, Code = e.Code, UnitCost = e.UnitCost };

    public void Apply(ItemCostAdjusted e) => UnitCost = e.UnitCost;
}

internal sealed class PartyState
{
    public string Id { get; set; } = "";
    public Guid PartyId { get; set; }
    public string Name { get; set; } = "";
    public bool IsCustomer { get; set; }

    public static PartyState Create(PartyRegistered e) => new() { PartyId = e.PartyId, Name = e.Name, IsCustomer = e.IsCustomer };

    public void Apply(PartyRenamed e) => Name = e.Name;
}

/// <summary>One currency's rates by date. Each rate import appends one event per currency to its stream.</summary>
internal sealed class CurrencyRates
{
    public string Id { get; set; } = "";
    public string Currency { get; set; } = "";
    /// <summary>Rate by ISO date (yyyy-MM-dd).</summary>
    public Dictionary<string, decimal> Rates { get; set; } = new(StringComparer.Ordinal);

    public static CurrencyRates Create(ExchangeRatesImported e)
    {
        var doc = new CurrencyRates { Currency = e.Rates.Keys.Single() };
        doc.Apply(e);
        return doc;
    }

    public void Apply(ExchangeRatesImported e)
    {
        foreach (var (_, rate) in e.Rates) Rates[Key(e.RateDate)] = rate;
    }

    /// <summary>The latest rate on or before <paramref name="date"/>, or null.</summary>
    public decimal? RateAt(DateOnly date) =>
        Rates.Where(r => string.CompareOrdinal(r.Key, Key(date)) <= 0).OrderByDescending(r => r.Key, StringComparer.Ordinal)
            .Select(r => (decimal?)r.Value).FirstOrDefault();

    public static string Key(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
