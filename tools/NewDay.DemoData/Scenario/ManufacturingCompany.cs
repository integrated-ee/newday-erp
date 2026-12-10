using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Planning;

namespace NewDay.DemoData;

/// <summary>
/// Scenario <c>manufacturing-company@1</c> (docs/specs/demo-data.md 4b, increment D3), scales <c>small</c> and
/// <c>standard</c>: an office furniture maker. It is <c>trading-company@1</c>'s planner (party directory, quantity model,
/// receiving, purchase invoicing, selling, bank and close) with <c>manufacturing@1</c>'s plant on top: the master data of
/// 4b.3, the weekly MRP run read from <c>planning.proposals</c> (4b.6), and the production orders of 4b.7, interleaved with
/// trading's T steps in the stock stage (4b.5). <c>trading-company@1</c> itself never comes here, so its plans stay D2's
/// (DD119).
/// </summary>
internal sealed partial class ManufacturingCompany : TradingCompany
{
    private const string Plant = "PLANT";
    private const string Products = "PRODUCTS";
    private const string Module = ProjectsCompanyModules.Manufacturing;

    /// <summary>The work centers of 4b.4: code, name, labour and machine rate (EUR/h) and overhead rate (EUR/h).</summary>
    private static readonly (string Code, string Name, decimal Labour, decimal Machine, decimal Overhead)[] WorkCenters =
    [
        ("CUT", "Lõikus", 30.00m, 12.00m, 6.00m),
        ("WELD", "Keevitus", 32.00m, 8.00m, 7.00m),
        ("PAINT", "Värvimine", 28.00m, 15.00m, 8.00m),
        ("ASSY", "Koostamine", 27.00m, 0.00m, 4.00m),
    ];

    /// <summary>
    /// The components of 4b.4 (DME7: numbers and prices are the implementer's): number, description, unit, price at Start
    /// (EUR), costing method, lot-tracked with expiry, pack, and whether the small scale has it.
    /// </summary>
    private static readonly (string No, string Description, string Unit, decimal Price, CostingMethod Method, bool Lot, int Pack, bool Small)[] ComponentList =
    [
        ("BOARD-120", "Desk top 120 × 80 cm", "PCS", 21.00m, CostingMethod.Fifo, false, 10, true),
        ("BOARD-140", "Desk top 140 × 80 cm", "PCS", 26.00m, CostingMethod.Fifo, false, 10, true),
        ("BOARD-160", "Desk top 160 × 80 cm", "PCS", 31.00m, CostingMethod.Fifo, false, 10, false),
        ("BOLT-M8", "Bolts M8, box of 100", "BOX", 6.00m, CostingMethod.Average, false, 10, false),
        ("BOX-L", "Carton, large", "PCS", 3.20m, CostingMethod.Average, false, 50, true),
        ("BOX-M", "Carton, medium", "PCS", 2.10m, CostingMethod.Average, false, 50, true),
        ("BOX-S", "Carton, small", "PCS", 1.30m, CostingMethod.Average, false, 50, false),
        ("BRKT-01", "Shelf bracket", "PCS", 1.10m, CostingMethod.Average, false, 100, false),
        ("CABLE-01", "Cable clip set", "PCS", 0.90m, CostingMethod.Average, false, 100, false),
        ("CAP-25", "Tube end cap 25 mm", "PCS", 0.12m, CostingMethod.Average, false, 500, false),
        ("CAP-30", "Tube end cap 30 mm", "PCS", 0.15m, CostingMethod.Average, false, 500, false),
        ("CASTOR-01", "Castor wheel", "PCS", 2.10m, CostingMethod.Average, false, 100, false),
        ("CLAMP-01", "Desk clamp", "PCS", 6.50m, CostingMethod.Average, false, 20, false),
        ("FOAM-01", "Packing foam", "M", 0.80m, CostingMethod.Average, false, 50, false),
        ("FOOT-01", "Levelling foot", "PCS", 0.60m, CostingMethod.Average, false, 200, false),
        ("GLIDE-01", "Floor glide", "PCS", 0.35m, CostingMethod.Average, false, 200, true),
        ("GLUE-01", "Assembly glue", "KG", 9.40m, CostingMethod.Average, true, 20, false),
        ("HANDLE-01", "Drawer handle", "PCS", 2.40m, CostingMethod.Average, false, 50, true),
        ("HINGE-01", "Cabinet hinge", "PCS", 1.80m, CostingMethod.Average, false, 100, true),
        ("LOCK-01", "Cabinet lock", "PCS", 4.60m, CostingMethod.Average, false, 20, false),
        ("NUT-M8", "Nuts M8, box of 100", "BOX", 3.00m, CostingMethod.Average, false, 10, false),
        ("PAINT-BLK", "Powder paint, black", "KG", 6.80m, CostingMethod.Average, true, 100, true),
        ("PAINT-GRY", "Powder paint, grey", "KG", 6.90m, CostingMethod.Average, true, 100, false),
        ("PAINT-WHT", "Powder paint, white", "KG", 7.10m, CostingMethod.Average, true, 100, false),
        ("SCREW-M6", "Screws M6, box of 100", "BOX", 3.50m, CostingMethod.Average, false, 10, true),
        ("SCREW-M8", "Screws M8, box of 100", "BOX", 4.20m, CostingMethod.Average, false, 10, false),
        ("SHEET-1", "Sheet steel 1 mm", "KG", 1.65m, CostingMethod.Fifo, false, 50, false),
        ("SHEET-2", "Sheet steel 2 mm", "KG", 1.55m, CostingMethod.Fifo, false, 50, false),
        ("SHELF-PIN", "Shelf pins, box of 100", "BOX", 2.20m, CostingMethod.Average, false, 10, true),
        ("SPRING-01", "Gas spring", "PCS", 8.20m, CostingMethod.Average, false, 20, false),
        ("TAPE-01", "Edge tape", "M", 0.05m, CostingMethod.Average, false, 100, false),
        ("TRAY-01", "Cable tray", "PCS", 7.50m, CostingMethod.Average, false, 20, false),
        ("TUBE-25", "Steel tube 25 mm", "M", 2.40m, CostingMethod.Fifo, false, 6, true),
        ("TUBE-30", "Steel tube 30 mm", "M", 3.10m, CostingMethod.Fifo, false, 6, false),
        ("TUBE-40", "Steel tube 40 mm", "M", 3.40m, CostingMethod.Fifo, false, 6, false),
        ("WIRE-08", "Welding wire 0.8 mm", "KG", 4.20m, CostingMethod.Average, false, 15, true),
    ];

    private readonly IPlanningReads _reads;
    private readonly List<MadeItem> _made = [];
    private readonly Dictionary<string, MadeItem> _madeByNo = new(StringComparer.Ordinal);
    private readonly List<Item> _components = [];
    private readonly List<Item> _accessories = [];

    /// <summary>Every sourcing version: component, vendor, valid from, EUR price and lead time (4b.4, M0).</summary>
    private readonly List<Sourcing> _sourcing = [];

    public ManufacturingCompany(DemoRun run, IReadOnlyList<string> modules, StockModel model, IPlanningReads reads)
        : base(run, modules, model) => _reads = reads;

    // ---------------------------------------------------------------- volumes (4b.9)

    /// <summary>s(m) of 4b.9: 1.2 in August and September, 0.8 in July and December, else 1.0.</summary>
    private protected override double Season(DateOnly month) => month.Month switch
    {
        8 or 9 => 1.2,
        7 or 12 => 0.8,
        _ => 1.0,
    };

    /// <summary>Product sales orders (4b.9): k = 90, small 12.</summary>
    private decimal ProductQuota(DateOnly month) => Quota(month, _run.Small ? 12 : 90);

    /// <summary>Accessory sales orders (4b.9): k = 40, small 6; trading's demand model plans the accessories by it.</summary>
    private protected override decimal MonthQuota(DateOnly month) => Quota(month, _run.Small ? 6 : 40);

    /// <summary>No <c>SHOP</c> (4b.5).</summary>
    private protected override int ShopPercent => 0;

    /// <summary>An accessory order draws from the accessories only.</summary>
    private protected override IEnumerable<Item> SoldWith(Item item) => _accessories;

    // ---------------------------------------------------------------- operating overhead (erratum DME31)

    /// <summary>
    /// The plant's monthly operating overhead in the standard scale (erratum DME31): rent of the plant and office, utilities
    /// and insurance. Booked as trading's expense invoices to 4100, so it is period cost and never enters standard cost or
    /// WIP. The small scale keeps trading's terms: its 8 people already outweigh its revenue (DME5).
    /// </summary>
    private static readonly (decimal Rent, decimal UtilitiesMin, decimal UtilitiesMax, decimal InsuranceMin, decimal InsuranceMax) StandardOverhead =
        (40_000m, 18_000m, 24_000m, 3_200m, 3_800m);

    /// <inheritdoc />
    private protected override (int Day, decimal Min, decimal Max, string Tax, string Text) ExpenseTerms(string kind)
    {
        var o = StandardOverhead;
        var terms = base.ExpenseTerms(kind);
        return _run.Small ? terms : kind switch
        {
            "rent" => terms with { Min = o.Rent, Max = o.Rent, Text = "Plant, warehouse and office rent" },
            "power" => terms with { Min = o.UtilitiesMin, Max = o.UtilitiesMax, Text = "Electricity, gas and water for the plant" },
            "insurance" => terms with { Min = o.InsuranceMin, Max = o.InsuranceMax, Text = "Plant, stock and liability insurance" },
            _ => terms,
        };
    }

    // ---------------------------------------------------------------- people and assets (4b.3)

    /// <summary>
    /// The role table of 4b.3. In the standard scale sales and office staff are paid more (erratum DME31, part of the
    /// plant's operating overhead); the small scale keeps the lower bands.
    /// </summary>
    /// <remarks>Runs from <see cref="TradingCompany"/>'s constructor: it must not use a field this class assigns in its own constructor (field initializers have already run).</remarks>
    private protected override IReadOnlyList<(string Code, string Name, decimal GrossMin, decimal GrossMax)> Roles =>
    [
        ("DIRECTOR", "Juhataja", 5_500m, 6_500m),
        ("PLANTMGR", "Tootmisjuht", 3_200m, 3_900m),
        ("OPERATOR", "Operaator", 1_900m, 2_500m),
        _run.Small ? ("SALES", "Müügijuht", 2_600m, 3_400m) : ("SALES", "Müügijuht", 3_400m, 4_200m),
        ("BUYER", "Ostujuht", 2_600m, 3_200m),
        ("WAREHOUSE", "Laotöötaja", 1_700m, 2_100m),
        _run.Small ? ("OFFICE", "Kontor ja finants", 2_000m, 2_800m) : ("OFFICE", "Kontor ja finants", 2_600m, 3_400m),
    ];

    /// <summary>22 at Start (small 8: 1, 1, 3, 1, 0, 1, 1).</summary>
    /// <remarks>Runs from <see cref="TradingCompany"/>'s constructor: it must not use a field this class assigns in its own constructor (field initializers have already run).</remarks>
    private protected override IReadOnlyList<string> StartRoles => _run.Small
        ? ["DIRECTOR", "PLANTMGR", "OPERATOR", "OPERATOR", "OPERATOR", "SALES", "WAREHOUSE", "OFFICE"]
        : ["DIRECTOR", "PLANTMGR", .. Enumerable.Repeat("OPERATOR", 11), "SALES", "SALES", "SALES", "BUYER", "WAREHOUSE", "WAREHOUSE", "WAREHOUSE", "OFFICE", "OFFICE"];

    /// <summary>Operators 11 → 13 (months n/3 and n/2), office 2 → 3 (month 2n/3): 25 at Today.</summary>
    /// <remarks>Runs from <see cref="TradingCompany"/>'s constructor: it must not use a field this class assigns in its own constructor (field initializers have already run).</remarks>
    private protected override void HiresAndLeavers(Func<string, DateOnly, Person> make)
    {
        var n = _run.Options.Months;
        make("OPERATOR", WorkingDayOfMonth(_run.Start.AddMonths(n / 3), 1));
        make("OPERATOR", WorkingDayOfMonth(_run.Start.AddMonths(n / 2), 1));
        make("OFFICE", WorkingDayOfMonth(_run.Start.AddMonths(2 * n / 3), 1));
    }

    /// <summary>The plant's machinery group of 84 months (4b.3) and the trading assets of 4.3.</summary>
    private protected override IReadOnlyList<(string Name, decimal Cost, decimal Depreciated, int Months)> Assets { get; } =
    [
        ("Production machinery", 840_000m, 240_000m, 84),
        ("Warehouse racks", 24_000m, 6_000m, 120),
        ("Forklift", 18_000m, 7_200m, 60),
        ("IT equipment", 12_000m, 4_000m, 36),
    ];

    private protected override string AssetsText => "the production machinery, the racks, the forklift and the IT equipment";

    // ---------------------------------------------------------------- vendors and items (4b.4)

    /// <summary>The component vendors of 4b.4 (DME8): 8 Estonian, 2 Finnish, 1 Latvian, 1 Swedish; small 2 Estonian and 1 Finnish.</summary>
    /// <remarks>Runs from <see cref="TradingCompany"/>'s constructor: it must not use a field this class assigns in its own constructor (field initializers have already run).</remarks>
    private protected override IEnumerable<(string Name, string Country, string Kind, DateOnly? From)> MoreVendors(Func<string> word)
    {
        string[] countries = _run.Small ? ["EE", "EE", "FI"] : ["EE", "EE", "EE", "EE", "EE", "EE", "EE", "EE", "FI", "FI", "LV", "SE"];
        foreach (var country in countries)
        {
            var w = word();
            var name = country switch
            {
                "FI" => $"{w} Teräs Oy",
                "LV" => $"SIA {w} Metāls",
                "SE" => $"{w} Stål AB",
                _ => $"{w} Metall OÜ",
            };
            yield return (name, country, ComponentsKind, null);
        }
    }

    /// <summary>
    /// A component's sourcing minimum quantity (erratum DME30): its pack in the small scale; in the standard scale 15 working
    /// days of its standard demand at Start in whole packs, so a vendor is not ordered from every week and the acceptances
    /// create 400–900 purchase orders (4b.9).
    /// </summary>
    private decimal ComponentMinimumQuantity(Item c) =>
        _run.Small ? c.Pack : Math.Max(c.Pack, Math.Ceiling(ComponentDemand(c) * 15m / c.Pack) * c.Pack);

    /// <summary>The accessories (resale, at <c>MAIN</c>), the components and the made items of 4b.4, with their sourcing.</summary>
    /// <remarks>Runs from <see cref="TradingCompany"/>'s constructor: it must not use a field this class assigns in its own constructor (field initializers have already run).</remarks>
    private protected override void BuildItems()
    {
        BuildAccessories();
        BuildComponents();
        BuildMadeItems();
        foreach (var item in _items)
        {
            _itemByNo[item.No] = item;
        }
    }

    private void BuildAccessories()
    {
        var random = _run.Random(Module, "accessories");
        var descriptions = DemoNameLists.TradeItems
            .Select(l => l.Split('|', 2))
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(p => p[1]).ToArray(), StringComparer.Ordinal);
        var goodsVendors = _vendors.Where(v => v.Kind == GoodsKind && v.FromMonth is null).ToArray();
        foreach (var g in Groups.Where(g => g.Prefix is "CBL" or "PER" or "OFF"))
        {
            var size = _run.Small ? 2 : g.Prefix == "OFF" ? 6 : 7;
            var vendors = g.Prefix == "PER" ? goodsVendors.Where(v => v.Country is "FI" or "SE").ToArray() : goodsVendors.Where(v => v.Country == "EE").ToArray();
            for (var i = 1; i <= size; i++)
            {
                var cost = random.NextInt((long)(g.MinCost * 100), (long)(g.MaxCost * 100) + 1) / 100m;
                var markup = random.NextInt(135, 181);
                var texts = descriptions[g.Prefix];
                var item = new Item(string.Create(CultureInfo.InvariantCulture, $"{g.Prefix}-{i:D3}"), g.Prefix, texts[(i - 1) % texts.Length])
                {
                    Unit = g.Unit,
                    Method = CostingMethod.Average,
                    Pack = g.Pack,
                    MinQuantity = g.MinQuantity,
                    MaxQuantity = g.MaxQuantity,
                    Cost = cost,
                    List = Math.Round(cost * markup / 100m, 1, MidpointRounding.AwayFromZero) - 0.01m,
                    Weight = new[] { 1, 2, 3, 5, 8 }[random.Choose(30, 30, 20, 12, 8)],
                    Opening = true,
                    Vendor = vendors[(i - 1) % vendors.Length],
                };
                _accessories.Add(item);
                _items.Add(item);
            }
        }

        AssignHomeBins(_accessories);
        var opening = _run.Random(Module, "accessories/opening");
        foreach (var item in _accessories)
        {
            var days = opening.NextInt(30, 61);
            item.OpeningMain = Math.Max(1m, Math.Ceiling((Demand(item, _run.Start) * days) + item.MaxQuantity));
        }
    }

    private void BuildComponents()
    {
        var random = _run.Random(Module, "components");
        var vendors = _vendors.Where(v => v.Kind == ComponentsKind).ToArray();
        var list = ComponentList.Where(c => !_run.Small || c.Small).ToArray();
        for (var i = 0; i < list.Length; i++)
        {
            var c = list[i];
            var item = new Item(c.No, c.No.Split('-')[0], c.Description)
            {
                Unit = c.Unit,
                Location = Plant,
                Method = c.Method,
                Tracking = c.Lot ? ItemTracking.Lot : ItemTracking.None,
                Expiry = c.Lot,
                ShelfLife = c.Lot ? 365 : 0,
                Pack = c.Pack,
                Cost = c.Price,
                BoughtAt = Money(c.Price / 1.03m),
                Weight = 1,
                Opening = true,
                Vendor = vendors[i % vendors.Length],
            };
            _components.Add(item);
            _items.Add(item);
            _sourcing.Add(new Sourcing(item, item.Vendor, _run.Start, c.Price, (int)random.NextInt(3, 13)));
        }

        // A second vendor, 2 % dearer (4b.4), for 8 components (small 2), spread over the list.
        var seconds = _run.Small ? 2 : 8;
        var step = list.Length / seconds;
        for (var k = 0; k < seconds; k++)
        {
            var i = (k * step) + 1;
            var item = _components[i];
            _sourcing.Add(new Sourcing(item, vendors[(i + 1) % vendors.Length], _run.Start, Money(item.Cost * 1.02m), (int)random.NextInt(3, 13)));
        }
    }

    /// <summary>A component's primary lead time (its first sourcing).</summary>
    private int LeadTimeOf(Item component) => _sourcing.First(s => s.Item == component).LeadTime;

    /// <summary>
    /// The shortage story's component (4b.10, DME9): the FIFO component with the longest lead time over its sourcings, on a
    /// tie the lowest item number.
    /// </summary>
    private Item Scarce => _components.Where(c => c.Method == CostingMethod.Fifo)
        .OrderByDescending(c => _sourcing.Where(s => s.Item == c).Max(s => s.LeadTime))
        .ThenBy(c => c.No, StringComparer.Ordinal)
        .First();

    private void BuildMadeItems()
    {
        var random = _run.Random(Module, "made");
        string[] products = _run.Small
            ? ["DESK-120", "DESK-140", "SHELF-080", "CAB-2"]
            : ["DESK-120", "DESK-140", "DESK-160", "SHELF-080", "SHELF-100", "CAB-2", "CAB-3", "MARM-1", "TABLE-080", "STAND-1"];
        var frames = products.Where(p => p.StartsWith("DESK-", StringComparison.Ordinal)).Select(p => "FRAME-" + p[5..]).ToArray();
        foreach (var no in frames.Concat(products))
        {
            var made = new MadeItem(no, Bom(no), Routing(no, random));
            _made.Add(made);
            _madeByNo[no] = made;
        }

        // List prices (4b.4): the planned cost × 1.60–1.75, rounded as 4.7; line quantities by product family.
        foreach (var m in _made)
        {
            var (min, max) = m.No.Split('-')[0] switch
            {
                "DESK" or "TABLE" => (1, 20),
                "SHELF" or "CAB" => (1, 10),
                _ => (2, 30),
            };
            var markup = random.NextInt(160, 176);
            var standard = StandardOf(m);
            m.Item = new Item(m.No, m.No.Split('-')[0], Describe(m.No))
            {
                Group = Products,
                Location = Plant,
                Made = true,
                Method = CostingMethod.Standard,
                MinQuantity = min,
                MaxQuantity = max,
                Cost = standard,
                List = Math.Round(standard * markup / 100m, 1, MidpointRounding.AwayFromZero) - 0.01m,
                Weight = m.IsFrame ? 1 : new[] { 1, 2, 3, 5, 8 }[random.Choose(25, 30, 25, 12, 8)],
                Opening = true,
            };
            _items.Add(m.Item);
        }

        // Opening stock (4b.3 step 7): components 15–30 working days of their standard demand (the scarce one a single pack, DME19), products
        // 5–10, frames 3–6 days of their desks' demand. Lot items come in two equal lots.
        var opening = _run.Random(Module, "opening");
        var scarce = Scarce;
        foreach (var c in _components)
        {
            // The scarce one gets a single pack, so the first orders using it are short whatever their size (erratum DME19).
            var days = opening.NextInt(15, 31);
            var quantity = c == scarce ? c.Pack : Math.Max(c.Pack, Math.Ceiling(ComponentDemand(c) * days));
            c.OpeningMain = c.Expiry && quantity % 2 != 0 ? quantity + 1 : quantity;
        }

        foreach (var m in _made)
        {
            var days = m.IsFrame ? opening.NextInt(3, 7) : opening.NextInt(5, 11);
            m.Item!.OpeningMain = Math.Max(5m, Math.Ceiling(MadeDemand(m) * days));
        }
    }

    private static string Describe(string no) => no.Split('-')[0] switch
    {
        "FRAME" => $"Desk frame {no[6..]} cm",
        "DESK" => $"Office desk {no[5..]} cm",
        "SHELF" => $"Shelving unit {no[6..]} cm",
        "CAB" => $"Steel cabinet, {no[4..]} doors",
        "MARM" => "Monitor arm",
        "TABLE" => "Meeting table 80 cm",
        _ => "Desktop stand",
    };

    /// <summary>The BOM of 4b.4 per one unit (component, quantity per, scrap %), small or standard.</summary>
    private List<(string Component, decimal Per, decimal Scrap)> Bom(string no)
    {
        var small = _run.Small;
        return no switch
        {
            "FRAME-120" => small ? [("TUBE-25", 4.4m, 2m), ("WIRE-08", 0.08m, 0m), ("PAINT-BLK", 0.35m, 3m)] : [("TUBE-25", 4.4m, 2m), ("WIRE-08", 0.08m, 0m), ("PAINT-BLK", 0.35m, 3m), ("CAP-25", 4m, 0m)],
            "FRAME-140" => small ? [("TUBE-25", 4.8m, 2m), ("WIRE-08", 0.09m, 0m), ("PAINT-BLK", 0.38m, 3m)] : [("TUBE-25", 4.8m, 2m), ("WIRE-08", 0.09m, 0m), ("PAINT-BLK", 0.38m, 3m), ("CAP-25", 4m, 0m)],
            "FRAME-160" => [("TUBE-30", 5.6m, 2m), ("WIRE-08", 0.11m, 0m), ("PAINT-GRY", 0.45m, 3m), ("CAP-30", 4m, 0m)],
            "DESK-120" => [("FRAME-120", 1m, 0m), ("BOARD-120", 1m, 0m), ("SCREW-M6", 0.1m, 0m), ("GLIDE-01", 4m, 0m), ("BOX-L", 1m, 0m)],
            "DESK-140" => [("FRAME-140", 1m, 0m), ("BOARD-140", 1m, 0m), ("SCREW-M6", 0.1m, 0m), ("GLIDE-01", 4m, 0m), ("BOX-L", 1m, 0m)],
            "DESK-160" => [("FRAME-160", 1m, 0m), ("BOARD-160", 1m, 0m), ("SCREW-M8", 0.1m, 0m), ("GLIDE-01", 4m, 0m), ("BOX-L", 1m, 0m)],
            "SHELF-080" => small
                ? [("TUBE-25", 3.2m, 2m), ("SHELF-PIN", 0.2m, 0m), ("PAINT-BLK", 0.6m, 3m), ("BOX-M", 1m, 0m)]
                : [("TUBE-25", 3.2m, 2m), ("SHEET-1", 6.5m, 1m), ("SHELF-PIN", 0.2m, 0m), ("PAINT-WHT", 0.6m, 3m), ("BOX-M", 1m, 0m), ("BRKT-01", 4m, 0m)],
            "SHELF-100" => [("TUBE-25", 3.8m, 2m), ("SHEET-1", 8.2m, 1m), ("SHELF-PIN", 0.2m, 0m), ("PAINT-WHT", 0.75m, 3m), ("BOX-M", 1m, 0m), ("FOOT-01", 4m, 0m)],
            "CAB-2" => small
                ? [("TUBE-25", 2.4m, 2m), ("HINGE-01", 4m, 0m), ("HANDLE-01", 2m, 0m), ("PAINT-BLK", 0.9m, 3m), ("BOX-L", 1m, 0m)]
                : [("SHEET-2", 14m, 1m), ("HINGE-01", 4m, 0m), ("HANDLE-01", 2m, 0m), ("LOCK-01", 1m, 0m), ("PAINT-GRY", 0.9m, 3m), ("BOX-L", 1m, 0m), ("GLUE-01", 0.05m, 0m)],
            "CAB-3" => [("SHEET-2", 19.5m, 1m), ("HINGE-01", 6m, 0m), ("HANDLE-01", 3m, 0m), ("LOCK-01", 1m, 0m), ("PAINT-GRY", 1.2m, 3m), ("BOX-L", 1m, 0m), ("CASTOR-01", 4m, 0m)],
            "MARM-1" => [("TUBE-40", 1.2m, 2m), ("CLAMP-01", 1m, 0m), ("SPRING-01", 1m, 0m), ("BOLT-M8", 0.1m, 0m), ("PAINT-BLK", 0.15m, 3m), ("BOX-S", 1m, 0m), ("TAPE-01", 1.5m, 0m)],
            "TABLE-080" => [("TUBE-30", 3.6m, 2m), ("SHEET-1", 4.0m, 1m), ("BOLT-M8", 0.1m, 0m), ("PAINT-BLK", 0.4m, 3m), ("FOOT-01", 4m, 0m), ("BOX-M", 1m, 0m), ("NUT-M8", 0.1m, 0m)],
            _ => [("SHEET-1", 2.8m, 1m), ("CABLE-01", 1m, 0m), ("PAINT-BLK", 0.2m, 3m), ("SCREW-M6", 0.1m, 0m), ("BOX-S", 1m, 0m), ("FOAM-01", 0.5m, 0m)],
        };
    }

    /// <summary>The routing of 4b.4: frames CUT, WELD, PAINT; desks ASSY; the rest all four. Setup 0.25–1.00 h, run 0.10–0.25 h.</summary>
    private static List<(string WorkCenter, decimal Setup, decimal Run, decimal Crew)> Routing(string no, DemoRandom random)
    {
        string[] centers = no.StartsWith("FRAME-", StringComparison.Ordinal) ? ["CUT", "WELD", "PAINT"]
            : no.StartsWith("DESK-", StringComparison.Ordinal) ? ["ASSY"]
            : ["CUT", "WELD", "PAINT", "ASSY"];
        return [.. centers.Select(wc => (
            wc,
            random.NextInt(5, 21) * 0.05m,
            random.NextInt(10, 26) / 100m,
            wc == "ASSY" && no.StartsWith("CAB-", StringComparison.Ordinal) ? 2m : 1m))];
    }

    /// <summary>The planned cost of a made item at Start, as the roll-up computes it near enough for its list price.</summary>
    private decimal StandardOf(MadeItem m)
    {
        var material = m.Lines.Sum(l => l.Per * (1 + (l.Scrap / 100m)) * (_madeByNo.TryGetValue(l.Component, out var sub) ? StandardOf(sub) : ComponentList.First(c => c.No == l.Component).Price));
        var conversion = m.Operations.Sum(o =>
        {
            var wc = WorkCenters.First(w => w.Code == o.WorkCenter);
            return ((o.Setup / 20m) + o.Run) * ((wc.Labour * o.Crew) + wc.Machine + wc.Overhead);
        });
        return Money(material + conversion);
    }

    /// <summary>A made item's planned demand per working day at Start: its popularity's share of the product order lines × the line mean.</summary>
    private decimal MadeDemand(MadeItem m)
    {
        if (m.IsFrame)
        {
            return _made.Where(p => p.Lines.Any(l => l.Component == m.No)).Sum(MadeDemand);
        }

        var products = _made.Where(p => !p.IsFrame).ToArray();
        var perDay = ProductQuota(_run.Start) / WorkingDaysIn(_run.Start) * LinesPerOrder;
        return perDay * m.Item!.Weight / products.Sum(p => p.Item!.Weight) * m.Item.MeanQuantity;
    }

    /// <summary>A component's standard demand per working day at Start: what the made items' demand takes of it, with scrap.</summary>
    private decimal ComponentDemand(Item component) =>
        _made.Sum(m => m.Lines.Where(l => l.Component == component.No).Sum(l => l.Per * (1 + (l.Scrap / 100m))) * MadeDemand(m));

    /// <summary>A sourcing version (4b.4): one per component and vendor at Start, and a new one every 1 January (M0).</summary>
    private sealed record Sourcing(Item Item, Party Vendor, DateOnly ValidFrom, decimal Price, int LeadTime);

    /// <summary>A made item: its BOM <c>V1</c>, routing <c>V1</c> and its item.</summary>
    private sealed class MadeItem(string no, List<(string Component, decimal Per, decimal Scrap)> lines, List<(string WorkCenter, decimal Setup, decimal Run, decimal Crew)> operations)
    {
        public string No { get; } = no;

        public bool IsFrame => No.StartsWith("FRAME-", StringComparison.Ordinal);

        public List<(string Component, decimal Per, decimal Scrap)> Lines { get; } = lines;

        public List<(string WorkCenter, decimal Setup, decimal Run, decimal Crew)> Operations { get; } = operations;

        public Item? Item { get; set; }

        /// <summary>Safety stock (4b.4): 0 for frames, 10–30 for products by popularity.</summary>
        public decimal SafetyStock => IsFrame ? 0m : Item!.Weight switch
        {
            1 => 10m,
            2 => 15m,
            3 => 20m,
            5 => 25m,
            _ => 30m,
        };
    }

    // ---------------------------------------------------------------- setup (4b.3)

    private protected override CompanySetup CompanySetupOf() => new(
        "manufacturing",
        "tn 12",
        "11415",
        "Apply the Estonian and EU packs, with the goods and products groups, their stock, order and production setup; pause the ECB rate import, the demo bank sets its own USD rates.",
        "Add the current account, the payment and calendar setup, and the US dollar with today's rate.",
        []);

    /// <summary>The warehouse <c>MAIN</c> with its bins (4.3) and the plant <c>PLANT</c>, without bins (4b.3 step 1); no shop.</summary>
    private protected override PlanDraft LocationsPlan() => Plan(
        "setup/locations",
        "setup",
        DemoActorRole.Owner,
        "setup",
        Module,
        "Set up the warehouse with its shelves, pallet places and returns bin, and the plant.",
        [new CreateLocation(G, Main, "Põhiladu", true, MainBins), new CreateLocation(G, Plant, "Tootmine", false, [])]);

    private protected override IReadOnlyList<string> OpeningLocations => [Main, Plant];

    /// <summary>4b.3 steps 3–6: work centers and overhead rules, BOMs and routings, standard cost, planning.</summary>
    private protected override IEnumerable<PlanDraft> MasterDataPlans()
    {
        var start = _run.Start;
        yield return Plan(
            "setup/work-centers",
            "setup",
            DemoActorRole.Owner,
            "setup",
            Module,
            "Set up the plant's work centers with their hourly rates and the overhead each absorbs per hour.",
            [
                .. WorkCenters.Select(w => (Command)new CreateWorkCenter(G, w.Code, w.Name, WorkCenterKind.Internal, Rates: [new WorkCenterRate(start, w.Labour, w.Machine)])),
                .. WorkCenters.Select(w => (Command)new SetOverheadRule(G, "OH-" + w.Code, start, OverheadBasis.WorkCenterHour, w.Overhead, "4400", w.Code, Description: $"Overhead of {w.Name}", Behaviour: OverheadBehaviour.Variable)),
            ]);

        var structures = new List<Command>();
        foreach (var m in _made)
        {
            structures.Add(new SaveBomVersion(G, m.No, "V1", start, [.. m.Lines.Select(l => new BomLine(l.Component, l.Per, l.Scrap, AbnormalTolerancePercent: 5m))], BomKind.Standard));
            structures.Add(new SaveRoutingVersion(G, m.No, "V1", start, [.. m.Operations.Select((o, i) => new RoutingOperation((i + 1) * 10, o.WorkCenter, null, o.Setup, o.Run, o.Crew, AbnormalTolerancePercent: 25m))], 20m));
            structures.Add(new CertifyBomVersion(G, m.No, "V1"));
            structures.Add(new CertifyRoutingVersion(G, m.No, "V1"));
        }

        yield return Plan("setup/structures", "setup", DemoActorRole.Owner, "setup", Module, "Enter the bills of materials and routings of what we make, frames first, and certify them.", structures);

        yield return Plan(
            "setup/standard-cost",
            "setup",
            DemoActorRole.Owner,
            "setup",
            Module,
            $"Set the {start.Year} standard costs: the components at their purchase price, the products rolled up, and activate them.",
            [.. StandardCostCommands(start.Year, start, start)]);

        yield return Plan(
            "setup/planning",
            "setup",
            DemoActorRole.Owner,
            "setup",
            Module,
            "Set the planning parameters of the plant and where each component is bought.",
            [
                .. _made.Select(m => (Command)new SetItemPlanningParameters(G, m.No, Plant, PlanningReplenishment.Production, m.IsFrame ? 2 : 3, m.SafetyStock, 20m, 10m)),
                .. _components.Select(c => (Command)new SetItemPlanningParameters(G, c.No, Plant, PlanningReplenishment.Purchase, LeadTimeOf(c), c.Method == CostingMethod.Fifo ? Math.Ceiling(ComponentDemand(c) * 10m) : 0m)),
                .. _sourcing.Select(s => (Command)new SetSourcing(G, s.Item.No, s.Vendor.Id, s.ValidFrom, s.Price, "EUR", s.LeadTime, ComponentMinimumQuantity(s.Item), s.Item.Pack)),
            ]);
    }

    /// <summary>
    /// The standard cost version of a year (4b.3 step 5, M0): <c>STD-{year}</c> effective <paramref name="effective"/>, every
    /// component's planned material its lowest current sourcing price, every product rolled up (the frames with them), every
    /// made item activated on <paramref name="activation"/>.
    /// </summary>
    private IEnumerable<Command> StandardCostCommands(int year, DateOnly effective, DateOnly activation)
    {
        var code = string.Create(CultureInfo.InvariantCulture, $"STD-{year}");
        yield return new CreateCostVersion(G, code, string.Create(CultureInfo.InvariantCulture, $"Standard cost {year}"), effective);
        foreach (var c in _components.OrderBy(c => c.No, StringComparer.Ordinal))
        {
            yield return new SetStandardCost(G, code, c.No, new CostElements(Material: CurrentPrices(c).Min(s => s.Price)));
        }

        yield return new RollUpStandardCost(G, code, [.. _made.Where(m => !m.IsFrame).Select(m => m.No)]);
        foreach (var m in _made)
        {
            yield return new ActivateStandardCost(G, m.No, code, activation);
        }
    }

    /// <summary>A component's latest sourcing version per vendor.</summary>
    private IEnumerable<Sourcing> CurrentPrices(Item component) =>
        _sourcing.Where(s => s.Item == component).GroupBy(s => s.Vendor).Select(g => g.OrderBy(s => s.ValidFrom).Last());
}
