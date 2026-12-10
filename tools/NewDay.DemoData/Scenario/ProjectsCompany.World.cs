using System.Globalization;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Projects;

namespace NewDay.DemoData;

/// <summary>
/// The world of <c>projects-company@1</c> (docs/specs/demo-data.md 3): who works there, for whom, what is open. It is
/// decided from the seed before the first plan and changed only by <see cref="CompanyPlanner.Apply"/> from the
/// kernel's results, after each stage's barrier, in engine order.
/// </summary>
internal sealed partial class ProjectsCompany
{
    private const int PeopleLanes = 4;
    private const string Internal = "INTERNAL";
    private const decimal OpeningBank = 180_000m;

    private static readonly (string Role, decimal GrossMin, decimal GrossMax, decimal PriceMin, decimal PriceMax, int Billable)[] Roles =
    [
        ("Partner", 6_500m, 8_000m, 120m, 150m, 50),
        ("Project manager", 4_000m, 5_000m, 90m, 110m, 60),
        ("Senior consultant", 3_800m, 4_800m, 85m, 105m, 75),
        ("Consultant", 2_600m, 3_400m, 65m, 80m, 80),
        ("Junior consultant", 1_900m, 2_400m, 45m, 55m, 70),
    ];

    private static readonly decimal[] Season = [0.95m, 1.00m, 1.05m, 1.00m, 1.00m, 0.90m, 0.55m, 0.85m, 1.05m, 1.10m, 1.10m, 0.80m];

    private static readonly string[] Trades =
        ["Ehitus", "Logistika", "Tarkvara", "Kaubandus", "Energia", "Meedia", "Disain", "Tootmine", "Kinnisvara", "Toit", "Transport", "Puit", "Tehnika", "Teenused", "Haldus", "Agro"];

    private readonly List<Person> _people = [];
    private readonly List<ProjectInfo> _projects = [];
    private readonly List<RetainerInfo> _retainers = [];
    private readonly List<Opportunity> _opportunities = [];
    private readonly Dictionary<Guid, EntryInfo> _entries = [];
    private readonly Dictionary<string, SalesDoc> _sales = new(StringComparer.Ordinal);
    private readonly Dictionary<string, Party> _customerByName = new(StringComparer.Ordinal);
    private readonly SortedDictionary<DateOnly, (DateOnly Day, bool Story)> _disputes = [];
    private readonly Dictionary<DateOnly, string> _disputed = [];
    private string? _creditMemo;
    private DateOnly? _lastApproval;
    private int _startProjects;

    /// <summary>The run's version of the projects block, e.g. <c>projects@2</c>; also the module of the ids.</summary>
    private readonly string _projectsModule;

    /// <summary>The run's version of the people block.</summary>
    private readonly string _peopleModule;

    /// <summary>#508 (people@2, projects@2): the six resource roles and the name override of one project.</summary>
    private readonly bool _roles;

    public ProjectsCompany(DemoRun run, IReadOnlyList<string> modules)
        : base(run, run.Random("crm", "fake"), OpeningBank)
    {
        _projectsModule = modules.FirstOrDefault(m => m.StartsWith("projects@", StringComparison.Ordinal)) ?? ProjectsCompanyModules.Projects;
        _peopleModule = modules.FirstOrDefault(m => m.StartsWith("people@", StringComparison.Ordinal)) ?? ProjectsCompanyModules.People;
        _roles = _peopleModule != ProjectsCompanyModules.People1;
        // 3.6: the disputed invoice of the run's second month; then (standard) one small credit-memo cycle every second
        // month, each on the 15th of the month after the invoice, while both months are open.
        for (var m = 1; m < run.Options.Months; m += m == 1 ? 1 : 2)
        {
            var next = run.Start.AddMonths(m + 1);
            var day = NextWorkingDay(new DateOnly(next.Year, next.Month, 15));
            if (day >= run.Today || (run.Small && m > 1))
            {
                break;
            }

            _disputes[MonthEnd(run.Start.AddMonths(m))] = (day, m == 1);
        }

        if (run.Small)
        {
            BuildPeople();
            BuildCustomers();
            BuildVendors();
            BuildProjects();
        }
        else
        {
            BuildStandardPeople();
            BuildStandardCustomers();
            BuildStandardVendors();
            BuildStandardProjects();
        }

        _startProjects = _projects.Count;
        if (run.Small)
        {
            BuildOpportunities();
        }
        else
        {
            BuildStandardOpportunities();
        }

        BuildRates();
    }

    private Guid Id(string key) => _run.Id(_projectsModule, key);

    private void BuildPeople()
    {
        var random = _run.Random("projects", "people");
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

        Person Make(int no, int role, DateOnly from)
        {
            var r = Roles[role];
            var gross = Math.Round(r.GrossMin + ((r.GrossMax - r.GrossMin) * random.NextInt(101) / 100m), 0);
            var price = Math.Round(r.PriceMin + ((r.PriceMax - r.PriceMin) * random.NextInt(101) / 100m), 0);
            var cost = Money(gross * 1.338m / 168m);
            return new Person(no, Id($"resource/{no}"), Unique(), r.Role, gross, cost, price, r.Billable, from);
        }

        for (var i = 0; i < Roles.Length; i++)
        {
            _people.Add(Make(i + 1, i, _run.Start));
        }

        // One hire, a consultant, on the first working day of the run's second month.
        _people.Add(Make(Roles.Length + 1, 3, WorkingDayOfMonth(_run.Start.AddMonths(1), 1)));
    }

    private Party NewCustomer(int index, string country, DemoRandom random, List<string> words, ref int word)
    {
        var name = country switch
        {
            "FI" => $"{words[word++ % words.Count]} {Trades[(int)random.NextInt(Trades.Length)]} Oy",
            "SE" => $"{words[word++ % words.Count]} {Trades[(int)random.NextInt(Trades.Length)]} AB",
            "LV" => $"SIA {words[word++ % words.Count]} {Trades[(int)random.NextInt(Trades.Length)]}",
            _ => $"{words[word++ % words.Count]} {Trades[(int)random.NextInt(Trades.Length)]} OÜ",
        };
        while (_customerByName.ContainsKey(name))
        {
            name = name.Replace(" OÜ", " Grupp OÜ", StringComparison.Ordinal);
        }

        var party = new Party(index, Id($"customer/{index}"), name, country)
        {
            Iban = _fake.Iban(),
            Payer = random.Choose(70, 25, 5),
            Contact = PersonName(random),
            CompanyContact = Id($"contact/customer/{index}/company"),
            PersonContact = Id($"contact/customer/{index}/person"),
        };
        _customerByName[name] = party;
        return party;
    }

    private void BuildCustomers()
    {
        var random = _run.Random("crm", "customers");
        var words = DemoNameLists.CompanyWords.ToList();
        random.Shuffle(words);
        var word = 0;
        string[] countries = ["EE", "EE", "EE", "EE", "EE", "EE", "EE", "EE", "FI", "FI", "SE", "LV"];
        for (var i = 0; i < countries.Length; i++)
        {
            _customers.Add(NewCustomer(i, countries[i], random, words, ref word));
        }

        // One new customer in each full month of the run.
        for (var m = 0; m < _run.Options.Months; m++)
        {
            var c = NewCustomer(countries.Length + m, "EE", random, words, ref word);
            c.FromMonth = _run.Start.AddMonths(m);
            _customers.Add(c);
        }

        _customers[0].Payer = 0;
        _customers[4].Payer = 2;
    }

    private void BuildVendors()
    {
        var random = _run.Random("purchasing", "vendors");
        var words = DemoNameLists.CompanyWords.ToList();
        random.Shuffle(words);
        (string Name, string Country, string Kind)[] vendors =
        [
            ($"{words[0]} Kinnisvara OÜ", "EE", "rent"),
            ($"{words[1]} Energia AS", "EE", "power"),
            ($"{words[2]} Vesi AS", "EE", "water"),
            ($"{words[3]} Telekom AS", "EE", "telecom"),
            ($"{words[4]} Raamatupidamine OÜ", "EE", "accounting"),
            ($"{words[5]} Software Oy", "FI", "software-eu"),
            ($"{words[6]} Cloud AB", "SE", "cloud-eu"),
            ("Northwind Apps Inc", "US", "software-us"),
            ($"{words[7]} Konsult OÜ", "EE", "subcontractor"),
            ($"{words[8]} Kontoritarbed OÜ", "EE", "office"),
        ];
        for (var i = 0; i < vendors.Length; i++)
        {
            var (name, country, kind) = vendors[i];
            _vendors.Add(new Party(i, Id($"vendor/{i}"), name, country)
            {
                Iban = _fake.Iban(),
                Kind = kind,
                Contact = PersonName(random),
                CallbackPhone = _fake.Phone(),
            });
        }
    }

    private void BuildProjects()
    {
        var random = _run.Random("projects", "projects");
        var start = _run.Start;
        var team = _people.Take(Roles.Length).Select(p => p.Id).ToArray();
        ProjectInfo Tm(string code, int customer, string name) => new(code, name, _customers[customer], BillingMethod.TimeAndMaterials, start.AddMonths(-2));
        _projects.Add(Tm("P1001", 0, "ERP rollout") with { Anchor = true });
        _projects.Add(Tm("P1002", 1, "Process analysis"));
        _projects.Add(Tm("P1003", 8, "Reporting platform"));
        var m1 = new ProjectInfo("P1004", "Data warehouse", _customers[2], BillingMethod.Milestones, start.AddMonths(-1));
        var m2 = new ProjectInfo("P1005", "Customer portal", _customers[3], BillingMethod.Milestones, start.AddMonths(-1));
        for (var i = 0; i < _run.Options.Months + 1; i++)
        {
            m1.Milestones.Add(new Milestone($"M{i + 1}", $"Milestone {i + 1}: delivery", Money(Amount(random, 6_500m, 8_500m)), start.AddDays(14 + (30 * i))));
            m2.Milestones.Add(new Milestone($"M{i + 1}", $"Milestone {i + 1}: acceptance", Money(Amount(random, 4_000m, 5_500m)), start.AddDays(27 + (30 * i))));
        }

        _projects.Add(m1);
        _projects.Add(m2);
        _retainers.Add(new RetainerInfo("R01", _customers[4], Math.Round(Amount(random, 2_200m, 2_600m), 0)));
        _retainers.Add(new RetainerInfo("R02", _customers[10], Math.Round(Amount(random, 2_900m, 3_400m), 0)));

        // Who works where: everybody on the anchor project, then two more each.
        string[][] assignments = [["P1001", "P1003"], ["P1001", "P1003", "P1004"], ["P1001", "P1002", "P1005"], ["P1001", "P1002", "P1004"], ["P1001", "P1002", "P1005"], ["P1001"]];
        for (var i = 0; i < _people.Count; i++)
        {
            _people[i].Projects.AddRange(assignments[Math.Min(i, assignments.Length - 1)]);
        }

        _ = team;
    }

    private void BuildOpportunities()
    {
        // Two a full month (one for that month's new customer, one for an existing customer), one in a part month.
        var random = _run.Random("crm", "pipeline");
        var newCustomer = _customers.Count(c => c.FromMonth is null);
        for (var m = 0; m <= _run.Options.Months; m++)
        {
            var month = _run.Start.AddMonths(m);
            if (month > _run.Today)
            {
                break;
            }

            var full = m < _run.Options.Months;
            var outcomes = m switch
            {
                0 => new[] { OpportunityOutcome.Won, OpportunityOutcome.Lost },
                1 => [OpportunityOutcome.Expired, OpportunityOutcome.Won],
                _ => [OpportunityOutcome.Open, OpportunityOutcome.Open],
            };
            for (var k = 0; k < (full ? 2 : 1); k++)
            {
                var isNew = full && k == 0;
                var customer = isNew ? _customers[newCustomer++] : _customers[5 + (int)random.NextInt(7)];
                var first = WorkingDayOfMonth(month, k == 0 ? 2 : 5);
                if (first > _run.Today)
                {
                    continue;
                }

                var hours = 40 + (random.NextInt(20) * 10);
                var no = _opportunities.Count + 1;
                _opportunities.Add(new Opportunity(no, Id($"opportunity/{no}"), customer, isNew, first, outcomes[k], hours, full ? 0 : 1));
            }
        }
    }

    private sealed class Person(int no, Guid id, string name, string role, decimal gross, decimal cost, decimal price, int share, DateOnly from)
    {
        public int No { get; } = no;

        public Guid Id { get; } = id;

        public string Name { get; } = name;

        public string Role { get; } = role;

        public decimal Gross { get; } = gross;

        public decimal Cost { get; } = cost;

        public decimal Price { get; set; } = price;

        public int Share { get; } = share;

        public DateOnly From { get; } = from;

        /// <summary>The last working day of a leaver (3.2); null while employed.</summary>
        public DateOnly? To { get; set; }

        /// <summary>The person's vacation days (3.3), standard scale only.</summary>
        public HashSet<DateOnly> Vacation { get; } = [];

        public List<string> Projects { get; } = [];

        public bool ActiveOn(DateOnly day) => From <= day && (To is null || day <= To);

        public string Lane => string.Create(CultureInfo.InvariantCulture, $"people/{((No - 1) % PeopleLanes) + 1}");
    }

    private sealed record ProjectInfo(string Code, string Name, Party Customer, BillingMethod Method, DateOnly StartDate)
    {
        public bool Anchor { get; init; }

        public List<Milestone> Milestones { get; } = [];

        public bool Created { get; set; }

        /// <summary>The hours sold (standard scale): the project is done when its booked billable hours reach them; null = open-ended.</summary>
        public decimal? Budget { get; init; }

        /// <summary>Billable hours booked so far.</summary>
        public decimal Booked { get; set; }

        /// <summary>No more time is booked on it.</summary>
        public bool Done { get; set; }

        /// <summary>A fixed-price project won during the run: its milestones follow its hours (3.3).</summary>
        public bool HourMilestones { get; init; }

        /// <summary>A fixed-price project running at Start: done after its last milestone's date.</summary>
        public DateOnly? Until { get; init; }

        public string TaxCategory => Customer.Eu ? EstonianTaxCategories.EuServices : EstonianTaxCategories.Standard;
    }

    private sealed record Milestone(string Code, string Description, decimal Amount, DateOnly Date)
    {
        public bool Done { get; set; }
    }

    private sealed record RetainerInfo(string Code, Party Customer, decimal Monthly)
    {
        public bool Created { get; set; }
    }

    private enum OpportunityOutcome
    {
        Won,
        Lost,
        Expired,
        Open,
    }

    private sealed record Opportunity(int No, Guid Id, Party Customer, bool NewCustomer, DateOnly Created, OpportunityOutcome Outcome, long Hours, int Variant)
    {
        /// <summary>Standard scale: the stage an opportunity that stays open stops in (3.6, CRM pipeline).</summary>
        public string? Stall { get; init; }

        /// <summary>Standard scale: a lost opportunity that reached <c>proposal</c> and got a quote.</summary>
        public bool Quoted { get; init; }

        /// <summary>Standard scale: what a win becomes (T&amp;M, fixed price or retainer), by the rotation of 3.3.</summary>
        public char Kind { get; init; } = 'T';

        public bool ProjectPending { get; set; }

        public string? ProjectCode { get; set; }
    }

    private sealed class EntryInfo(Guid id, string project, Person? person, DateOnly date, decimal hours, bool billable, bool expense)
    {
        public Guid Id { get; } = id;

        public string Project { get; } = project;

        public Person? Person { get; } = person;

        public DateOnly Date { get; } = date;

        public decimal Hours { get; } = hours;

        public bool Billable { get; } = billable;

        public bool Expense { get; } = expense;

        public bool Approved { get; set; }

        public string? InvoiceNo { get; set; }

        public bool Reversed { get; set; }
    }

    private sealed class SalesDoc(string no, Party customer, DateOnly posting, DateOnly due, decimal total, string? reference)
    {
        public string No { get; } = no;

        public Party Customer { get; } = customer;

        public DateOnly Posting { get; } = posting;

        public DateOnly Due { get; } = due;

        public decimal Total { get; } = total;

        public string? Reference { get; } = reference;

        public string? Project { get; init; }

        public IReadOnlyList<Guid> Entries { get; init; } = [];

        public decimal Net { get; init; }
    }
}
