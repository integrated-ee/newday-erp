using Spike.Model;

namespace Spike.Harness;

/// <summary>Per-writer state handed to a command generator.</summary>
public sealed class WriterContext(Random random, int writer, SeedData seed)
{
    public Random Random { get; } = random;
    public int Writer { get; } = writer;
    public SeedData Seed { get; } = seed;
    public long Sequence { get; set; }

    public Guid NewId()
    {
        Span<byte> b = stackalloc byte[16];
        Random.NextBytes(b);
        return new Guid(b);
    }

    public T Pick<T>(IReadOnlyList<T> list) => list[Random.Next(list.Count)];
}

/// <summary>
/// A group of identical writers. A paced writer issues command i at start + offset + i / rate,
/// where writer w of W is offset by w / (W × rate) so the stream arrives evenly instead of in
/// bursts. A paced stream with a duration sends exactly rate × duration commands per writer,
/// however long that takes, so a system that falls behind runs longer instead of hiding the
/// backlog. Unpaced writers send their fixed count back to back. Streams with neither a
/// duration nor a count are background work that runs until the primary streams are done.
/// </summary>
public sealed record StreamSpec(
    string Name,
    int Writers,
    double? RatePerWriter,
    TimeSpan? Duration,
    int? CommandsPerWriter,
    bool Primary,
    Func<WriterContext, Command> Next)
{
    /// <summary>A check fails if fewer than this fraction of the planned (for background streams: issued) commands commit.</summary>
    public double MinCommittedFraction { get; init; } = 0.99;

    public long? PlannedPerWriter => CommandsPerWriter is { } n ? n
        : RatePerWriter is { } r && Duration is { } d ? (long)Math.Round(r * d.TotalSeconds) : null;

    public long? Planned => PlannedPerWriter * Writers;

    /// <summary>Start offset of writer <paramref name="writer"/> so paced writers are evenly staggered.</summary>
    public TimeSpan Offset(int writer) => RatePerWriter is { } r ? TimeSpan.FromSeconds(writer / (Writers * r)) : TimeSpan.Zero;
}

public sealed record WorkloadSpec(
    string Name,
    string Description,
    IReadOnlyList<StreamSpec> Streams,
    double FaultRate = 0,
    bool ResubmitFailures = false)
{
    /// <summary>Probability that a commit's reply is lost after the commit succeeded.</summary>
    public double ReplyLostRate { get; init; }

    /// <summary>Error codes (or prefixes ending in ':') this workload may produce; anything else fails a check.</summary>
    public IReadOnlyList<string> ExpectedErrors { get; init; } = [];

    /// <summary>Overrides <see cref="SeedData.HotItemOpeningQuantity"/>.</summary>
    public decimal? HotItemOpeningQuantity { get; init; }

    /// <summary>Fault workloads route path connections through a <see cref="NetworkFaultProxy"/>.</summary>
    public bool UsesNetworkFaults => FaultRate > 0 || ReplyLostRate > 0;
}

public static class Workloads
{
    public static readonly string[] Names = ["steady", "hot", "burst", "faults", "smoke", "costing", "costing-burst", "costing-backlog"];

    /// <summary>What <c>all</c> runs: the plan's four workloads. The costing workloads need a path that posts receipts.</summary>
    public static readonly string[] Standard = ["steady", "hot", "burst", "faults"];

    public static WorkloadSpec Get(string name, TimeSpan? duration = null) => name switch
    {
        "steady" => new("steady", "50 commands/s mixed: 60% sales, 25% purchase, 10% payments, 5% master data",
            [new("mix", 10, 5, duration ?? TimeSpan.FromMinutes(10), null, true, Mixed)]),
        "hot" => Hot(duration ?? TimeSpan.FromMinutes(5)),
        "burst" => new("burst", "2,000 sales invoices in one series from 10 writers, while shipments and cost adjustment contend for the same 3 items and a rate import runs",
            [
                new("invoices", 10, null, null, 200, true, SalesInvoice),
                new("shipments", 4, 10, null, null, false, BurstShipment),
                new("cost-adjustment", 1, 10, null, null, false, CostAdjustment),
                new("rate-import", 1, 0.5, null, null, false, RateImport),
            ]),
        "faults" => new("faults", "Steady mix at 50/s; 5% of invoice transactions fail after the number is drawn, 1% of commits lose their reply; the client resubmits with the same command id",
            [new("mix", 10, 5, duration ?? TimeSpan.FromMinutes(2), null, true, Mixed) { MinCommittedFraction = 0.95 }],
            FaultRate: 0.05, ResubmitFailures: true)
        {
            ReplyLostRate = 0.01,
            ExpectedErrors = [CommandOutcome.InjectedPrefix],
        },
        "smoke" => new("smoke", "Short mixed run for tests: 10 commands/s",
            [new("mix", 2, 5, duration ?? TimeSpan.FromSeconds(5), null, true, Mixed)]),
        "costing" => Costing(duration ?? TimeSpan.FromMinutes(5)),
        "costing-burst" => new("costing-burst", "10,000 shipments of the 3 hot items at one location from 10 unpaced writers, while receipts at changing costs arrive at 40/s",
            [
                new("shipments", 10, null, null, 1_000, true, HotShipment) { MinCommittedFraction = 0.9 },
                new("receipts", 2, 20, null, null, false, HotReceipt),
            ])
        {
            ExpectedErrors = ["stock.insufficient"],
            // Demand per item ≈ 10,000 shipments × 3 units / 3 items = 10,000 units. The opening stock
            // covers 80% of it, so shipments go on into the receipts' layers; receipts (~600 units/s per
            // item) cover the rest if the burst lasts at least ~3.5 s (it took ~8 s locally). Faster runs
            // may refuse some shipments.
            HotItemOpeningQuantity = 8_000m,
        },
        "costing-backlog" => new("costing-backlog", "50,000 shipments of one item at one location from 10 unpaced writers, receipts at changing costs at 40/s; for a worker that starts only when the load stops",
            [
                new("shipments", 10, null, null, 5_000, true, BacklogShipment) { MinCommittedFraction = 0.9 },
                new("receipts", 2, 20, null, null, false, BacklogReceipt),
            ])
        {
            ExpectedErrors = ["stock.insufficient"],
            // Demand ≈ 50,000 × 3 = 150,000 units; the opening stock covers 60% of it and receipts
            // (~1,800 units/s) the rest if the run lasts at least ~35 s (it took ~90 s locally), so a
            // large share of shipments consume receipt layers. Faster runs may refuse some shipments.
            HotItemOpeningQuantity = 90_000m,
        },
        _ => throw new ArgumentException($"Unknown workload '{name}'. Known: {string.Join(", ", Names)}", nameof(name)),
    };

    /// <summary>
    /// 20 writers × 5/s ship 1–5 units of 3 items at one location. Each item starts with about 75%
    /// of the expected demand, so items run out late in the run and shipments must be refused.
    /// </summary>
    private static WorkloadSpec Hot(TimeSpan duration) =>
        new("hot", "20 writers shipping the same 3 items at one location, 5 commands/s each; stock covers ~75% of demand",
            [new("hot-shipments", 20, 5, duration, null, true, HotShipment) { MinCommittedFraction = 0.6 }])
        {
            ExpectedErrors = ["stock.insufficient"],
            // Demand per item ≈ 20 writers × 5/s × 3 units (mean of 1–5) / 3 items = 100 units/s.
            HotItemOpeningQuantity = Math.Round(75m * (decimal)duration.TotalSeconds),
        };

    /// <summary>
    /// The hot-items shipments (20 writers × 5/s on 3 items at one location) interleaved with
    /// receipts of the same items at changing purchase costs (3 writers × 2/s, 10–80 units at ±20%
    /// of the seed cost), so FIFO has many layers to consume. Receipts bring about 90 units/s per
    /// item against a demand of about 100, and the opening stock covers the rest on average, so items
    /// run out now and then and shipments are refused.
    /// </summary>
    private static WorkloadSpec Costing(TimeSpan duration) =>
        new("costing", "Hot-item shipments (20 writers × 5/s, 3 items, one location) interleaved with receipts at changing costs (3 writers × 2/s)",
            [
                new("hot-shipments", 20, 5, duration, null, true, HotShipment) { MinCommittedFraction = 0.6 },
                new("receipts", 3, 2, duration, null, true, HotReceipt),
            ])
        {
            ExpectedErrors = ["stock.insufficient"],
            HotItemOpeningQuantity = Math.Round(10m * (decimal)duration.TotalSeconds),
        };

    /// <summary>Receives 10–80 units of one of the 3 hot items at the first location, at ±20% of its seed cost.</summary>
    public static Command HotReceipt(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var item = c.Pick(c.Seed.HotItems);
        var cost = Math.Round(item.UnitCost * (0.8m + (decimal)c.Random.NextDouble() * 0.4m), 4);
        return new PostReceipt(c.NewId(), item.Id, c.Seed.Locations[0].Id, 10 + c.Random.Next(71), cost, c.Seed.PostingDate);
    }

    /// <summary>Ships 1–5 units of the first hot item at the first location.</summary>
    public static Command BacklogShipment(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new PostShipment(c.NewId(), c.Seed.HotItems[0].Id, c.Seed.Locations[0].Id, 1 + c.Random.Next(5), c.Seed.PostingDate);
    }

    /// <summary>Receives 10–80 units of the first hot item at the first location, at ±20% of its seed cost.</summary>
    public static Command BacklogReceipt(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var item = c.Seed.HotItems[0];
        var cost = Math.Round(item.UnitCost * (0.8m + (decimal)c.Random.NextDouble() * 0.4m), 4);
        return new PostReceipt(c.NewId(), item.Id, c.Seed.Locations[0].Id, 10 + c.Random.Next(71), cost, c.Seed.PostingDate);
    }

    public static Command Mixed(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var r = c.Random.NextDouble();
        return r switch
        {
            < 0.60 => SalesInvoice(c),
            < 0.85 => PurchaseInvoice(c),
            < 0.95 => Payment(c),
            _ => new UpdatePartyName(c.NewId(), c.Pick(c.Seed.Customers).Id, $"Customer renamed {c.Sequence}"),
        };
    }

    public static Command SalesInvoice(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new PostSalesInvoice(c.NewId(), c.Pick(c.Seed.Customers).Id, SeedData.SalesSeries, c.Seed.PostingDate,
            Currency(c), Lines(c, Accounts.Revenue));
    }

    public static Command PurchaseInvoice(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new PostPurchaseInvoice(c.NewId(), c.Pick(c.Seed.Vendors).Id, SeedData.PurchaseSeries, c.Seed.PostingDate,
            Currency(c), Lines(c, Accounts.Expenses));
    }

    public static Command Payment(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var incoming = c.Random.NextDouble() < 0.6;
        var party = incoming ? c.Pick(c.Seed.Customers) : c.Pick(c.Seed.Vendors);
        return new PostPayment(c.NewId(), party.Id, incoming, c.Seed.PostingDate, "EUR", Math.Round(10m + (decimal)c.Random.NextDouble() * 5000m, 2));
    }

    public static Command HotShipment(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new PostShipment(c.NewId(), c.Pick(c.Seed.HotItems).Id, c.Seed.Locations[0].Id, 1 + c.Random.Next(5), c.Seed.PostingDate);
    }

    /// <summary>Shipments of the 3 hot items at any location, contending with cost adjustment in the burst.</summary>
    public static Command BurstShipment(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        return new PostShipment(c.NewId(), c.Pick(c.Seed.HotItems).Id, c.Pick(c.Seed.Locations).Id, 1 + c.Random.Next(5), c.Seed.PostingDate);
    }

    /// <summary>Revalues one of the 3 hot items at a unit cost within ±10% of its seed cost.</summary>
    public static Command CostAdjustment(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var item = c.Seed.HotItems[(int)(c.Sequence % c.Seed.HotItems.Count)];
        var newCost = Math.Round(item.UnitCost * (0.9m + (decimal)c.Random.NextDouble() * 0.2m), 6);
        return new RunCostAdjustment(c.NewId(), item.Id, newCost, c.Seed.PostingDate);
    }

    public static Command RateImport(WriterContext c)
    {
        ArgumentNullException.ThrowIfNull(c);
        var drift = 1m + ((decimal)c.Random.NextDouble() - 0.5m) / 100m;
        return new ImportExchangeRates(c.NewId(), c.Seed.PostingDate, new Dictionary<string, decimal>
        {
            ["USD"] = Math.Round(c.Seed.Rates["USD"] * drift, 6),
            ["SEK"] = Math.Round(c.Seed.Rates["SEK"] * drift, 6),
        });
    }

    private static string Currency(WriterContext c) => c.Random.NextDouble() switch
    {
        < 0.80 => "EUR",
        < 0.95 => "USD",
        _ => "SEK",
    };

    private static List<InvoiceLine> Lines(WriterContext c, string account)
    {
        string[] departments = ["SALES", "ADMIN", "PROD"];
        return Enumerable.Range(0, 3).Select(_ => new InvoiceLine(
            account,
            1 + c.Random.Next(10),
            Math.Round(1m + (decimal)c.Random.NextDouble() * 500m, 2),
            0.24m,
            new Dimensions(departments[c.Random.Next(departments.Length)], $"P{c.Random.Next(50):D3}"))).ToList();
    }
}
