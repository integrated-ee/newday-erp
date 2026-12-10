using System.Globalization;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.DemoData;

/// <summary>
/// The business day of the standard world (docs/specs/demo-data.md 3.3–3.5): time with vacations and the season,
/// expenses by quota, the CRM pipeline, and purchases from the 45 vendors and the new ones.
/// </summary>
internal sealed partial class ProjectsCompany
{
    private readonly Dictionary<DateOnly, HashSet<(int No, DateOnly Day)>> _expenseDays = [];

    /// <summary>The projects a person can book on: created, not done, not past their last milestone. Without one, a framework agreement.</summary>
    private string[] OpenProjects(Person person, DateOnly day)
    {
        var open = person.Projects
            .Where(c => _projectByCode.TryGetValue(c, out var p) && p.Created && !p.Done && (p.Until is null || day <= p.Until))
            .ToArray();
        if (open.Length > 0 || person.Share == 0)
        {
            return open;
        }

        var frames = _projects.Where(p => p.Created && p.Budget is null && p.Until is null && p.Method == BillingMethod.TimeAndMaterials).ToArray();
        var code = frames[person.No % frames.Length].Code;
        person.Projects.Add(code);
        return [code];
    }

    /// <summary>The expense quota of a month (3.4): round(headcount / 2) receipts, each on a working day of a billable person.</summary>
    private HashSet<(int No, DateOnly Day)> ExpenseDays(DateOnly month)
    {
        if (_expenseDays.TryGetValue(month, out var cached))
        {
            return cached;
        }

        var random = _run.Random("projects", $"expenses/{month:yyyy-MM}");
        var first = WorkingDayOfMonth(month, 1);
        var people = _people.Where(p => p.ActiveOn(first)).ToList();
        var billable = people.Where(p => p.Share > 0).ToList();
        random.Shuffle(billable);
        var count = (int)Math.Round(people.Count / 2m, MidpointRounding.AwayFromZero);
        var days = new HashSet<(int No, DateOnly Day)>();
        for (var k = 0; k < count; k++)
        {
            var person = billable[k % billable.Count];
            var candidates = Enumerable.Range(0, DateTime.DaysInMonth(month.Year, month.Month))
                .Select(d => month.AddDays(d))
                .Where(d => IsWorkingDay(d) && person.ActiveOn(d) && !person.Vacation.Contains(d) && !days.Contains((person.No, d)))
                .ToArray();
            if (candidates.Length > 0)
            {
                days.Add((person.No, candidates[random.NextInt(candidates.Length)]));
            }
        }

        _expenseDays[month] = days;
        return days;
    }

    private static readonly string[] ExpenseTexts = ["Travel to the customer's site", "Hotel for the on-site workshop", "Train tickets to the customer", "Parking at the customer's office"];

    /// <summary>One person's working day in the standard world (3.3): vacation, sick leave, or 1–3 entries; billable by role share, scale and season.</summary>
    private IEnumerable<(EntryInfo Entry, Command Command)> DayOfStandard(Person person, DateOnly day)
    {
        var random = _run.Random("projects", $"time/{person.No}/{Iso(day)}");
        var projects = OpenProjects(person, day);
        if (ExpenseDays(MonthStart(day)).Contains((person.No, day)) && projects.Length > 0)
        {
            var id = Id($"expense/{person.No}/{Iso(day)}");
            var code = projects[random.NextInt(projects.Length)];
            var amount = Amount(random, 40m, 250m);
            yield return (new EntryInfo(id, code, person, day, 0m, true, true), new RecordProjectExpense(G, id, code, "DEV", day, ExpenseTexts[random.NextInt(ExpenseTexts.Length)], amount, ResourceId: person.Id));
        }

        if (person.Vacation.Contains(day))
        {
            var id = Id($"entry/{person.No}/{Iso(day)}/0");
            yield return (new EntryInfo(id, Internal, person, day, 8m, false, false), new RecordProjectTime(G, id, Internal, "VACATION", person.Id, day, 8m, "Vacation"));
            yield break;
        }

        var lastWeek = day > MonthEnd(day).AddDays(-7);
        if (!lastWeek && random.NextInt(1000) < 15)
        {
            var id = Id($"entry/{person.No}/{Iso(day)}/0");
            yield return (new EntryInfo(id, Internal, person, day, 8m, false, false), new RecordProjectTime(G, id, Internal, "SICK", person.Id, day, 8m, "Sick leave"));
            yield break;
        }

        var count = 1 + random.Choose(25, 50, 25);
        var units = random.NextInt(100) < 5 ? 18 + (2 * random.NextInt(2)) : 16;
        var parts = new long[count];
        for (var i = 0; i < count; i++)
        {
            parts[i] = 2;
        }

        for (var left = units - (2 * count); left > 0; left--)
        {
            parts[random.NextInt(count)]++;
        }

        // The chance an entry is billable, in 1/10,000: the role's share × the scale's share × the month's season.
        var chance = (long)(person.Share * BillableScale * Season[day.Month - 1]);
        for (var i = 0; i < count; i++)
        {
            var hours = parts[i] / 2m;
            var id = Id(string.Create(CultureInfo.InvariantCulture, $"entry/{person.No}/{Iso(day)}/{i}"));
            var billable = projects.Length > 0 && ((i == 0 && lastWeek) || random.NextInt(10_000) < chance);
            if (billable)
            {
                // The oldest open project mostly, so a person's projects are delivered one after another.
                var code = projects.Length > 1 && random.NextInt(100) < SecondProjectShare ? projects[1] : projects[0];
                var task = random.Choose(60, 25, 15) switch { 0 => "DEV", 1 => "ADV", _ => "PM" };
                var text = WorkTexts[random.NextInt(WorkTexts.Length)];
                yield return (new EntryInfo(id, code, person, day, hours, true, false), new RecordProjectTime(G, id, code, task, person.Id, day, hours, text));
            }
            else
            {
                var task = random.Choose(50, 30, 20) switch { 0 => "ADMIN", 1 => "SALES", _ => "TRAINING" };
                yield return (new EntryInfo(id, Internal, person, day, hours, false, false), new RecordProjectTime(G, id, Internal, task, person.Id, day, hours, task switch { "ADMIN" => "Internal administration", "SALES" => "Proposal work", _ => "Course and self-study" }));
            }
        }
    }

    /// <summary>How far an opportunity of the standard pipeline gets: 0 lead, 1 qualified, 2 proposal, 3 negotiation.</summary>
    private static int Reaches(Opportunity o) => o.Stall switch
    {
        "LEAD" => 0,
        "QUALIFIED" => 1,
        "PROPOSAL" => 2,
        "NEGOTIATION" => 3,
        _ => o.Outcome == OpportunityOutcome.Won ? 3 : o.Quoted ? 2 : 1,
    };

    private List<PlanDraft> CrmPlansStandard(DateOnly day)
    {
        var agent = new List<Command>();
        var reasons = new List<string>();
        var accountant = new List<Command>();
        foreach (var c in _customers.Where(c => c.FromMonth is not null && !c.Accepted && _opportunities.Any(o => o.Customer == c && o.NewCustomer && o.Created < day)))
        {
            accountant.Add(new AcceptCustomerVatTreatment(G, c.Id, c.Version));
            c.Accepted = true;
        }

        foreach (var o in _opportunities)
        {
            if (day < o.Created)
            {
                continue;
            }

            var c = o.Customer;
            var contact = c.FromMonth is null ? c.PersonContact : c.CompanyContact;
            var tax = c.Eu ? EstonianTaxCategories.EuServices : EstonianTaxCategories.Standard;
            var occurred = DemoRun.Tallinn(day, 10, 30);
            var reach = Reaches(o);
            var quote = Id($"quote/{o.No}");
            if (day == o.Created)
            {
                if (o.NewCustomer)
                {
                    agent.AddRange(CustomerCommands(c, person: false));
                }

                agent.Add(new CreateOpportunity(G, o.Id, $"{c.Name}: {(o.Variant == 0 ? "implementation project" : "advisory support")}", contact, o.Hours * 95m, day.AddDays(45), "EUR"));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/1"), InteractionKind.Call, "First call about their needs", occurred, contact, o.Id));
                reasons.Add($"log the enquiry from {c.Name}");
            }
            else if (day == OppDay(o, 3) && reach >= 1)
            {
                agent.Add(new MoveOpportunity(G, o.Id, "QUALIFIED"));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/2"), InteractionKind.Meeting, "Discovery meeting", occurred, contact, o.Id));
                reasons.Add($"qualify {c.Name} after the discovery meeting");
            }
            else if (day == OppDay(o, 5) && o.Stall is null && reach == 1)
            {
                agent.Add(new LoseOpportunity(G, o.Id, day, "No budget this year"));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/3"), InteractionKind.Call, "Customer postponed the project", occurred, contact, o.Id));
                reasons.Add($"close the deal {c.Name} postponed");
            }
            else if (day == OppDay(o, 6) && reach >= 2)
            {
                agent.Add(new MoveOpportunity(G, o.Id, "PROPOSAL"));
                agent.Add(new CreateSalesQuote(G, quote, c.Id, day, day.AddDays(14), [new SalesLine("Consulting services", o.Hours, 95m, EstonianPostingGroups.Services, tax)], ContactId: contact, OpportunityId: o.Id));
                agent.Add(new IssueSalesQuote(G, quote));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/3"), InteractionKind.Email, "Sent the proposal", occurred, contact, o.Id));
                reasons.Add($"send {c.Name} our proposal");
            }
            else if (day == OppDay(o, 10) && (o.Stall == "NEGOTIATION" || (o.Stall is null && o.Outcome is OpportunityOutcome.Won or OpportunityOutcome.Lost && reach >= 2)))
            {
                if (o.Stall is not null)
                {
                    agent.Add(new MoveOpportunity(G, o.Id, "NEGOTIATION"));
                    reasons.Add($"negotiate the terms with {c.Name}");
                }
                else if (o.Outcome == OpportunityOutcome.Won)
                {
                    agent.Add(new MoveOpportunity(G, o.Id, "NEGOTIATION"));
                    agent.Add(new WinOpportunity(G, o.Id, day, "Signed the order"));
                    agent.Add(new AcceptSalesQuote(G, quote, day));
                    o.ProjectPending = true;
                    reasons.Add($"record the signed order from {c.Name}");
                }
                else
                {
                    agent.Add(new LoseOpportunity(G, o.Id, day, "Chose another supplier"));
                    agent.Add(new DeclineSalesQuote(G, quote, day, "Price"));
                    reasons.Add($"close the lost deal with {c.Name}");
                }

                var text = o.Stall is not null ? "Negotiating the terms" : o.Outcome == OpportunityOutcome.Won ? "Order confirmed" : "Customer declined";
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/4"), InteractionKind.Call, text, occurred, contact, o.Id));
            }
            else if (o.Outcome == OpportunityOutcome.Expired && day == NextWorkingDay(OppDay(o, 6).AddDays(15)))
            {
                agent.Add(new ExpireSalesQuote(G, quote, day));
                agent.Add(new LoseOpportunity(G, o.Id, day, "No answer before the quote expired"));
                reasons.Add($"close the quote to {c.Name} that expired");
            }
        }

        var plans = new List<PlanDraft>();
        if (accountant.Count > 0)
        {
            plans.Add(Plan($"{Iso(day)}/crm/vat", "crm", DemoActorRole.Accountant, "crm", "Check the VAT treatment of the new customers against the business register.", accountant));
        }

        if (agent.Count > 0)
        {
            plans.Add(Plan($"{Iso(day)}/crm", "crm", DemoActorRole.Agent, "crm", "Sales follow-up: " + string.Join("; ", reasons) + ".", agent));
        }

        return plans;
    }

    /// <summary>The working days of the month travel invoices arrive on, the k-th trip on the k-th of them.</summary>
    private static readonly int[] TravelDays = [3, 5, 8, 10, 12, 15, 17, 19];

    /// <summary>The working day of the month a recurring vendor invoice arrives on, by kind and the vendor's place in it.</summary>
    private int ArrivalDay(Party v)
    {
        var same = _vendors.Where(x => x.Kind == v.Kind).ToList().IndexOf(v);
        return v.Kind switch
        {
            "rent" => 1,
            "telecom" => 3,
            "accounting" => 3,
            "power" => 5,
            "water" => 10,
            "software-eu" => new[] { 3, 5, 8, 3, 5, 8 }[same % 6],
            "software-us" => new[] { 10, 12, 10, 12 }[same % 4],
            "office" => same == 0 ? 12 : 15,
            _ => 0,
        };
    }

    /// <summary>A laptop's price for a hire (3.2): bought on the first day, written off over 36 months in <c>DEPR</c>.</summary>
    private decimal LaptopCost(Person hire) => Amount(_run.Random("purchasing", $"laptop/{hire.No}"), 1_300m, 1_900m);

    private List<PlanDraft> PurchasePlansStandard(DateOnly day)
    {
        var plans = new List<PlanDraft>();
        var month = MonthStart(day);

        // A new vendor (3.4): registered by the agent, called back about its bank account by the accountant, confirmed by the owner.
        foreach (var v in _vendors.Where(v => v.FromMonth == month))
        {
            plans.AddRange(NewVendorPlans(day, v));
        }

        var commands = new List<Command>();
        var names = new List<string>();
        void Invoice(Party v, string no, decimal amount, string text, string account, string tax, string? currency = null)
        {
            commands.Add(new PostPurchaseInvoice(
                G,
                v.Id,
                no,
                day,
                day,
                [new PurchaseLine(text, 1m, amount, account, tax)],
                DueDate: day.AddDays(currency is null ? 14 : 30),
                Currency: currency));
            if (!names.Contains(v.Name))
            {
                names.Add(v.Name);
            }
        }

        var active = _vendors.Where(v => v.FromMonth is null || v.Accepted).ToArray();
        var headcount = _people.Count(p => p.ActiveOn(day));
        foreach (var v in active.Where(v => ArrivalDay(v) > 0 && WorkingDayOfMonth(month, ArrivalDay(v)) == day))
        {
            var random = _run.Random("purchasing", $"purchase/{v.Index}/{month:yyyy-MM}");
            var period = MonthName(month);
            var no = $"{v.Kind.ToUpperInvariant()[..3]}-{month:yyyyMM}";
            switch (v.Kind)
            {
                case "rent":
                    Invoice(v, no, 2_600m, $"Office rent, {period}", "4100", EstonianTaxCategories.Standard);
                    break;
                case "power":
                    Invoice(v, no, Amount(random, 220m, 380m), $"Electricity, {period}", "4100", EstonianTaxCategories.Standard);
                    break;
                case "water":
                    Invoice(v, no, Amount(random, 90m, 160m), $"Water and heating, {period}", "4100", EstonianTaxCategories.Standard);
                    break;
                case "telecom":
                    Invoice(v, no, Money(headcount * Amount(random, 6m, 8m)), $"Mobile and internet, {period}", "4100", EstonianTaxCategories.Standard);
                    break;
                case "accounting":
                    Invoice(v, no, Amount(random, 850m, 950m), $"Payroll and audit support, {period}", "4100", EstonianTaxCategories.Standard);
                    break;
                case "software-eu":
                    var seats = v == active.First(x => x.Kind == "software-eu");
                    Invoice(v, no, seats ? headcount * 39m : Amount(random, 150m, 650m), seats ? $"Project management software, {headcount} seats, {period}" : $"Software subscription, {period}", "4100", EstonianTaxCategories.ReverseChargePurchase);
                    break;
                case "software-us":
                    Invoice(v, no, Amount(random, 250m, 900m), $"Software licences, {period}", "4100", EstonianTaxCategories.ReverseChargePurchase, "USD");
                    break;
                default:
                    Invoice(v, no, v == active.First(x => x.Kind == "office") ? Amount(random, 150m, 450m) : Amount(random, 600m, 800m), v == active.First(x => x.Kind == "office") ? $"Office supplies, {period}" : $"Office cleaning, {period}", "4100", EstonianTaxCategories.Standard);
                    break;
            }
        }

        // Travel (3.4): round(headcount / 6) invoices a month from the travel agencies, on the days other invoices arrive
        // too, so the purchases lane has about nine plans a month (DD60: 3,000-4,000 plans).
        var travel = active.Where(v => v.Kind == "travel").ToArray();
        var trips = (int)Math.Round(headcount / 6m, MidpointRounding.AwayFromZero);
        for (var k = 0; k < trips; k++)
        {
            if (WorkingDayOfMonth(month, TravelDays[k % TravelDays.Length]) == day)
            {
                var v = travel[((month.Month * 7) + k) % travel.Length];
                var random = _run.Random("purchasing", $"travel/{month:yyyy-MM}/{k}");
                Invoice(v, string.Create(CultureInfo.InvariantCulture, $"TRV-{month:yyyyMM}-{k + 1}"), Amount(random, 150m, 900m), $"Business travel, {MonthName(month)}", "4100", EstonianTaxCategories.Standard);
            }
        }

        // Subcontractors (3.4): round(open projects / 5) invoices on the last working day for the work above the usual load.
        if (day == LastWorkingDay(day))
        {
            var subs = active.Where(v => v.Kind == "subcontractor").ToArray();
            var open = _projects.Count(p => p.Created && !p.Done && (p.Until is null || day <= p.Until));
            var count = (int)Math.Round(open / 5m, MidpointRounding.AwayFromZero);
            var value = BillableValue(month, day);
            var capacity = _people.Where(p => p.ActiveOn(day)).Sum(p => p.Price * 168m * p.Share * BillableScale / 10_000m);
            var total = SubcontractShare(month) * Math.Max(0m, value - (SubcontractBase * capacity));
            var random = _run.Random("purchasing", $"subcontract/{month:yyyy-MM}");
            var weights = Enumerable.Range(0, count).Select(_ => 50 + random.NextInt(100)).ToArray();
            for (var k = 0; k < count; k++)
            {
                var v = subs[((month.Month * 5) + k) % subs.Length];
                var amount = Math.Max(300m, Money(total * weights[k] / weights.Sum()));
                if (amount > 0)
                {
                    Invoice(v, string.Create(CultureInfo.InvariantCulture, $"SUB-{month:yyyyMM}-{k + 1}"), amount, $"Subcontracted development, {MonthName(month)}", "4000", EstonianTaxCategories.Standard);
                }
            }
        }

        // A laptop for every hire on the first day (3.2).
        foreach (var hire in _people.Where(p => p.From == day && p.From > _run.Start))
        {
            var v = active.First(x => x.Kind == "laptop");
            Invoice(v, string.Create(CultureInfo.InvariantCulture, $"LAP-{hire.No}"), LaptopCost(hire), "Laptop for a new employee", "1700", EstonianTaxCategories.Standard);
        }

        if (commands.Count > 0)
        {
            plans.Add(Plan($"{Iso(day)}/purchases", "purchases", DemoActorRole.Agent, "purchases", $"Book the invoices that arrived today from {string.Join(", ", names)}.", commands));
        }

        return plans;
    }

    /// <summary>The <c>DEPR</c> template (3.1, 3.7): the opening asset groups and a line pair for every laptop bought so far.</summary>
    private List<JournalLineInput> DeprLines(DateOnly day)
    {
        var lines = new List<JournalLineInput>
        {
            new("4300", 500m, "IT equipment, 36 months"),
            new("1790", -500m, "IT equipment, 36 months"),
            new("4300", 200m, "Furniture, 60 months"),
            new("1790", -200m, "Furniture, 60 months"),
        };
        foreach (var hire in _people.Where(p => p.From > _run.Start && p.From <= day).OrderBy(p => p.No))
        {
            var monthly = Money(LaptopCost(hire) / 36m);
            var text = string.Create(CultureInfo.InvariantCulture, $"Laptop {hire.From:yyyy-MM} no. {hire.No}, 36 months");
            lines.Add(new("4300", monthly, text));
            lines.Add(new("1790", -monthly, text));
        }

        return lines;
    }
}
