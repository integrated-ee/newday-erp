using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The options and golden data of <c>trading-company@1</c> (docs/specs/demo-data.md section 4, increment D2, #583).
/// "The small trading run" (9) is <c>--scenario trading-company@1 --scale small --months 3 --seed 583 --today 2026-12-04
/// --company-name "Testimise Kaubandus OÜ"</c> on <c>memory</c>, so Start is Tue 1 Sep 2026. Everything here is written
/// out from the spec, never taken from the generator.
/// </summary>
internal static class Trading
{
    public const string Scenario = "trading-company@1";
    public const string Module = "trading@1";
    public const string CompanyName = "Testimise Kaubandus OÜ";

    /// <summary>The scenario's default company name (4, 8).</summary>
    public const string DefaultCompanyName = "Tähesaju Kontorikaup OÜ";

    public const long Seed = 583;

    /// <summary>The stock stage's one lane (2.5, decision 36).</summary>
    public const string StockLane = "stock";

    /// <summary>The costing worker's system actor (1.4, 2.5).</summary>
    public const string CostingActor = "inventory.costing";

    public static readonly DateOnly Today = new(2026, 12, 4);
    public static readonly DateOnly Start = new(2026, 9, 1);

    /// <summary>The modules of <c>trading-company@1</c> (4, 4.2): no crm, projects or contracts (decision 30).</summary>
    public static readonly string[] Modules = ["company@1", "parties@1", "people@2", "trading@1", "bank@1", "payroll@1", "month-end@1"];

    /// <summary>
    /// <c>DemoStage.Stock</c>, stage 2b (2.5). The member is proposed (SIGNATURES.md, D2) and not declared yet; it is looked
    /// up by name so the tests compile and fail at run time until the engine has it.
    /// </summary>
    public static DemoStage StockStage => Enum.Parse<DemoStage>("Stock");

    public static DemoOptions SmallRun(int parallel = 4, DateOnly? today = null, long seed = Seed, string companyName = CompanyName) => new()
    {
        Target = DemoTargetKind.Memory,
        Scenario = Scenario,
        Scale = DemoScale.Small,
        Months = 3,
        Seed = seed,
        Today = today ?? Today,
        CompanyName = companyName,
        Parallel = parallel,
    };

    /// <summary>"The standard trading run": the scenario's default options with Today 4 Dec 2026 (Start 1 Dec 2024).</summary>
    public static DemoOptions StandardRun(DemoTargetKind target, string? connectionString = null) => new()
    {
        Target = target,
        Scenario = Scenario,
        CompanyName = DefaultCompanyName,
        Today = Today,
        ConnectionString = connectionString,
    };

    // ---- 1.4: the stock rows of the actor table ------------------------------------------------------------------

    /// <summary>The owner's D2 rows (1.4): setup and warehouse.</summary>
    public static readonly IReadOnlySet<string> OwnerCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "item.create", "location.create", "stock.post-receipt", "stock.post-transfer", "stock.move-bins", "stock.post-count", "stock.post-issue",
    };

    /// <summary>The accountant's D2 rows (1.4): returns and their credits.</summary>
    public static readonly IReadOnlySet<string> AccountantCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "purchase.post-return-shipment", "purchase.post-standalone-credit-memo", "sales.post-return-receipt", "sales.post-credit-memo",
    };

    /// <summary>The demo agent's seven order commands (1.4, decision 23, pending Villem's approval).</summary>
    public static readonly IReadOnlySet<string> AgentOrderCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "purchase.create-order", "purchase.issue-order", "purchase.post-receipt", "sales.create-order", "sales.release-order",
        "sales.post-shipment", "sales.post-invoice",
    };

    /// <summary>The commands no demo actor sends: the costing workers' (1.4 System row, decision 24).</summary>
    public static readonly IReadOnlySet<string> SystemCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "cost.adjust", "production.adjust-cost", "production.settle-variances",
    };

    /// <summary>
    /// Commands that only the stock stage sends (2.5, decision 36): they move stock or write an order, receipt, shipment,
    /// return or stock document. Matched invoices and credit memos are told apart by their lines (<see cref="IsMatched"/>).
    /// </summary>
    public static readonly IReadOnlySet<string> StockOnlyCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "stock.post-receipt", "stock.post-transfer", "stock.move-bins", "stock.post-count", "stock.post-issue",
        "purchase.create-order", "purchase.issue-order", "purchase.post-receipt", "purchase.post-return-shipment",
        "sales.create-order", "sales.release-order", "sales.post-shipment", "sales.post-return-receipt",
    };

    /// <summary>True when an invoice or credit memo names a receipt, shipment or return line (2.5: it belongs to stage 2b).</summary>
    public static bool IsMatched(JsonElement command) =>
        command.Arr("lines").Any(l => l.Has("receiptNo") || l.Has("shipmentNo") || l.Has("returnShipmentNo") || l.Has("returnReceiptNo"));

    // ---- 4.7: items ----------------------------------------------------------------------------------------------

    /// <summary>One row of the item table of 4.7.</summary>
    public sealed record ItemGroup(string Prefix, int Standard, int Small, string Unit, decimal MinCost, decimal MaxCost, string Method, string Tracking, int Pack, int MinQuantity, int MaxQuantity);

    public static readonly ItemGroup[] Groups =
    [
        // Line quantity bands as halved by erratum DTE39.
        new("CBL", 40, 8, "PCS", 1.20m, 9.00m, "average", "none", 10, 10, 20),
        new("PER", 35, 7, "PCS", 6.00m, 45.00m, "average", "none", 5, 2, 8),
        new("STO", 20, 4, "PCS", 8.00m, 95.00m, "fifo", "none", 5, 2, 8),
        new("OFF", 30, 6, "BOX", 2.50m, 40.00m, "average", "lot", 10, 10, 20),
        new("CON", 10, 2, "PCS", 4.00m, 80.00m, "fifo", "lot", 10, 5, 15),
        new("DSP", 15, 3, "PCS", 70.00m, 320.00m, "average", "serial", 1, 1, 3),
    ];

    public static ItemGroup GroupOf(string itemNo) => Groups.Single(g => itemNo.StartsWith(g.Prefix + "-", StringComparison.Ordinal));

    /// <summary>The item numbers of a scale: <c>{prefix}-{nnn}</c> from 001.</summary>
    public static IReadOnlyList<string> ItemNumbers(bool small) =>
        Groups.SelectMany(g => Enumerable.Range(1, small ? g.Small : g.Standard).Select(i => $"{g.Prefix}-{i:D3}")).ToArray();

    /// <summary>The <c>SHOP</c> items (4.7): every 4th item of <c>CBL</c>, <c>PER</c> and <c>OFF</c> by number (004, 008, …).</summary>
    public static IReadOnlyList<string> ShopItems(bool small) =>
        Groups.Where(g => g.Prefix is "CBL" or "PER" or "OFF")
            .SelectMany(g => Enumerable.Range(1, small ? g.Small : g.Standard).Where(i => i % 4 == 0).Select(i => $"{g.Prefix}-{i:D3}"))
            .ToArray();

    /// <summary>The bins of <c>MAIN</c> (4.3): <c>A-01</c> … <c>A-24</c>, <c>B-01</c> … <c>B-06</c> and <c>RET</c>.</summary>
    public static IReadOnlyList<string> MainBins =>
        [.. Enumerable.Range(1, 24).Select(i => $"A-{i:D2}"), .. Enumerable.Range(1, 6).Select(i => $"B-{i:D2}"), "RET"];

    /// <summary>
    /// The items of a group that start without opening stock (4.3, erratum DTE5): the floor(10 % × group size) with the
    /// highest numbers. None in the small scale; standard CBL 4, PER 3, STO 2, OFF 3, CON 1, DSP 1.
    /// </summary>
    public static IReadOnlyList<string> WithoutOpeningStock(bool small) =>
        Groups.SelectMany(g =>
        {
            var size = small ? g.Small : g.Standard;
            var none = size / 10;
            return Enumerable.Range(size - none + 1, none).Select(i => $"{g.Prefix}-{i:D3}");
        }).ToArray();

    /// <summary>The lot-tracked items (4.7, erratum DTE7): every CON item and the lowest-numbered 5 OFF items (small 1).</summary>
    public static IReadOnlyList<string> LotItems(bool small) =>
        [.. Enumerable.Range(1, small ? 2 : 10).Select(i => $"CON-{i:D3}"), .. Enumerable.Range(1, small ? 1 : 5).Select(i => $"OFF-{i:D3}")];

    /// <summary>The serial-tracked items (4.7, erratum DTE7): the lowest-numbered 8 DSP items (small 2).</summary>
    public static IReadOnlyList<string> SerialItems(bool small) => Enumerable.Range(1, small ? 2 : 8).Select(i => $"DSP-{i:D3}").ToArray();

    /// <summary>
    /// The initial home bins at <c>MAIN</c> (4.6, erratum DTE6): items in item number order (ordinal); a unit cost at Start
    /// of EUR 50 or more takes a <c>B</c> bin, else an <c>A</c> bin; the k-th item of a kind (0-based) takes bin
    /// (k mod number of bins of that kind) + 1, so bins are shared.
    /// </summary>
    public static IReadOnlyDictionary<string, string> HomeBins(IReadOnlyDictionary<string, decimal> costAtStart)
    {
        var homes = new Dictionary<string, string>(StringComparer.Ordinal);
        var a = 0;
        var b = 0;
        foreach (var (item, cost) in costAtStart.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            homes[item] = cost >= 50m ? $"B-{(b++ % 6) + 1:D2}" : $"A-{(a++ % 24) + 1:D2}";
        }

        return homes;
    }

    /// <summary>T10 (erratum DTE6): the next <c>A</c> bin in bin order, wrapping from <c>A-24</c> to <c>A-01</c>.</summary>
    public static string NextABin(string bin) =>
        $"A-{(int.Parse(bin[2..], CultureInfo.InvariantCulture) % 24) + 1:D2}";

    /// <summary>
    /// T11 (erratum DTE7): the items counted at <c>MAIN</c> in quarter <paramref name="q"/> (0–3) of the year: 0-based
    /// position p in item number order (ordinal) with p mod 4 == q.
    /// </summary>
    public static IReadOnlyList<string> CountQuarterItems(bool small, int q) =>
        ItemNumbers(small).Order(StringComparer.Ordinal).Where((_, p) => p % 4 == q).ToArray();

    /// <summary>The <c>SHOP</c> price (4.7, erratum DTE9): list × 1.10, rounded to cents, midpoint away from zero.</summary>
    public static decimal ShopPrice(decimal list) => Math.Round(list * 1.10m, 2, MidpointRounding.AwayFromZero);

    /// <summary>The receipt date of a CON item's first opening lot (erratum DTE4): Start − 180 days.</summary>
    public static readonly DateOnly OpeningLot1Date = Start.AddDays(-180);

    /// <summary>The receipt date of a CON item's second opening lot (erratum DTE4): Start − 90 days.</summary>
    public static readonly DateOnly OpeningLot2Date = Start.AddDays(-90);

    // ---- 4.9: the sales order quota --------------------------------------------------------------------------------

    /// <summary>
    /// round(k × 1.10^(i/12) × s(m)) per month, pro rata to the working days up to Today in Today's month (4.9). Written
    /// out for the two runs of the spec (Python, half-up and half-even give the same): small Sep 20, Oct 20, Nov 28,
    /// Dec 5 (28.675 × 4/21 working days = 5.46); 73 in all. The standard run's 25 months sum to 6,229.
    /// </summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> SmallOrderQuota = new Dictionary<DateOnly, int>
    {
        [new(2026, 9, 1)] = 20,
        [new(2026, 10, 1)] = 20,
        [new(2026, 11, 1)] = 28,
        [new(2026, 12, 1)] = 5,
    };

    /// <summary>The forced back order's day (4.10): the first working day of Start's second month.</summary>
    public static readonly DateOnly BackOrderDay = new(2026, 10, 1);

    // ---- Readers ---------------------------------------------------------------------------------------------------

    /// <summary>The plans of the stock stage (lane <c>stock</c>).</summary>
    public static IEnumerable<DemoPlan> StockPlans(IEnumerable<DemoPlan> plans) => plans.Where(p => p.Lane == StockLane);

    /// <summary>The working days from <paramref name="from"/> (exclusive) to <paramref name="to"/> (inclusive).</summary>
    public static int WorkingDaysBetween(DateOnly from, DateOnly to) => Demo.WorkingDays(from.AddDays(1), to).Count();

    /// <summary>The <paramref name="n"/>th working day (1-based) of the month of <paramref name="month"/>.</summary>
    public static DateOnly NthWorkingDay(DateOnly month, int n) => Demo.WorkingDays(Demo.MonthStart(month), Demo.MonthStart(month).AddMonths(1).AddDays(-1)).ElementAt(n - 1);

    public static DateOnly LastWorkingDay(DateOnly month) => Demo.WorkingDays(Demo.MonthStart(month), Demo.MonthStart(month).AddMonths(1).AddDays(-1)).Last();

    public static DateOnly PreviousWorkingDay(DateOnly day)
    {
        var d = day.AddDays(-1);
        while (!Demo.IsWorkingDay(d))
        {
            d = d.AddDays(-1);
        }

        return d;
    }

    public static DateOnly NextWorkingDay(DateOnly day)
    {
        var d = day.AddDays(1);
        while (!Demo.IsWorkingDay(d))
        {
            d = d.AddDays(1);
        }

        return d;
    }

    /// <summary>The audit records of the costing workers for the company (system actor <c>inventory.costing</c>).</summary>
    public static IReadOnlyList<AuditRecord> CostingAudit(RecordedRun run) =>
        run.Kernel.Audit.Where(a => a.Company == run.Report.Company && a.Actor.Id == CostingActor).ToArray();

    public static string Kind(JsonElement movement) => movement.Str("kind");
}

/// <summary>
/// The stock ledger replayed from the kernel's committed <c>stock.movement-posted</c> events (signed quantities,
/// docs/specs/inventory.md "The movement row"): the truth the engine's quantity model must equal (4.6, V15).
/// </summary>
internal sealed class StockReplay
{
    private readonly Dictionary<(string Item, string Location, string? Bin, string? Lot), decimal> _onHand = [];
    private readonly Dictionary<(string Item, string Serial), int> _serials = [];

    public List<string> Problems { get; } = [];

    public IReadOnlyDictionary<(string Item, string Location, string? Bin, string? Lot), decimal> OnHand => _onHand;

    public IReadOnlyDictionary<(string Item, string Serial), int> Serials => _serials;

    /// <summary>Replays the movements in log order, recording every running quantity below 0 and every serial on hand twice.</summary>
    public static StockReplay Of(IEnumerable<RecordedEvent> log)
    {
        var replay = new StockReplay();
        foreach (var e in log.Where(e => e.ContractName == "stock.movement-posted"))
        {
            var movement = Demo.Json(e.Event);
            var item = movement.Str("itemNo");
            var location = movement.Str("locationCode");
            foreach (var line in movement.Arr("lines"))
            {
                var key = (item, location, line.StrOrNull("bin"), line.StrOrNull("lot"));
                var quantity = line.Dec("quantity");
                var now = replay._onHand.GetValueOrDefault(key) + quantity;
                replay._onHand[key] = now;
                if (now < 0)
                {
                    replay.Problems.Add($"{item}/{location}/{key.Item3}/{key.Item4} at {now} after {movement.Str("documentNo")}");
                }

                foreach (var serial in line.Strs("serials"))
                {
                    var count = replay._serials.GetValueOrDefault((item, serial)) + Math.Sign(quantity);
                    replay._serials[(item, serial)] = count;
                    if (count is > 1 or < 0)
                    {
                        replay.Problems.Add($"serial {serial} of {item} on hand {count} times after {movement.Str("documentNo")}");
                    }
                }
            }
        }

        return replay;
    }

    public decimal At(string item, string location) => _onHand.Where(kv => kv.Key.Item == item && kv.Key.Location == location).Sum(kv => kv.Value);
}

/// <summary>Readers of the ledger the D2 tests share.</summary>
internal static class TradingLedger
{
    /// <summary>Main-ledger lines of an account (the run's company is the only company of a memory target's journal).</summary>
    public static IEnumerable<(PostedEntry Entry, JournalLine Line)> Lines(IEnumerable<PostedEntry> journal, string account) =>
        journal.SelectMany(p => p.Entry.Lines.Select(l => (p, l))).Where(x => x.l.Account == account && x.l.Ledger is null);

    public static decimal Balance(IEnumerable<PostedEntry> journal, string account, DateOnly? to = null) =>
        Lines(journal, account).Where(x => to is null || x.Entry.Entry.PostingDate <= to).Sum(x => x.Line.Amount.Amount);

    public static bool IsCostingEntry(PostedEntry entry) => entry.Entry.DocumentNo?.StartsWith("CA", StringComparison.Ordinal) == true;

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// The small trading run on a fresh in-memory database, followed by <c>verify</c>; shared read-only by
/// <see cref="TradingRunGroup"/>. The recorder keeps every send, so the engine's plans and their results can be read.
/// </summary>
public sealed class TradingRunFixture : IAsyncLifetime
{
    private RecordedRun? _run;
    private DemoVerifyReport? _verify;

    internal RecordedRun Run => _run ?? throw new InvalidOperationException("The small trading run did not finish.");

    internal DemoVerifyReport Verify => _verify ?? throw new InvalidOperationException(
        $"The small trading run did not complete: {(_run?.Report.Error is { } e ? Demo.Canonical(e) : "no report")}");

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _run = await Demo.RunAsync(Trading.SmallRun(), cancellationToken: CancellationToken.None);
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            _verify = await DemoGenerator.VerifyAsync(_run.Options, _run.Target, Demo.Settings(), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The tests that read the shared small trading run.</summary>
[CollectionDefinition(Name)]
public sealed class TradingRunGroup : ICollectionFixture<TradingRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "small trading run";
}

/// <summary>
/// The small trading run on <c>local</c> (PostgreSQL 17, Testcontainers) with <c>--parallel 8</c>, on a dev database the
/// server seeded and stopped, followed by <c>verify</c>. Shared by <see cref="LocalTradingRunGroup"/>. Needs Docker.
/// </summary>
public sealed class LocalTradingRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;
    private DemoVerifyReport? _verify;

    internal DemoPostgres Postgres => _postgres;

    internal DevDatabase Db => _db ?? throw PostgresFixture.Unavailable();

    internal TargetRun Run => _run ?? throw PostgresFixture.Unavailable();

    internal DemoVerifyReport Verify => _verify ?? throw (_db is null ? PostgresFixture.Unavailable() : new InvalidOperationException("The local small trading run did not complete."));

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        if (PostgresFixture.SkipRequested)
        {
            return;
        }

        _db = await DevDatabase.CreateAsync(_postgres);
        var target = _db.Target();
        _run = await TargetRun.RunAsync(LocalOptions(_db, parallel: 8), target, Demo.Settings(), cancellationToken: CancellationToken.None);
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            _verify = await DemoGenerator.VerifyAsync(_run.Options, target, Demo.Settings(), CancellationToken.None);
        }
    }

    internal static DemoOptions LocalOptions(DevDatabase db, int parallel, DateOnly? today = null) =>
        Trading.SmallRun(parallel: parallel, today: today) with { Target = DemoTargetKind.Local, ConnectionString = db.ConnectionString };

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_run?.Target is IAsyncDisposable target)
        {
            await target.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }
}

/// <summary>The tests that read the shared local small trading run, and the memory one to compare with.</summary>
[CollectionDefinition(Name)]
public sealed class LocalTradingRunGroup : ICollectionFixture<LocalTradingRunFixture>, ICollectionFixture<TradingRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "local small trading run";
}
