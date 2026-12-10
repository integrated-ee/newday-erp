namespace Spike.Model;

public sealed record Party(Guid Id, string Name, bool IsCustomer);
public sealed record Item(Guid Id, string Code, decimal UnitCost);
public sealed record Location(Guid Id, string Code);

/// <summary>Deterministic master data for one spike tenant.</summary>
public sealed record SeedData(
    IReadOnlyList<Party> Customers,
    IReadOnlyList<Party> Vendors,
    IReadOnlyList<Item> Items,
    IReadOnlyList<Location> Locations,
    IReadOnlyDictionary<string, decimal> Rates,
    decimal OpeningQuantityPerItemLocation,
    DateOnly PostingDate)
{
    /// <summary>
    /// Opening quantity of each hot item at each location. Lower than the rest so the hot-items
    /// workload runs some items out of stock and exercises the refusal path.
    /// </summary>
    public decimal HotItemOpeningQuantity { get; init; } = OpeningQuantityPerItemLocation;

    public decimal OpeningQuantity(Guid itemId) =>
        HotItems.Any(i => i.Id == itemId) ? HotItemOpeningQuantity : OpeningQuantityPerItemLocation;

    public static readonly string[] Currencies = ["EUR", "USD", "SEK"];
    public const string SalesSeries = "SI";
    public const string PurchaseSeries = "PI";

    /// <summary>The 3 items every hot-item writer ships, at the first location.</summary>
    public IReadOnlyList<Item> HotItems => Items.Take(3).ToList();

    public static SeedData Create(int seed = 42, int customers = 500, int vendors = 200, int items = 100, int locations = 3)
    {
        var rnd = new Random(seed);
        Guid NewGuid()
        {
            Span<byte> b = stackalloc byte[16];
            rnd.NextBytes(b);
            return new Guid(b);
        }
        return new SeedData(
            Enumerable.Range(1, customers).Select(i => new Party(NewGuid(), $"Customer {i}", true)).ToList(),
            Enumerable.Range(1, vendors).Select(i => new Party(NewGuid(), $"Vendor {i}", false)).ToList(),
            Enumerable.Range(1, items).Select(i => new Item(NewGuid(), $"ITEM-{i:D4}", Math.Round(5m + (decimal)rnd.NextDouble() * 95m, 6))).ToList(),
            Enumerable.Range(1, locations).Select(i => new Location(NewGuid(), $"LOC-{i}")).ToList(),
            new Dictionary<string, decimal> { ["EUR"] = 1m, ["USD"] = 0.92m, ["SEK"] = 0.087m },
            OpeningQuantityPerItemLocation: 1_000_000m,
            PostingDate: new DateOnly(2026, 10, 31));
    }
}
