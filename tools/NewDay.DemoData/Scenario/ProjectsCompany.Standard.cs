using System.Globalization;
using NewDay.Modules.Projects;

namespace NewDay.DemoData;

/// <summary>
/// The standard world of <c>projects-company@1</c> (docs/specs/demo-data.md 3.2, 3.4, 3.5): 32 people at Start growing to
/// 40 with two leavers, 60 customers at Start and 36 new ones, 45 vendors at Start and 8 new ones, 22 running projects
/// and 10 retainers, and the pipeline of new opportunities by growth and season. The small world (the other builders of
/// <see cref="ProjectsCompany"/>) is unchanged.
/// </summary>
internal sealed partial class ProjectsCompany
{
    /// <summary>Office and finance (3.2): internal time only, no price.</summary>
    private static readonly (string Role, decimal GrossMin, decimal GrossMax, decimal PriceMin, decimal PriceMax, int Billable) Office =
        ("Office and finance", 2_000m, 2_800m, 0m, 0m, 0);

    /// <summary>The 32 people at Start by role (3.2 shares 5/10/25/35/15/10 %): index into <see cref="Roles"/>, 5 = office.</summary>
    private static readonly (int Role, int Count)[] StandardStaff = [(0, 1), (1, 3), (2, 8), (3, 12), (4, 5), (5, 3)];

    /// <summary>The roles of the hires, in order.</summary>
    private static readonly int[] HireRoles = [3, 2, 4, 3, 1, 3, 2, 4, 3, 5, 3, 2];

    /// <summary>What a won opportunity becomes, by rotation (3.3: T&amp;M, fixed price, retainer; 65/20/15 %).</summary>
    private const string WinRotation = "TTFTTRTTFTTRTFTTTFTR";

    private const int StandardStartHeadcount = 32;
    private const int StandardTodayHeadcount = 40;
    private const int StandardStartCustomers = 60;
    private const int StandardStartVendors = 45;
    private const int StandardStartProjects = 22;
    private const int StandardRetainers = 10;

    private static readonly string[] ProjectNames =
    [
        "ERP rollout", "Process analysis", "Reporting platform", "Data warehouse", "Customer portal", "CRM migration",
        "Payroll integration", "Warehouse scanning", "BI dashboards", "Budgeting model", "E-commerce integration",
        "Document management", "Cloud migration", "Service desk", "Field service app", "Price engine", "Mobile sales app",
        "Archive conversion", "Procurement workflow", "Master data cleanup", "Planning tool", "Audit readiness",
    ];

    /// <summary>The kinds of the 45 vendors at Start (3.4): 15 recurring, 2 office, a laptop shop, 6 travel and 21 subcontractors.</summary>
    private static readonly (string Kind, string Country, string Suffix)[] StandardVendorKinds =
    [
        ("rent", "EE", "Kinnisvara OÜ"), ("power", "EE", "Energia AS"), ("water", "EE", "Vesi AS"), ("telecom", "EE", "Telekom AS"),
        ("accounting", "EE", "Raamatupidamine OÜ"),
        ("software-eu", "FI", "Software Oy"), ("software-eu", "SE", "Cloud AB"), ("software-eu", "FI", "Analytics Oy"),
        ("software-eu", "SE", "Security AB"), ("software-eu", "FI", "Backup Oy"), ("software-eu", "SE", "Mail AB"),
        ("software-us", "US", "Apps Inc"), ("software-us", "US", "Design Inc"), ("software-us", "US", "Code Inc"), ("software-us", "US", "Data Inc"),
        ("office", "EE", "Kontoritarbed OÜ"), ("office", "EE", "Puhastus OÜ"), ("laptop", "EE", "Arvutid OÜ"),
        ("travel", "EE", "Reisid OÜ"), ("travel", "EE", "Hotellid OÜ"), ("travel", "EE", "Takso OÜ"), ("travel", "EE", "Autorent OÜ"),
        ("travel", "EE", "Lennud OÜ"), ("travel", "EE", "Rongid OÜ"),
    ];

    private readonly Dictionary<string, ProjectInfo> _projectByCode = new(StringComparer.Ordinal);

    /// <summary>The headcount in month <paramref name="i"/> of the run (3.2): 32 at Start, 40 by the last full month.</summary>
    private int Headcount(int i)
    {
        var n = _run.Options.Months;
        return Math.Min(StandardTodayHeadcount, StandardStartHeadcount + (8 * i / Math.Max(1, n - 1)));
    }

    private void BuildStandardPeople()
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
            var r = role < Roles.Length ? Roles[role] : Office;
            var gross = Math.Round(r.GrossMin + ((r.GrossMax - r.GrossMin) * random.NextInt(101) / 100m), 0);
            var price = Math.Round(r.PriceMin + ((r.PriceMax - r.PriceMin) * random.NextInt(101) / 100m), 0);
            var cost = Money(gross * 1.338m / 168m);
            return new Person(no, Id($"resource/{no}"), Unique(), r.Role, gross, cost, price, r.Billable, from);
        }

        foreach (var (role, count) in StandardStaff)
        {
            for (var k = 0; k < count; k++)
            {
                _people.Add(Make(_people.Count + 1, role, _run.Start));
            }
        }

        // Two leavers (3.2), consultants who were there at Start, after the last working day of months n/3 and 2n/3.
        var n = _run.Options.Months;
        var consultants = _people.Where(p => p.Role == Roles[3].Role).ToList();
        random.Shuffle(consultants);
        int[] leavers = [n / 3, 2 * n / 3];
        for (var k = 0; k < leavers.Length; k++)
        {
            consultants[k].To = LastWorkingDay(_run.Start.AddMonths(leavers[k]));
        }

        // Hires on the first working day of a month: the growth of the headcount plus the leavers' replacements.
        var hires = 0;
        for (var i = 1; i <= n; i++)
        {
            var from = WorkingDayOfMonth(_run.Start.AddMonths(i), 1);
            if (from > _run.Today)
            {
                break;
            }

            var active = _people.Count(p => p.ActiveOn(from));
            for (var k = active; k < Headcount(i); k++)
            {
                _people.Add(Make(_people.Count + 1, HireRoles[hires++ % HireRoles.Length], from));
            }
        }

        BuildVacations();
    }

    /// <summary>20 working days a year (3.3): ten in a row in July, the working days of Christmas week, five spread over the year.</summary>
    private void BuildVacations()
    {
        foreach (var person in _people)
        {
            for (var year = _run.Start.Year; year <= _run.Today.Year; year++)
            {
                var random = _run.Random("projects", $"vacation/{person.No}/{year}");
                var taken = 0;
                for (var d = new DateOnly(year, 7, 1).AddDays((int)random.NextInt(12)); taken < 10; d = d.AddDays(1))
                {
                    if (IsWorkingDay(d))
                    {
                        person.Vacation.Add(d);
                        taken++;
                    }
                }

                for (var d = new DateOnly(year, 12, 22); d.Year == year; d = d.AddDays(1))
                {
                    if (IsWorkingDay(d))
                    {
                        person.Vacation.Add(d);
                    }
                }

                for (var k = 0; k < 5; k++)
                {
                    // February to November without July.
                    var m = (int)random.NextInt(9);
                    var month = m < 5 ? m + 2 : m + 3;
                    person.Vacation.Add(NextWorkingDay(new DateOnly(year, month, 1).AddDays((int)random.NextInt(25))));
                }
            }
        }
    }

    private void BuildStandardCustomers()
    {
        var random = _run.Random("crm", "customers");
        var words = DemoNameLists.CompanyWords.ToList();
        random.Shuffle(words);
        string[] countries = ["EE", "EE", "EE", "EE", "EE", "EE", "EE", "EE", "FI", "FI", "SE", "LV"];
        var names = new HashSet<string>(StringComparer.Ordinal);
        Party Make(int index, string country)
        {
            var core = $"{words[index % words.Count]} {Trades[(int)random.NextInt(Trades.Length)]}";
            for (var n = 2; !names.Add(core); n++)
            {
                core = string.Create(CultureInfo.InvariantCulture, $"{words[index % words.Count]} {Trades[(int)random.NextInt(Trades.Length)]} {n}");
            }

            var name = country switch
            {
                "FI" => $"{core} Oy",
                "SE" => $"{core} AB",
                "LV" => $"SIA {core}",
                _ => $"{core} OÜ",
            };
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

        for (var i = 0; i < StandardStartCustomers; i++)
        {
            _customers.Add(Make(i, countries[i % countries.Length]));
        }

        // New customers (3.4): one in even months of the run, two in odd ones; each arrives with its first opportunity.
        var index = StandardStartCustomers;
        for (var m = 0; m < _run.Options.Months; m++)
        {
            for (var k = 0; k < (m % 2 == 0 ? 1 : 2); k++)
            {
                var c = Make(index, countries[(index * 7) % countries.Length]);
                index++;
                c.FromMonth = _run.Start.AddMonths(m);
                _customers.Add(c);
            }
        }

        _customers[0].Payer = 0;
        _customers[4].Payer = 2;
    }

    private void BuildStandardVendors()
    {
        var random = _run.Random("purchasing", "vendors");
        var words = DemoNameLists.CompanyWords.ToList();
        random.Shuffle(words);
        var names = new HashSet<string>(StringComparer.Ordinal);
        Party Make(int i, string kind, string country, string suffix)
        {
            var name = $"{words[i % words.Count]} {suffix}";
            for (var n = 2; !names.Add(name); n++)
            {
                name = string.Create(CultureInfo.InvariantCulture, $"{words[i % words.Count]} {n} {suffix}");
            }

            return new Party(i, Id($"vendor/{i}"), name, country)
            {
                Iban = _fake.Iban(),
                Kind = kind,
                Contact = PersonName(random),
                CallbackPhone = _fake.Phone(),
            };
        }

        for (var i = 0; i < StandardStartVendors; i++)
        {
            var (kind, country, suffix) = i < StandardVendorKinds.Length ? StandardVendorKinds[i] : ("subcontractor", "EE", "Konsult OÜ");
            _vendors.Add(Make(i, kind, country, suffix));
        }

        // New vendors (3.4): one in each month divisible by 3, subcontractors and travel in turn.
        for (var m = 0; m < _run.Options.Months; m += 3)
        {
            var i = _vendors.Count;
            var v = m % 2 == 0 ? Make(i, "subcontractor", "EE", "Arendus OÜ") : Make(i, "travel", "EE", "Majutus OÜ");
            v.FromMonth = _run.Start.AddMonths(m);
            _vendors.Add(v);
        }
    }

    private void BuildStandardProjects()
    {
        var random = _run.Random("projects", "projects");
        var start = _run.Start;
        for (var i = 0; i < StandardStartProjects; i++)
        {
            var code = string.Create(CultureInfo.InvariantCulture, $"P{1001 + i}");
            if (i % 4 == 2)
            {
                // Fixed price with monthly milestones until it is delivered.
                var months = 5 + (int)random.NextInt(8);
                var milestones = new List<Milestone>();
                for (var m = 0; m < months; m++)
                {
                    milestones.Add(new Milestone(
                        string.Create(CultureInfo.InvariantCulture, $"M{m + 1}"),
                        string.Create(CultureInfo.InvariantCulture, $"Milestone {m + 1}: delivery"),
                        Money(Amount(random, 5_000m, 9_000m)),
                        start.AddDays(7 + (3 * i) + (30 * m))));
                }

                var project = new ProjectInfo(code, ProjectNames[i], _customers[i], BillingMethod.Milestones, start.AddMonths(-1)) { Until = milestones[^1].Date };
                project.Milestones.AddRange(milestones);
                _projects.Add(project);
            }
            else
            {
                // Time and materials: three framework agreements without an end, the others with the hours still to deliver.
                decimal? budget = i is 0 or 1 or 3 ? null : 400m + (random.NextInt(23) * 100m);
                _projects.Add(new ProjectInfo(code, ProjectNames[i], _customers[i], BillingMethod.TimeAndMaterials, start.AddMonths(-2)) { Budget = budget });
            }
        }

        for (var r = 0; r < StandardRetainers; r++)
        {
            var customer = _customers[StandardStartProjects + r];
            _retainers.Add(new RetainerInfo(string.Create(CultureInfo.InvariantCulture, $"R{r + 1:00}"), customer, Math.Round(Amount(random, 1_800m, 3_600m), 0)));
        }

        foreach (var p in _projects)
        {
            _projectByCode[p.Code] = p;
        }

        // Every project has at least one person; every billable person works on two projects.
        var assign = _run.Random("projects", "assign");
        var billable = _people.Where(p => p.Share > 0 && p.From <= start).ToList();
        for (var j = 0; j < _projects.Count; j++)
        {
            billable[j % billable.Count].Projects.Add(_projects[j].Code);
        }

        foreach (var person in billable)
        {
            while (person.Projects.Count < 2)
            {
                var code = _projects[(int)assign.NextInt(_projects.Count)].Code;
                if (!person.Projects.Contains(code))
                {
                    person.Projects.Add(code);
                }
            }
        }
    }

    /// <summary>
    /// The pipeline (3.4): round(10 × 1.15^(i/12) × s(next month)) new opportunities in month <c>i</c>, the first one or
    /// two for that month's new customers. Opportunities of the last four months stay open in turn, one in three, each
    /// stopping in the next stage of the pipeline; of the others 42 % are won (a quota), and of the lost ones 55 % got a
    /// quote first, every fifth of which expired.
    /// </summary>
    private void BuildStandardOpportunities()
    {
        var random = _run.Random("crm", "pipeline");
        var newCustomers = new Queue<Party>(_customers.Where(c => c.FromMonth is not null));
        var known = _customers.Where(c => c.FromMonth is null).ToList();
        var stallFrom = _run.Today.AddDays(-120);
        string[] stages = ["LEAD", "QUALIFIED", "PROPOSAL", "NEGOTIATION"];
        int closed = 0, won = 0, lost = 0, quoted = 0, stalled = 0, recent = 0, wins = 0;
        for (var i = 0; i <= _run.Options.Months; i++)
        {
            var month = _run.Start.AddMonths(i);
            if (month > _run.Today)
            {
                break;
            }

            var count = (int)Math.Round(10m * (decimal)Math.Pow(1.15, i / 12.0) * Season[month.AddMonths(1).Month - 1], MidpointRounding.AwayFromZero);
            var days = Enumerable.Range(1, DateTime.DaysInMonth(month.Year, month.Month)).Select(d => new DateOnly(month.Year, month.Month, d)).Where(IsWorkingDay).ToArray();
            var fresh = i < _run.Options.Months ? (i % 2 == 0 ? 1 : 2) : 0;
            var arrived = new List<Party>();
            for (var k = 0; k < count; k++)
            {
                var created = days[k * days.Length / count];
                if (created >= _run.Today)
                {
                    break;
                }

                var isNew = k < fresh && newCustomers.Count > 0;
                var customer = isNew ? newCustomers.Dequeue() : known[(int)random.NextInt(known.Count)];
                if (isNew)
                {
                    arrived.Add(customer);
                }

                var hours = 40 + (long)(1_460 * Math.Pow(random.NextInt(1_001) / 1_000.0, 1.6));
                var no = _opportunities.Count + 1;
                var id = Id($"opportunity/{no}");
                var variant = (int)random.NextInt(2);
                if (created >= stallFrom && recent++ % 3 == 0)
                {
                    _opportunities.Add(new Opportunity(no, id, customer, isNew, created, OpportunityOutcome.Open, hours, variant) { Stall = stages[stalled++ % stages.Length] });
                    continue;
                }

                closed++;
                if (closed * 42 / 100 > won)
                {
                    won++;
                    _opportunities.Add(new Opportunity(no, id, customer, isNew, created, OpportunityOutcome.Won, hours, variant) { Kind = WinRotation[wins++ % WinRotation.Length] });
                    continue;
                }

                lost++;
                var withQuote = lost * 55 / 100 > quoted;
                if (withQuote)
                {
                    quoted++;
                }

                var outcome = withQuote && quoted % 5 == 0 ? OpportunityOutcome.Expired : OpportunityOutcome.Lost;
                _opportunities.Add(new Opportunity(no, id, customer, isNew, created, outcome, hours, variant) { Quoted = withQuote });
            }

            known.AddRange(arrived);
        }
    }

    /// <summary>The team of a project won during the run: the billable people with the fewest open projects (2–4 by size).</summary>
    private Person[] StandardTeam(ProjectInfo project, DateOnly day)
    {
        var random = _run.Random("projects", $"team/{project.Code}");
        var size = project.Budget is { } b ? (b < 300m ? 2 : b < 900m ? 3 : 4) : 3;
        var billable = _people.Where(p => p.Share > 0 && p.ActiveOn(day) && (p.To is null || p.To > day.AddDays(30))).ToList();
        random.Shuffle(billable);
        return [.. billable.OrderBy(p => p.Projects.Count(c => _projectByCode.TryGetValue(c, out var x) && !x.Done)).Take(size)];
    }
}
