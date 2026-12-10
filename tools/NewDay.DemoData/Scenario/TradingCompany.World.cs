using System.Globalization;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Inventory;

namespace NewDay.DemoData;

/// <summary>
/// The world of <c>trading-company@1</c> (docs/specs/demo-data.md 4): items, parties, people and what is open. It is
/// decided from the seed before the first plan and changed only by <see cref="CompanyPlanner.Apply"/> from the kernel's
/// results, in engine order.
/// </summary>
internal partial class TradingCompany
{
    private protected const string Main = "MAIN";
    private protected const string Shop = "SHOP";
    private protected const string Goods = "GOODS";
    private protected const string StockLane = "stock";
    private protected const string GoodsKind = "goods";

    /// <summary>The kind of the component vendors a scenario that makes things adds (D3, 4b.4); never an expense vendor.</summary>
    private protected const string ComponentsKind = "components";
    private protected const string OpeningOffset = "2900";
    private protected const decimal OpeningBank = 250_000m;
    private protected const decimal ShareCapital = 25_000m;

    /// <summary>The planned lines per order: the mean of <c>Choose(30, 25, 20, 12, 8, 5)</c> for 1–6 lines (4.5 T4).</summary>
    private protected const decimal LinesPerOrder = 2.58m;

    /// <summary>The share of orders that are <c>SHOP</c> pick-ups (4.5 T4).</summary>
    private protected const int ShopShare = 10;

    /// <summary>The fixed assets of the opening balance (4.3): cost, accumulated depreciation and useful life.</summary>
    private protected static readonly (string Name, decimal Cost, decimal Depreciated, int Months)[] OpeningAssets =
    [
        ("Warehouse racks", 24_000m, 6_000m, 120),
        ("Forklift", 18_000m, 7_200m, 60),
        ("IT equipment", 12_000m, 4_000m, 36),
    ];

    /// <summary>The roles of 4.4: code, Estonian name and gross salary band.</summary>
    private protected static readonly (string Code, string Name, decimal GrossMin, decimal GrossMax)[] ResourceRoles =
    [
        ("DIRECTOR", "Juhataja", 5_500m, 6_500m),
        ("SALES", "Müügijuht", 2_600m, 3_400m),
        ("BUYER", "Ostujuht", 2_600m, 3_200m),
        ("WAREHOUSE", "Laotöötaja", 1_700m, 2_100m),
        ("SHOP", "Klienditeenindaja", 1_600m, 1_900m),
        ("OFFICE", "Kontor ja finants", 2_000m, 2_800m),
    ];

    /// <summary>The groups of 4.7: prefix, items (standard, small), unit, cost band, method, pack and line quantity band.</summary>
    private protected static readonly (string Prefix, int Standard, int Small, string Unit, decimal MinCost, decimal MaxCost, CostingMethod Method, int Pack, int MinQuantity, int MaxQuantity)[] Groups =
    [
        ("CBL", 40, 8, "PCS", 1.20m, 9.00m, CostingMethod.Average, 10, 10, 20),
        ("PER", 35, 7, "PCS", 6.00m, 45.00m, CostingMethod.Average, 5, 2, 8),
        ("STO", 20, 4, "PCS", 8.00m, 95.00m, CostingMethod.Fifo, 5, 2, 8),
        ("OFF", 30, 6, "BOX", 2.50m, 40.00m, CostingMethod.Average, 10, 10, 20),
        ("CON", 10, 2, "PCS", 4.00m, 80.00m, CostingMethod.Fifo, 10, 5, 15),
        ("DSP", 15, 3, "PCS", 70.00m, 320.00m, CostingMethod.Average, 1, 1, 3),
    ];

    private protected static readonly string[] MainBins =
        [.. Enumerable.Range(1, 24).Select(i => $"A-{i:D2}"), .. Enumerable.Range(1, 6).Select(i => $"B-{i:D2}"), StockModel.ReturnsBin];

    private protected static readonly string[] Trades =
        ["Ehitus", "Logistika", "Tarkvara", "Kaubandus", "Energia", "Meedia", "Disain", "Tootmine", "Kinnisvara", "Haldus", "Transport", "Puit", "Tehnika", "Teenused", "Kool", "Agro"];

    private protected readonly StockModel _model;
    private protected readonly string _peopleModule;
    private protected readonly List<Person> _people = [];
    private protected readonly List<Item> _items = [];
    private protected readonly Dictionary<string, Item> _itemByNo = new(StringComparer.Ordinal);
    private protected readonly HashSet<string> _customerNames = new(StringComparer.Ordinal);

    /// <summary>Builds the world of 4.3–4.6 from the run's fake-data stream.</summary>
    /// <remarks>
    /// Calls the virtual members <see cref="Roles"/>, <see cref="StartRoles"/>, <see cref="HiresAndLeavers"/>,
    /// <see cref="MoreVendors"/> and <see cref="BuildItems"/>: an override runs before the subclass's constructor body, so
    /// it may use only the run, this class's state and the subclass's field initializers.
    /// </remarks>
    public TradingCompany(DemoRun run, IReadOnlyList<string> modules, StockModel model)
        : base(run, run.Random("trading", "fake"), OpeningBank)
    {
        _model = model;
        _peopleModule = modules.FirstOrDefault(m => m.StartsWith("people@", StringComparison.Ordinal)) ?? ProjectsCompanyModules.People;
        BackOrderDay = WorkingDayOfMonth(run.Start.AddMonths(1), 1);
        BuildPeople();
        BuildCustomers();
        BuildVendors();
        BuildItems();
        BuildRates();
    }

    /// <summary>The forced back order's day (4.10): the first working day of Start's second month.</summary>
    private protected DateOnly BackOrderDay { get; }

    private protected Guid Id(string key) => _run.Id(ProjectsCompanyModules.Trading, key);

    // ---------------------------------------------------------------- volumes (4.9)

    /// <summary>The month's order quota before rounding: k × 1.10^(i/12) × s(m) (4.9); the quota of the orders <see cref="Demand"/> plans for.</summary>
    private protected virtual decimal MonthQuota(DateOnly month) => Quota(month, _run.Small ? 20 : 230);

    /// <summary>k × 1.10^(i/12) × s(m) (4.9), i the month's index from Start's.</summary>
    private protected decimal Quota(DateOnly month, int k)
    {
        var i = ((month.Year - _run.Start.Year) * 12) + month.Month - _run.Start.Month;
        var season = Season(month);
        return (decimal)(k * Math.Pow(1.10, i / 12.0) * season);
    }

    /// <summary>The season s(m) of 4.9.</summary>
    private protected virtual double Season(DateOnly month) => month.Month switch
    {
        11 or 12 => 1.4,
        6 or 7 or 8 => 0.8,
        _ => 1.0,
    };

    /// <summary>The orders of a month (4.9): its quota rounded; in Today's month pro rata to the working days up to Today.</summary>
    private protected int MonthOrders(DateOnly month) => MonthOrders(month, MonthQuota);

    /// <summary>The orders of a month by <paramref name="quotaOf"/>: its quota rounded; in Today's month pro rata to the working days up to Today.</summary>
    private protected int MonthOrders(DateOnly month, Func<DateOnly, decimal> quotaOf)
    {
        var quota = quotaOf(month);
        if (MonthStart(month) == MonthStart(_run.Today))
        {
            var upTo = 0;
            for (var d = MonthStart(month); d <= _run.Today; d = d.AddDays(1))
            {
                upTo += IsWorkingDay(d) ? 1 : 0;
            }

            quota = quota * upTo / WorkingDaysIn(month);
        }

        return (int)Math.Round(quota, MidpointRounding.AwayFromZero);
    }

    /// <summary>The day's orders: the month's spread evenly over its working days (up to Today in Today's month).</summary>
    private protected int DayOrders(DateOnly day) => DayOrders(day, MonthQuota);

    /// <summary>The day's orders by <paramref name="quotaOf"/>: the month's spread evenly over its working days.</summary>
    private protected int DayOrders(DateOnly day, Func<DateOnly, decimal> quotaOf)
    {
        var days = new List<DateOnly>();
        for (var d = MonthStart(day); d <= MonthEnd(day) && d <= _run.Today; d = d.AddDays(1))
        {
            if (IsWorkingDay(d))
            {
                days.Add(d);
            }
        }

        var j = days.IndexOf(day);
        if (j < 0)
        {
            return 0;
        }

        var total = MonthOrders(day, quotaOf);
        return (((j + 1) * total) / days.Count) - ((j * total) / days.Count);
    }

    /// <summary>
    /// An item's planned demand per working day (4.6): its popularity's share of the month's orders at <c>MAIN</c> (and of the
    /// <c>SHOP</c> pick-ups for a <c>SHOP</c> item) × the planned lines an order × its band's mean quantity. Never a read.
    /// </summary>
    private protected decimal Demand(Item item, DateOnly day, bool main = true, bool shop = true)
    {
        var perDay = MonthQuota(day) / WorkingDaysIn(day) * LinesPerOrder * item.MeanQuantity;
        var r = 0m;
        if (main)
        {
            r += perDay * (100 - ShopPercent) / 100m * item.Weight / SoldWith(item).Sum(i => i.Weight);
        }

        if (shop && item.Shop)
        {
            r += perDay * ShopPercent / 100m * item.Weight / _items.Where(i => i.Shop).Sum(i => i.Weight);
        }

        return r;
    }

    /// <summary>
    /// An item's reorder point at <c>MAIN</c> (4.6): r × (the vendor's lead time + 5 working days), plus one order line of the
    /// band's largest quantity. The spec's point alone is below a single order line for most items in the small scale, where
    /// an item's daily demand is a fraction of one line, so nearly every second order would ship in parts (deviation, PR).
    /// </summary>
    private protected decimal ReorderPoint(Item item, DateOnly day) => (Demand(item, day) * (item.Vendor!.LeadTime + 5)) + item.MaxQuantity;

    /// <summary>The share of the orders that are <c>SHOP</c> pick-ups, in percent (4.5 T4).</summary>
    private protected virtual int ShopPercent => ShopShare;

    /// <summary>The items an order of <paramref name="item"/>'s kind draws from, whose popularity its share is of (4.6).</summary>
    private protected virtual IEnumerable<Item> SoldWith(Item item) => _items;

    /// <summary>The fixed assets of the opening balance (4.3).</summary>
    private protected virtual IReadOnlyList<(string Name, decimal Cost, decimal Depreciated, int Months)> Assets => OpeningAssets;

    /// <summary>What the depreciation of <see cref="Assets"/> is of, for the opening plan's reason.</summary>
    private protected virtual string AssetsText => "the racks, the forklift and the IT equipment";

    /// <summary>The roles of the people (4.4): code, Estonian name and gross salary band.</summary>
    private protected virtual IReadOnlyList<(string Code, string Name, decimal GrossMin, decimal GrossMax)> Roles => ResourceRoles;

    /// <summary>The roles of the people at Start (4.4), in order.</summary>
    private protected virtual IReadOnlyList<string> StartRoles => _run.Small
        ? ["DIRECTOR", "SALES", "BUYER", "WAREHOUSE", "WAREHOUSE", "OFFICE"]
        : ["DIRECTOR", "SALES", "SALES", "SALES", "BUYER", "WAREHOUSE", "WAREHOUSE", "WAREHOUSE", "WAREHOUSE", "WAREHOUSE", "SHOP", "OFFICE", "OFFICE"];

    /// <summary>
    /// The hires and leavers of the standard scale (4.4): the second salesperson in month n/3 (the fourth), the second
    /// buyer in month 2n/3; one warehouse worker leaves in month n/2 and is replaced the same month.
    /// </summary>
    private protected virtual void HiresAndLeavers(Func<string, DateOnly, Person> make)
    {
        var start = _run.Start;
        var n = _run.Options.Months;
        make("SALES", WorkingDayOfMonth(start.AddMonths(n / 3), 1));
        make("BUYER", WorkingDayOfMonth(start.AddMonths(2 * n / 3), 1));
        var leaver = _people.First(p => p.Role == "WAREHOUSE");
        leaver.To = WorkingDayOfMonth(start.AddMonths(n / 2), 10);
        make("WAREHOUSE", NextWorkingDay(leaver.To.Value.AddDays(1)));
    }

    /// <summary>Vendors a scenario adds after <c>trading@1</c>'s (D3's component vendors), given the next name word; none here.</summary>
    private protected virtual IEnumerable<(string Name, string Country, string Kind, DateOnly? From)> MoreVendors(Func<string> word) => [];

    // ---------------------------------------------------------------- the world

    private protected void BuildPeople()
    {
        var random = _run.Random("trading", "people");
        var names = new HashSet<string>(StringComparer.Ordinal);
        string Unique()
        {
            while (true)
            {
                var name = PersonName(random);
                if (names.Add(name))
                {
                    return name;
                }
            }
        }

        Person Make(string role, DateOnly from)
        {
            var r = Roles.Single(x => x.Code == role);
            var gross = Math.Round(r.GrossMin + ((r.GrossMax - r.GrossMin) * random.NextInt(101) / 100m), 0);
            var no = _people.Count + 1;
            var person = new Person(no, Id($"resource/{no}"), Unique(), role, gross, Money(gross * 1.338m / 168m), from);
            _people.Add(person);
            return person;
        }

        foreach (var role in StartRoles)
        {
            Make(role, _run.Start);
        }

        if (!_run.Small)
        {
            HiresAndLeavers(Make);
        }
    }

    private protected Party NewCustomer(int index, string country, DemoRandom random, List<string> words, ref int word)
    {
        var trade = Trades[(int)random.NextInt(Trades.Length)];
        var name = country switch
        {
            "FI" => $"{words[word++ % words.Count]} {trade} Oy",
            "SE" => $"{words[word++ % words.Count]} {trade} AB",
            "LV" => $"SIA {words[word++ % words.Count]} {trade}",
            _ => $"{words[word++ % words.Count]} {trade} OÜ",
        };
        while (!_customerNames.Add(name))
        {
            name = name.Replace(" OÜ", " Grupp OÜ", StringComparison.Ordinal).Replace(" Oy", " Group Oy", StringComparison.Ordinal)
                .Replace(" AB", " Grupp AB", StringComparison.Ordinal) + (name.StartsWith("SIA ", StringComparison.Ordinal) ? " Grupa" : string.Empty);
        }

        return new Party(index, Id($"customer/{index}"), name, country)
        {
            Iban = _fake.Iban(),
            Payer = random.Choose(70, 25, 5),
            Weight = new[] { 1, 2, 4, 8 }[random.Choose(40, 30, 20, 10)],
            Contact = PersonName(random),
            CompanyContact = Id($"contact/customer/{index}"),
        };
    }

    private protected void BuildCustomers()
    {
        var random = _run.Random("trading", "customers");
        var words = DemoNameLists.CompanyWords.ToList();
        random.Shuffle(words);
        var word = 0;
        string[] countries = ["EE", "FI", "LV", "SE"];
        var atStart = _run.Small ? 12 : 50;
        var perMonth = _run.Small ? 1 : 2;
        for (var i = 0; i < atStart; i++)
        {
            _customers.Add(NewCustomer(i, countries[random.Choose(70, 12, 8, 10)], random, words, ref word));
        }

        if (!_customers.Any(c => c.Eu))
        {
            // 4.8, small: at least one EU customer, so the EU sales list is filed.
            var c = _customers[1];
            _customers[1] = NewCustomer(1, "FI", random, words, ref word);
            _customerNames.Remove(c.Name);
        }

        for (var m = 0; m < _run.Options.Months; m++)
        {
            for (var k = 0; k < perMonth; k++)
            {
                var c = NewCustomer(_customers.Count, countries[random.Choose(70, 12, 8, 10)], random, words, ref word);
                c.FromMonth = _run.Start.AddMonths(m);
                _customers.Add(c);
            }
        }

        // Every payer profile of 3.5 is there.
        _customers[0].Payer = 0;
        _customers[3].Payer = 1;
        _customers[4].Payer = 2;
    }

    private protected void BuildVendors()
    {
        var random = _run.Random("trading", "vendors");
        var words = DemoNameLists.CompanyWords.ToList();
        random.Shuffle(words);
        var w = 0;
        string Goods(string country) => country switch
        {
            "FI" => $"{words[w++]} Tukku Oy",
            "SE" => $"{words[w++]} Grossist AB",
            "LV" => $"SIA {words[w++]} Distribūcija",
            "US" => $"{new[] { "Northwind", "Bluepeak", "Redwood", "Lakeside" }[w++ % 4]} Supply Inc",
            _ => $"{words[w++]} Hulgimüük OÜ",
        };

        var list = new List<(string Name, string Country, string Kind, DateOnly? From)>();
        string[] goods = _run.Small ? ["EE", "EE", "SE", "US"] : ["EE", "EE", "EE", "EE", "EE", "FI", "FI", "LV", "SE", "SE", "US", "US"];
        list.AddRange(goods.Select(c => (Goods(c), c, GoodsKind, (DateOnly?)null)));
        if (!_run.Small)
        {
            foreach (var (month, country) in new[] { (5, "EE"), (11, "SE"), (17, "EE"), (23, "FI") }.Where(x => x.Item1 < _run.Options.Months))
            {
                list.Add((Goods(country), country, GoodsKind, _run.Start.AddMonths(month)));
            }
        }

        list.Add(($"{words[w++]} Kinnisvara OÜ", "EE", "rent", null));
        list.Add(($"{words[w++]} Energia AS", "EE", "power", null));
        list.Add(($"{words[w++]} Telekom AS", "EE", "telecom", null));
        list.Add(($"{words[w++]} Raamatupidamine OÜ", "EE", "accounting", null));
        list.Add(($"{words[w++]} Transport OÜ", "EE", "freight", null));
        list.Add(($"{words[w++]} Software Oy", "FI", "software-eu", null));
        if (!_run.Small)
        {
            list.Add(($"{words[w++]} Advokaadibüroo OÜ", "EE", "legal", null));
            list.Add(($"{words[w++]} Kindlustus AS", "EE", "insurance", null));
            list.Add(($"{words[w++]} Jäätmed OÜ", "EE", "waste", null));
            list.Add(($"{words[w++]} Commerce AB", "SE", "software-se", null));
            list.Add(($"{words[w++]} Tarkvara OÜ", "EE", "software-ee", null));
            list.Add(("Shipwise Labels Inc", "US", "software-us", null));
        }

        // A subclass's vendors may outrun the word list (D3's standard scale needs 37 of 31): the words wrap, with another suffix.
        list.AddRange(MoreVendors(() => words[w++ % words.Count]));

        for (var i = 0; i < list.Count; i++)
        {
            var (name, country, kind, from) = list[i];
            _vendors.Add(new Party(i, Id($"vendor/{i}"), name, country)
            {
                Iban = _fake.Iban(),
                Kind = kind,
                Contact = PersonName(random),
                CallbackPhone = _fake.Phone(),
                FromMonth = from,
                LeadTime = kind != GoodsKind ? 0 : country switch
                {
                    "EE" => (int)random.NextInt(2, 5),
                    "US" => (int)random.NextInt(15, 26),
                    _ => (int)random.NextInt(4, 9),
                },
            });
        }
    }

    /// <summary>The items of 4.7 with their vendors, bins and opening quantities.</summary>
    private protected virtual void BuildItems()
    {
        var random = _run.Random("trading", "items");
        var descriptions = DemoNameLists.TradeItems
            .Select(l => l.Split('|', 2))
            .GroupBy(p => p[0], StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.Select(p => p[1]).ToArray(), StringComparer.Ordinal);
        var goodsVendors = _vendors.Where(v => v.Kind == GoodsKind && v.FromMonth is null).ToArray();
        // DTE41: FIFO items are bought in EUR only, so every FIFO price difference is one the run chose (no exchange-rate
        // difference); the small scale has no Latvian vendor and takes its Swedish one.
        var latvian = goodsVendors.Where(v => v.Country == "LV").ToArray();
        var consumables = latvian.Length > 0 ? latvian : goodsVendors.Where(v => v.Country == "SE").ToArray();
        foreach (var g in Groups)
        {
            var size = _run.Small ? g.Small : g.Standard;
            var none = size / 10;
            var vendors = g.Prefix switch
            {
                "CBL" or "OFF" => goodsVendors.Where(v => v.Country == "EE").ToArray(),
                "PER" or "STO" => goodsVendors.Where(v => v.Country is "FI" or "SE").ToArray(),
                "CON" => consumables,
                _ => goodsVendors.Where(v => v.Country == "US").ToArray(),
            };
            for (var i = 1; i <= size; i++)
            {
                var cost = random.NextInt((long)(g.MinCost * 100), (long)(g.MaxCost * 100) + 1) / 100m;
                var markup = random.NextInt(135, 181);
                var tracking = g.Prefix switch
                {
                    "CON" => ItemTracking.Lot,
                    "OFF" when i <= (_run.Small ? 1 : 5) => ItemTracking.Lot,
                    "DSP" when i <= (_run.Small ? 2 : 8) => ItemTracking.Serial,
                    _ => ItemTracking.None,
                };
                var texts = descriptions[g.Prefix];
                var item = new Item(string.Create(CultureInfo.InvariantCulture, $"{g.Prefix}-{i:D3}"), g.Prefix, texts[(i - 1) % texts.Length])
                {
                    Unit = g.Unit,
                    Method = g.Method,
                    Tracking = tracking,
                    Expiry = g.Prefix == "CON",
                    Pack = g.Pack,
                    MinQuantity = g.MinQuantity,
                    MaxQuantity = g.MaxQuantity,
                    Cost = cost,
                    List = Math.Round(cost * markup / 100m, 1, MidpointRounding.AwayFromZero) - 0.01m,
                    Weight = new[] { 1, 2, 3, 5, 8 }[random.Choose(30, 30, 20, 12, 8)],
                    Shop = g.Prefix is "CBL" or "PER" or "OFF" && i % 4 == 0,
                    Opening = i <= size - none,
                    ShelfLife = g.Prefix == "CON" ? (int)random.NextInt(540, 1096) : 0,
                    Vendor = vendors[(i - 1) % vendors.Length],
                };
                _items.Add(item);
                _itemByNo[item.No] = item;
                if (item.Method == CostingMethod.Fifo)
                {
                    _model.TrackFifo(item.No);
                }
            }
        }

        AssignHomeBins(_items);

        // Opening quantities (4.3): 30–60 working days of planned demand at MAIN, 7–14 at SHOP; an item of a US vendor its
        // reorder point plus 5 working days. CON stock comes in two equal lots.
        var opening = _run.Random("trading", "opening");
        foreach (var item in _items)
        {
            var r = Demand(item, _run.Start);
            var mainDays = opening.NextInt(30, 61);
            var shopDays = opening.NextInt(7, 15);
            if (!item.Opening)
            {
                continue;
            }

            var main = item.Vendor!.Country == "US" ? ReorderPoint(item, _run.Start) + (10m * r) : (r * mainDays) + item.MaxQuantity;
            item.OpeningMain = Math.Max(item.Expiry ? 2m : 1m, Math.Ceiling(main));
            if (item.Expiry && item.OpeningMain % 2 != 0)
            {
                item.OpeningMain++;
            }

            item.OpeningShop = item.Shop ? Math.Max(1m, Math.Ceiling(Demand(item, _run.Start, main: false) * shopDays)) : 0m;
        }
    }

    /// <summary>Home bins (4.6, DTE6): in item number order, a unit cost of EUR 50 or more takes a B bin, else an A bin, shared.</summary>
    private protected static void AssignHomeBins(IEnumerable<Item> items)
    {
        var a = 0;
        var b = 0;
        foreach (var item in items.OrderBy(i => i.No, StringComparer.Ordinal))
        {
            item.HomeBin = item.Cost >= 50m ? $"B-{(b++ % 6) + 1:D2}" : $"A-{(a++ % 24) + 1:D2}";
        }
    }

    // ---------------------------------------------------------------- prices (4.7)

    /// <summary>An item's cost (the vendor's EUR price) on a day: +3 % every January, −2 % to +2 % at the start of each other quarter.</summary>
    private protected decimal CostOn(Item item, DateOnly day)
    {
        var cost = item.Cost;
        for (var q = MonthStart(_run.Start).AddMonths(1); q <= day; q = q.AddMonths(1))
        {
            if (q.Month == 1)
            {
                cost = Money(cost * 1.03m);
            }
            else if (q.Month is 4 or 7 or 10)
            {
                var move = _run.Random("trading", $"price/{item.No}/{q:yyyy-MM}").NextInt(-2, 3);
                cost = Money(cost * (100 + move) / 100m);
            }
        }

        return cost;
    }

    /// <summary>The vendor's price of an item on a day, in the vendor's currency (USD: EUR ÷ 0.92 × 1.05).</summary>
    private protected decimal VendorPrice(Item item, DateOnly day)
    {
        var eur = CostOn(item, day);
        return item.Vendor!.Country == "US" ? Money(eur / 0.92m * 1.05m) : eur;
    }

    /// <summary>An item's list price on a day: +3 % every January, rounded to EUR 0.10 less 0.01.</summary>
    private protected decimal ListOn(Item item, DateOnly day)
    {
        var list = item.List;
        for (var y = _run.Start.Year + 1; new DateOnly(y, 1, 1) <= day; y++)
        {
            list = Math.Round(list * 1.03m, 1, MidpointRounding.AwayFromZero) - 0.01m;
        }

        return list;
    }

    /// <summary>The <c>SHOP</c> price (DTE9): list × 1.10, rounded to cents, midpoint away from zero.</summary>
    private protected static decimal ShopPrice(decimal list) => Math.Round(list * 1.10m, 2, MidpointRounding.AwayFromZero);

    // ---------------------------------------------------------------- types

    private protected sealed class Person(int no, Guid id, string name, string role, decimal gross, decimal cost, DateOnly from)
    {
        public int No { get; } = no;

        public Guid Id { get; } = id;

        public string Name { get; } = name;

        public string Role { get; } = role;

        public decimal Gross { get; } = gross;

        public decimal Cost { get; } = cost;

        public DateOnly From { get; } = from;

        public DateOnly? To { get; set; }

        public bool ActiveOn(DateOnly day) => From <= day && (To is null || day <= To);
    }

    private protected sealed class Item(string no, string prefix, string description)
    {
        public string No { get; } = no;

        public string Prefix { get; } = prefix;

        public string Description { get; } = description;

        public string Unit { get; init; } = "PCS";

        /// <summary>The product posting group: <c>GOODS</c>, or <c>PRODUCTS</c> for a made item (4b.4).</summary>
        public string Group { get; init; } = Goods;

        /// <summary>The location its opening stock and (for a made item or component) its planning are at.</summary>
        public string Location { get; init; } = Main;

        /// <summary>A made item (standard cost, 4b.4): its opening stock is valued by its standard, with no unit cost.</summary>
        public bool Made { get; init; }

        /// <summary>The unit cost of its opening stock: null for a made item, else <see cref="Cost"/> or the cost it was bought at.</summary>
        public decimal? OpeningCost => Made ? null : BoughtAt ?? Cost;

        /// <summary>What the opening stock was bought at, when not <see cref="Cost"/> (D3's components, bought the year before).</summary>
        public decimal? BoughtAt { get; init; }

        public CostingMethod Method { get; init; }

        public ItemTracking Tracking { get; init; }

        /// <summary>A lot item whose lots expire (<c>CON</c>).</summary>
        public bool Expiry { get; init; }

        public int Pack { get; init; } = 1;

        public int MinQuantity { get; init; }

        public int MaxQuantity { get; init; }

        public decimal MeanQuantity => (MinQuantity + MaxQuantity) / 2m;

        /// <summary>The unit cost at Start (EUR).</summary>
        public decimal Cost { get; init; }

        /// <summary>The list price at Start.</summary>
        public decimal List { get; init; }

        public int Weight { get; init; }

        public bool Shop { get; init; }

        /// <summary>Has opening stock (4.3, DTE5).</summary>
        public bool Opening { get; init; }

        public int ShelfLife { get; init; }

        public Party? Vendor { get; init; }

        public string HomeBin { get; set; } = string.Empty;

        public decimal OpeningMain { get; set; }

        public decimal OpeningShop { get; set; }

        private int _serial;

        /// <summary>The next serials, <c>{itemNo}-{nnnnnn}</c>, ascending per item across all receipts (4.7).</summary>
        public IReadOnlyList<string> TakeSerials(int count) =>
            [.. Enumerable.Range(0, count).Select(_ => string.Create(CultureInfo.InvariantCulture, $"{No}-{++_serial:D6}"))];
    }
}
