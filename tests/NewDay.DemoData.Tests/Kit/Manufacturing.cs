using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The options and golden data of <c>manufacturing-company@1</c> (docs/specs/demo-data.md section 4b, increment D3, #583).
/// "The small manufacturing run" (9) is <c>--scenario manufacturing-company@1 --scale small --months 3 --seed 583 --today
/// 2026-12-04 --company-name "Testimise Tootmine OÜ"</c> on <c>memory</c>, so Start is Tue 1 Sep 2026. "The January run" is
/// <c>--months 4 --today 2026-02-06 --company-name "Testimise Aastavahetus OÜ"</c>, Start 1 Oct 2025. Everything here is
/// written out from the spec, never taken from the generator.
/// </summary>
internal static class Manufacturing
{
    public const string Scenario = "manufacturing-company@1";
    public const string Module = "manufacturing@1";
    public const string CompanyName = "Testimise Tootmine OÜ";
    public const string JanuaryCompanyName = "Testimise Aastavahetus OÜ";

    /// <summary>The scenario's default company name (4b, 8).</summary>
    public const string DefaultCompanyName = "Tähesaju Mööblitehas OÜ";

    public const long Seed = 583;

    /// <summary>The production costing worker's system actor (1.4, 2.5).</summary>
    public const string CostingActor = "manufacturing.costing";

    /// <summary>The plant (4b.3): no bins.</summary>
    public const string Plant = "PLANT";

    // ---- Accounts of the pack (4b.1) ------------------------------------------------------------------------------

    /// <summary>Inventory of the <c>PRODUCTS</c> group (pack version 18).</summary>
    public const string ProductsInventory = "1530";

    /// <summary>WIP of <c>GOODS</c> and <c>PRODUCTS</c>.</summary>
    public const string Wip = "1520";

    /// <summary>Every production variance and the cost difference.</summary>
    public const string Variances = "4050";

    /// <summary>Abnormal loss.</summary>
    public const string AbnormalLoss = "4070";

    /// <summary>The <c>PRODUCTS</c> adjustment and standard revaluation account.</summary>
    public const string Revaluation = "4080";

    /// <summary>The <c>PRODUCTS</c> purchase price variance account.</summary>
    public const string PurchasePriceVariance = "4040";

    /// <summary>The <c>PRODUCTS</c> cost of goods sold.</summary>
    public const string ProductsCogs = "4030";

    /// <summary>Applied labour, machine and overhead, and capitalisation.</summary>
    public const string Applied = "4400";

    public static readonly DateOnly Today = new(2026, 12, 4);
    public static readonly DateOnly Start = new(2026, 9, 1);

    public static readonly DateOnly JanuaryToday = new(2026, 2, 6);
    public static readonly DateOnly JanuaryStart = new(2025, 10, 1);

    /// <summary>The first working day of 2026 (1 Jan is a holiday): M0's day in the January run (DD106).</summary>
    public static readonly DateOnly NewYearDay = new(2026, 1, 2);

    /// <summary>The modules of <c>manufacturing-company@1</c> (4b): <c>manufacturing@1</c> after <c>trading@1</c>.</summary>
    public static readonly string[] Modules = ["company@1", "parties@1", "people@2", "trading@1", "manufacturing@1", "bank@1", "payroll@1", "month-end@1"];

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

    /// <summary>"The January run" (9): small, 4 months, Today Fri 6 Feb 2026, so Start 1 Oct 2025 and it crosses 1 January.</summary>
    public static DemoOptions JanuaryRun() => SmallRun(today: JanuaryToday, companyName: JanuaryCompanyName) with { Months = 4 };

    /// <summary>"The standard manufacturing run": the scenario's default options with Today 4 Dec 2026 (Start 1 Dec 2024).</summary>
    public static DemoOptions StandardRun(DemoTargetKind target, string? connectionString = null) => new()
    {
        Target = target,
        Scenario = Scenario,
        CompanyName = DefaultCompanyName,
        Today = Today,
        ConnectionString = connectionString,
    };

    // ---- 1.4: the D3 owner rows of the actor table ------------------------------------------------------------------

    /// <summary>The owner's manufacturing rows (1.4, decision 32).</summary>
    public static readonly IReadOnlySet<string> OwnerCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "work-center.create", "work-center.update", "overhead-rule.set", "bom.save-version", "bom.certify", "bom.close-version",
        "routing.save-version", "routing.certify", "standard-cost.create-version", "standard-cost.set", "standard-cost.roll-up",
        "standard-cost.activate", "planning.set-item-parameters", "planning.set-sourcing", "planning.save-proposals",
        "planning.accept-proposals", "production.release-order", "production.post-consumption", "production.post-time",
        "production.post-output", "production.close-order", "production.reverse-posting",
    };

    /// <summary>The commands the pack sends and the generator never does (4b.1, last row).</summary>
    public static readonly IReadOnlySet<string> PackOnlyCommands = new HashSet<string>(StringComparer.Ordinal)
    {
        "manufacturing.set-posting-setup", "manufacturing.set-settings",
    };

    // ---- 4b.4: items, structures and rates ----------------------------------------------------------------------------

    /// <summary>The products (4b.4): 10 standard, 4 small.</summary>
    public static IReadOnlyList<string> Products(bool small) => small
        ? ["DESK-120", "DESK-140", "SHELF-080", "CAB-2"]
        : ["DESK-120", "DESK-140", "DESK-160", "SHELF-080", "SHELF-100", "CAB-2", "CAB-3", "MARM-1", "TABLE-080", "STAND-1"];

    /// <summary>The frames (subassemblies, 4b.4): 3 standard, 2 small.</summary>
    public static IReadOnlyList<string> Frames(bool small) => small ? ["FRAME-120", "FRAME-140"] : ["FRAME-120", "FRAME-140", "FRAME-160"];

    /// <summary>Every made item (products and frames).</summary>
    public static IReadOnlyList<string> MadeItems(bool small) => [.. Products(small), .. Frames(small)];

    public static bool IsDesk(string item) => item.StartsWith("DESK-", StringComparison.Ordinal);

    public static bool IsFrame(string item) => item.StartsWith("FRAME-", StringComparison.Ordinal);

    /// <summary>A desk's frame: <c>DESK-120</c> → <c>FRAME-120</c>.</summary>
    public static string FrameOf(string desk) => "FRAME-" + desk["DESK-".Length..];

    /// <summary>One work center of 4b.4 with its first rate version and its overhead rule.</summary>
    public sealed record WorkCenter(string Code, string Name, decimal Labour, decimal Machine, string OverheadCode, decimal OverheadRate);

    public static readonly WorkCenter[] WorkCenters =
    [
        new("CUT", "Lõikus", 30.00m, 12.00m, "OH-CUT", 6.00m),
        new("WELD", "Keevitus", 32.00m, 8.00m, "OH-WELD", 7.00m),
        new("PAINT", "Värvimine", 28.00m, 15.00m, "OH-PAINT", 8.00m),
        new("ASSY", "Koostamine", 27.00m, 0.00m, "OH-ASSY", 4.00m),
    ];

    /// <summary>The routing of a made item (4b.4): frames CUT, WELD, PAINT; desks ASSY; the rest CUT, WELD, PAINT, ASSY.</summary>
    public static IReadOnlyList<string> RoutingOf(string item) =>
        IsFrame(item) ? ["CUT", "WELD", "PAINT"] : IsDesk(item) ? ["ASSY"] : ["CUT", "WELD", "PAINT", "ASSY"];

    /// <summary>A rate raised by 4 % and rounded to cents (M0); 0 stays 0.</summary>
    public static decimal NewYearRate(decimal rate) => Math.Round(rate * 1.04m, 2, MidpointRounding.AwayFromZero);

    // ---- 4b.9: the sales order quotas ---------------------------------------------------------------------------------

    /// <summary>
    /// Product orders, small: round(12 × 1.10^(i/12) × s(m)) with s = 1.2 in Aug and Sep, 0.8 in Jul and Dec, December pro
    /// rata to 4 of its 21 working days: Sep 14 (14.4), Oct 12, Nov 12, Dec 2 (9.83 × 4/21 = 1.87); 40 in all (written out
    /// by hand with Python, half-up and half-even agree).
    /// </summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> SmallProductQuota = new Dictionary<DateOnly, int>
    {
        [new(2026, 9, 1)] = 14,
        [new(2026, 10, 1)] = 12,
        [new(2026, 11, 1)] = 12,
        [new(2026, 12, 1)] = 2,
    };

    /// <summary>Accessory orders, small (k = 6): Sep 7, Oct 6, Nov 6, Dec 1 (0.94); 20 in all.</summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> SmallAccessoryQuota = new Dictionary<DateOnly, int>
    {
        [new(2026, 9, 1)] = 7,
        [new(2026, 10, 1)] = 6,
        [new(2026, 11, 1)] = 6,
        [new(2026, 12, 1)] = 1,
    };

    /// <summary>The January run's product orders (DD106): Oct 12, Nov 12, Dec 10 (9.75), Jan 12, Feb 3 (5 of 19 working days); 49.</summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> JanuaryProductQuota = new Dictionary<DateOnly, int>
    {
        [new(2025, 10, 1)] = 12,
        [new(2025, 11, 1)] = 12,
        [new(2025, 12, 1)] = 10,
        [new(2026, 1, 1)] = 12,
        [new(2026, 2, 1)] = 3,
    };

    /// <summary>The January run's accessory orders (DD106): Oct 6, Nov 6, Dec 5, Jan 6, Feb 2; 25.</summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> JanuaryAccessoryQuota = new Dictionary<DateOnly, int>
    {
        [new(2025, 10, 1)] = 6,
        [new(2025, 11, 1)] = 6,
        [new(2025, 12, 1)] = 5,
        [new(2026, 1, 1)] = 6,
        [new(2026, 2, 1)] = 2,
    };

    /// <summary>The standard run's product orders per month (k = 90, Dec 2024 … Dec 2026, December 2026 4/21); 2,390.</summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> StandardProductQuota = Months(new(2024, 12, 1),
        [72, 91, 91, 92, 93, 94, 94, 76, 115, 116, 97, 98, 79, 100, 101, 101, 102, 103, 104, 84, 127, 128, 107, 108, 17]);

    /// <summary>The standard run's accessory orders per month (k = 40); 1,062.</summary>
    public static readonly IReadOnlyDictionary<DateOnly, int> StandardAccessoryQuota = Months(new(2024, 12, 1),
        [32, 40, 41, 41, 41, 42, 42, 34, 51, 52, 43, 44, 35, 44, 45, 45, 45, 46, 46, 37, 56, 57, 48, 48, 7]);

    private static Dictionary<DateOnly, int> Months(DateOnly first, int[] counts) =>
        counts.Select((n, i) => (Month: first.AddMonths(i), n)).ToDictionary(x => x.Month, x => x.n);

    /// <summary>
    /// Asserts sales orders per month: products exactly the quota; accessories exactly the quota, plus exactly one in the
    /// forced back order's month (4.10, the first working day of Start's second month), which comes on top of the quota
    /// and is dated that day (erratum DME3, as DTE1).
    /// </summary>
    public static void AssertQuotas(
        IReadOnlyList<JsonElement> orders,
        IReadOnlyDictionary<DateOnly, int> products,
        IReadOnlyDictionary<DateOnly, int> accessories,
        DateOnly backOrderDay)
    {
        static Dictionary<DateOnly, int> ByMonth(IEnumerable<JsonElement> os) =>
            os.GroupBy(o => Demo.MonthStart(o.Date("orderDate"))).ToDictionary(g => g.Key, g => g.Count());

        var atPlant = orders.Where(o => o.Str("locationCode") == Plant).ToArray();
        var atMain = orders.Where(o => o.Str("locationCode") == "MAIN").ToArray();
        Assert.Equal(orders.Count, atPlant.Length + atMain.Length);
        Assert.Equal(products.OrderBy(kv => kv.Key), ByMonth(atPlant).OrderBy(kv => kv.Key));

        var actual = ByMonth(atMain);
        Assert.Equal(accessories.Keys.Order(), actual.Keys.Order());
        Assert.Contains(Demo.MonthStart(backOrderDay), accessories.Keys);
        foreach (var (month, quota) in accessories)
        {
            var expected = month == Demo.MonthStart(backOrderDay) ? quota + 1 : quota;
            Assert.True(expected == actual[month], $"{month:yyyy-MM}: {actual[month]} accessory orders, expected {expected} (quota {quota}{(expected > quota ? " + the forced back order" : "")}).");
        }

        Assert.Contains(atMain, o => o.Date("orderDate") == backOrderDay);
        Assert.Equal(accessories.Values.Sum() + 1, atMain.Length);
    }

    // ---- 4b.5, 4b.6: dates ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The MRP days of the small run (DD101): Start's first working day Tue 1 Sep 2026 and the 13 Mondays 7 Sep … 30 Nov 2026
    /// (none is a holiday).
    /// </summary>
    public static IReadOnlyList<DateOnly> SmallMrpDays =>
        [Start, .. Enumerable.Range(0, 13).Select(w => new DateOnly(2026, 9, 7).AddDays(7 * w))];

    /// <summary>The set id of an MRP day (4b.6): <c>MRP-{yyyy-MM-dd}</c>.</summary>
    public static string SetId(DateOnly day) => "MRP-" + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The reversal story's day in the small run (4b.10, DD107): Thu 15 Oct 2026.</summary>
    public static readonly DateOnly ReversalDay = new(2026, 10, 15);

    /// <summary>The MRP day DD120 cancels after: Mon 12 Oct 2026.</summary>
    public static readonly DateOnly CancelDay = new(2026, 10, 12);

    /// <summary>The count day of the small run (T11, DD118): Wed 30 Sep 2026, quarter q = 2.</summary>
    public static readonly DateOnly CountDay = new(2026, 9, 30);

    /// <summary>
    /// The components counted at <c>PLANT</c> in quarter <paramref name="q"/> (4b.5, T11 by erratum DTE7): 0-based position p
    /// in item number order (ordinal) among the components with p mod 4 == q, before skipping open reservations.
    /// </summary>
    public static IReadOnlyList<string> CountQuarterComponents(IEnumerable<string> components, int q) =>
        components.Order(StringComparer.Ordinal).Where((_, p) => p % 4 == q).ToArray();

    // ---- Readers -------------------------------------------------------------------------------------------------------

    /// <summary>The audit records of the production costing worker for the company (system actor <c>manufacturing.costing</c>).</summary>
    public static IReadOnlyList<AuditRecord> CostingAudit(RecordedRun run) =>
        run.Kernel.Audit.Where(a => a.Company == run.Report.Company && a.Actor.Id == CostingActor).ToArray();

    /// <summary>The sum of a <c>CostElements</c> value (the six elements, never a serialized total).</summary>
    public static decimal Total(JsonElement value) =>
        new[] { "material", "materialOverhead", "labour", "machine", "manufacturingOverhead", "subcontracting" }
            .Sum(n => value.Has(n) ? value.Dec(n) : 0m);

    /// <summary>The number of decimals of <paramref name="d"/> as written (trailing zeros ignored).</summary>
    public static int Decimals(decimal d)
    {
        var text = d.ToString(CultureInfo.InvariantCulture);
        var point = text.IndexOf('.', StringComparison.Ordinal);
        return point < 0 ? 0 : text.TrimEnd('0').Length - point - 1;
    }

    public static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

/// <summary>
/// The items of a manufacturing run, classified from the engine's own setup commands (4b.4): made items are in group
/// <c>PRODUCTS</c>; a <c>GOODS</c> item with a <c>planning.set-sourcing</c> is a component; any other <c>GOODS</c> item is an
/// accessory (resale, at <c>MAIN</c>).
/// </summary>
internal sealed class ManufacturingItems
{
    private ManufacturingItems(IReadOnlyDictionary<string, JsonElement> items, IReadOnlySet<string> sourced)
    {
        All = items;
        Made = items.Values.Where(i => i.Str("productGroup") == "PRODUCTS").Select(i => i.Str("no")).Order(StringComparer.Ordinal).ToArray();
        Frames = Made.Where(Manufacturing.IsFrame).ToArray();
        Products = Made.Where(i => !Manufacturing.IsFrame(i)).ToArray();
        Components = items.Values.Where(i => i.Str("productGroup") == "GOODS" && sourced.Contains(i.Str("no"))).Select(i => i.Str("no")).Order(StringComparer.Ordinal).ToArray();
        Accessories = items.Values.Where(i => i.Str("productGroup") == "GOODS" && !sourced.Contains(i.Str("no"))).Select(i => i.Str("no")).Order(StringComparer.Ordinal).ToArray();
    }

    public IReadOnlyDictionary<string, JsonElement> All { get; }

    public IReadOnlyList<string> Made { get; }

    public IReadOnlyList<string> Frames { get; }

    public IReadOnlyList<string> Products { get; }

    public IReadOnlyList<string> Components { get; }

    public IReadOnlyList<string> Accessories { get; }

    public static ManufacturingItems Of(PlanLog log) => new(
        log.CommandsNamed("item.create").ToDictionary(i => i.Str("no"), StringComparer.Ordinal),
        log.CommandsNamed("planning.set-sourcing").Select(s => s.Str("itemNo")).ToHashSet(StringComparer.Ordinal));

    public string Unit(string item) => All[item].Str("unit");

    public string Method(string item) => All[item].StrOrNull("costingMethod") ?? "average";

    public string Tracking(string item) => All[item].StrOrNull("tracking") ?? "none";

    public bool IsComponent(string item) => Components.Contains(item);

    /// <summary>Units counted in whole numbers (4b.7): PCS and BOX.</summary>
    public bool IsWholeUnit(string item) => Unit(item) is "PCS" or "BOX";
}

/// <summary>
/// The production orders of a run, folded from the kernel's committed events in log order (docs/specs/manufacturing.md
/// contracts): the truth the stories and V16–V19 are checked against.
/// </summary>
internal sealed class ProductionBook
{
    public Dictionary<string, OrderTrack> Orders { get; } = new(StringComparer.Ordinal);

    public static ProductionBook Of(IEnumerable<RecordedEvent> log)
    {
        var book = new ProductionBook();
        var postings = new Dictionary<string, Posting>(StringComparer.Ordinal);
        foreach (var e in log)
        {
            if (!e.ContractName.StartsWith("production.", StringComparison.Ordinal))
            {
                continue;
            }

            var json = Demo.Json(e.Event);
            switch (e.ContractName)
            {
                case "production.order-created":
                    book.Orders[json.Str("orderNo")] = new OrderTrack(json.Str("orderNo"), json, e.CommandId, e.Position);
                    break;
                case "production.order-released":
                    var released = book.Orders[json.Str("orderNo")];
                    released.ReleasedOn = json.Date("postingDate");
                    released.ReleasedAt = e.Position;
                    released.CostVersion = json.StrOrNull("costVersion");
                    break;
                case "production.order-closed":
                    var closed = book.Orders[json.Str("orderNo")];
                    closed.ClosedOn = json.Date("postingDate");
                    closed.ClosedAt = e.Position;
                    break;
                case "production.posted":
                    var posting = new Posting(json.Str("documentNo"), json.Str("orderNo"), json.Str("kind"), json.Date("postingDate"), e.Position, e.CommandId, json.Arr("lines"));
                    postings[posting.DocumentNo] = posting;
                    book.Orders[posting.OrderNo].Postings.Add(posting);
                    break;
                case "production.posting-reversed":
                    var reversed = postings[json.Str("documentNo")];
                    reversed.ReversedOn = json.Date("postingDate");
                    reversed.ReversedAt = e.Position;
                    break;
                case "production.material-reserved":
                    book.Orders[json.Str("orderNo")].Reservations.Add((json, e.Position));
                    break;
                case "production.reservation-released":
                    book.Orders[json.Str("orderNo")].ReservationsReleased.Add((json.Get("componentLineNo").GetInt32(), e.Position));
                    break;
                case "production.cost-applied":
                    book.Orders[json.Str("orderNo")].CostApplied.Add((json, e.Position));
                    break;
                case "production.variances-settled":
                    book.Orders[json.Str("orderNo")].Settlements.Add(json);
                    break;
                default:
                    break;
            }
        }

        return book;
    }

    /// <summary>Every posting of a kind, reversed ones included, in log order.</summary>
    public IEnumerable<Posting> Postings(string kind) => Orders.Values.SelectMany(o => o.Postings).Where(p => p.Kind == kind).OrderBy(p => p.Position);

    /// <summary>One production order as the log has it.</summary>
    internal sealed class OrderTrack(string no, JsonElement created, Guid createdBy, long createdAt)
    {
        public string No { get; } = no;

        public JsonElement Created { get; } = created;

        public Guid CreatedBy { get; } = createdBy;

        public long CreatedAt { get; } = createdAt;

        public string Item => Created.Str("itemNo");

        public decimal Quantity => Created.Dec("quantity");

        public DateOnly StartDate => Created.Date("startDate");

        public DateOnly? ReleasedOn { get; set; }

        public long? ReleasedAt { get; set; }

        public string? CostVersion { get; set; }

        public DateOnly? ClosedOn { get; set; }

        public long? ClosedAt { get; set; }

        public List<Posting> Postings { get; } = [];

        public List<(JsonElement Json, long Position)> Reservations { get; } = [];

        public List<(int Line, long Position)> ReservationsReleased { get; } = [];

        public List<(JsonElement Json, long Position)> CostApplied { get; } = [];

        public List<JsonElement> Settlements { get; } = [];

        /// <summary>The postings that stand (not reversed), in log order.</summary>
        public IEnumerable<Posting> Live => Postings.Where(p => p.ReversedOn is null);

        public IReadOnlyList<JsonElement> Components => Created.Arr("components");

        public IReadOnlyList<JsonElement> Operations => Created.Arr("operations");

        /// <summary>A component line's expected quantity.</summary>
        public decimal Expected(int componentLineNo) => Components.Single(c => c.Get("lineNo").GetInt32() == componentLineNo).Dec("expectedQuantity");
    }

    /// <summary>One production posting (series MP).</summary>
    internal sealed record Posting(string DocumentNo, string OrderNo, string Kind, DateOnly Date, long Position, Guid CommandId, IReadOnlyList<JsonElement> Lines)
    {
        public DateOnly? ReversedOn { get; set; }

        public long? ReversedAt { get; set; }
    }
}

/// <summary>
/// The small manufacturing run on a fresh in-memory database, followed by <c>verify</c>; shared read-only by
/// <see cref="ManufacturingRunGroup"/>.
/// </summary>
public sealed class ManufacturingRunFixture : IAsyncLifetime
{
    private RecordedRun? _run;
    private DemoVerifyReport? _verify;

    internal RecordedRun Run => _run ?? throw new InvalidOperationException("The small manufacturing run did not finish.");

    internal DemoVerifyReport Verify => _verify ?? throw new InvalidOperationException(
        $"The small manufacturing run did not complete: {(_run?.Report.Error is { } e ? Demo.Canonical(e) : "no report")}");

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _run = await Demo.RunAsync(Manufacturing.SmallRun(), cancellationToken: CancellationToken.None);
        if (_run.Report.Status == DemoRunStatus.Complete)
        {
            _verify = await DemoGenerator.VerifyAsync(_run.Options, _run.Target, Demo.Settings(), CancellationToken.None);
        }
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The tests that read the shared small manufacturing run.</summary>
[CollectionDefinition(Name)]
public sealed class ManufacturingRunGroup : ICollectionFixture<ManufacturingRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "small manufacturing run";
}

/// <summary>The January run (DD106) on a fresh in-memory database; shared by <see cref="JanuaryRunGroup"/>.</summary>
public sealed class JanuaryRunFixture : IAsyncLifetime
{
    private RecordedRun? _run;

    internal RecordedRun Run => _run ?? throw new InvalidOperationException("The January run did not finish.");

    /// <inheritdoc />
    public async ValueTask InitializeAsync() =>
        _run = await Demo.RunAsync(Manufacturing.JanuaryRun(), systemDate: Demo.SystemDate, cancellationToken: CancellationToken.None);

    /// <inheritdoc />
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>The tests that read the shared January run.</summary>
[CollectionDefinition(Name)]
public sealed class JanuaryRunGroup : ICollectionFixture<JanuaryRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "January manufacturing run";
}

/// <summary>
/// The small manufacturing run on <c>local</c> (PostgreSQL 17, Testcontainers) with <c>--parallel 8</c>, on a dev database
/// the server seeded and stopped, followed by <c>verify</c>. Shared by <see cref="LocalManufacturingRunGroup"/>. Needs Docker.
/// </summary>
public sealed class LocalManufacturingRunFixture : IAsyncLifetime
{
    private readonly DemoPostgres _postgres = new();
    private DevDatabase? _db;
    private TargetRun? _run;
    private DemoVerifyReport? _verify;

    internal DemoPostgres Postgres => _postgres;

    internal DevDatabase Db => _db ?? throw PostgresFixture.Unavailable();

    internal TargetRun Run => _run ?? throw PostgresFixture.Unavailable();

    internal DemoVerifyReport Verify => _verify ?? throw (_db is null ? PostgresFixture.Unavailable() : new InvalidOperationException("The local small manufacturing run did not complete."));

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

    internal static DemoOptions LocalOptions(DevDatabase db, int parallel) =>
        Manufacturing.SmallRun(parallel: parallel) with { Target = DemoTargetKind.Local, ConnectionString = db.ConnectionString };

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

/// <summary>The tests that read the shared local small manufacturing run, and the memory one to compare with.</summary>
[CollectionDefinition(Name)]
public sealed class LocalManufacturingRunGroup : ICollectionFixture<LocalManufacturingRunFixture>, ICollectionFixture<ManufacturingRunFixture>
{
    /// <summary>The collection's name.</summary>
    public const string Name = "local small manufacturing run";
}
