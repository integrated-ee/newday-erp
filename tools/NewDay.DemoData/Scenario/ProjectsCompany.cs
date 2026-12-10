using System.Globalization;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Contracts;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.DemoData;

/// <summary>
/// Scenario <c>projects-company@2</c> (and <c>@1</c> without the #508 roles and override; docs/specs/demo-data.md 3), scales <c>small</c> and <c>standard</c>: the plans of setup, of every
/// stage of every business day, and of the close. Plans are decided from the world; the kernel's results (numbers,
/// versions, amounts) come back through <see cref="CompanyPlanner.Apply"/>.
/// </summary>
internal sealed partial class ProjectsCompany : CompanyPlanner
{
    private int _wonProjects;
    private bool _nameOverride;

    /// <summary>The follow-ups of a committed result: invoices to collect and pay, the credit memo, payroll numbers.</summary>
    private protected override void Take(ExecutionResult result)
    {
        TakeSalesInvoices(result);
        foreach (var e in result.Events.Select(e => e.Event))
        {
            switch (e)
            {
                case PurchaseInvoicePosted p:
                    SchedulePurchasePayment(p);
                    break;
                case SalesCreditMemoPosted m:
                    _creditMemo = m.No;
                    break;
                case JournalPosted j when j.Description.StartsWith("Payroll", StringComparison.Ordinal):
                    _payrollNo[MonthStart(j.PostingDate)] = j.No;
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>The projects company derives a plan's module from its key and activity (4.2).</summary>
    private protected override string ModuleOf(string key, string activity, string module) => ProjectsCompanyModules.Of(key, activity, _peopleModule, _projectsModule);

    private PlanDraft Plan(string key, string lane, DemoActorRole actor, string activity, string reason, IReadOnlyList<Command> commands, Action<ExecutionResult>? then = null) =>
        Plan(key, lane, actor, activity, string.Empty, reason, commands, then);

    // ---------------------------------------------------------------- setup

    /// <summary>The setup plans (3.1), serial, on the day before Start.</summary>
    public override IEnumerable<PlanDraft> Setup()
    {
        var start = _run.Start;
        var company = new CompanySetup(
            "crm",
            "tn 12",
            "10111",
            "Apply the Estonian and EU packs; pause the ECB rate import, the demo bank sets its own USD rates.",
            "Add the current account and the company card, payment, project and calendar setup, and the US dollar with today's rate.",
            [new SetProjectPostingSetup(G, "1300", "3100")]);
        foreach (var plan in CompanyPlans(company))
        {
            yield return plan;
        }

        yield return Plan(
            "setup/opening",
            "setup",
            DemoActorRole.Accountant,
            "setup",
            $"Post the opening balances as of {Iso(start)} from the previous system, and set up monthly depreciation.",
            [
                new PostJournal(G, start, "Opening balances", [
                    new JournalLineInput(BankGl, OpeningBank, "Bank"),
                    new JournalLineInput("1700", 30_000m, "IT equipment and furniture at cost"),
                    new JournalLineInput("1790", -10_000m, "Accumulated depreciation"),
                    new JournalLineInput("2800", -25_000m, "Share capital"),
                    new JournalLineInput("2900", -175_000m, "Retained earnings"),
                ]),
                new CreateRecurringJournal(G, "DEPR", "Depreciation", [
                    new JournalLineInput("4300", 500m, "IT equipment, 36 months"),
                    new JournalLineInput("1790", -500m, "IT equipment, 36 months"),
                    new JournalLineInput("4300", 200m, "Furniture, 60 months"),
                    new JournalLineInput("1790", -200m, "Furniture, 60 months"),
                ]),
            ]);

        if (_roles)
        {
            yield return Plan(
                "setup/roles",
                "setup",
                DemoActorRole.Owner,
                "setup",
                "Set up the roles our people work in, so invoices can name a role instead of a person.",
                [.. ResourceRoles.Select(r => new CreateResourceRole(G, r.Code, r.Name))]);
        }

        yield return Plan(
            "setup/people",
            "setup",
            DemoActorRole.Owner,
            "setup",
            $"Add the {_people.Count(p => p.From <= start)} people who work here as resources with their cost and price.",
            [.. _people.Where(p => p.From <= start).Select(CreateResourceOf)]);

        yield return Plan(
            "setup/internal",
            "setup",
            DemoActorRole.Agent,
            "setup",
            "Create the internal customer and project for admin, sales, training and absences, and the sales pipeline.",
            [
                new CreateCustomer(G, Id("customer/internal"), $"{CompanyName} sisetööd", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic, CountryCode: "EE", LanguageCode: "et"),
                new CreateProject(G, Internal, "Internal work", Id("customer/internal"), BillingMethod.TimeAndMaterials, EstonianPostingGroups.Services, EstonianTaxCategories.Standard, [
                    new ProjectTask("ADMIN", "Administration", false),
                    new ProjectTask("SALES", "Sales", false),
                    new ProjectTask("TRAINING", "Training", false),
                    new ProjectTask("VACATION", "Vacation", false),
                    new ProjectTask("SICK", "Sick leave", false),
                ], StartDate: start.AddMonths(-6)),
                new DefinePipeline(G, [new PipelineStage("LEAD", "Lead", 10), new PipelineStage("QUALIFIED", "Qualified", 30), new PipelineStage("PROPOSAL", "Proposal", 60), new PipelineStage("NEGOTIATION", "Negotiation", 80)]),
            ]);

        var customers = new List<Command>();
        foreach (var c in _customers.Where(c => c.FromMonth is null))
        {
            customers.AddRange(CustomerCommands(c, person: true));
        }

        yield return Plan("setup/customers", "setup", DemoActorRole.Agent, "setup", $"Register our {customers.Count / 4} customers with their contacts from the old system.", customers);

        foreach (var plan in VendorSetupPlans([new AcceptCustomerVatTreatment(G, Id("customer/internal"), 1)], null))
        {
            yield return plan;
        }

        var work = new List<Command>();
        foreach (var p in _projects)
        {
            work.Add(CreateProjectOf(p));
        }

        foreach (var r in _retainers)
        {
            work.Add(new CreateContract(G, r.Code, r.Customer.Id, "Monthly support retainer", start.AddMonths(-3), BillingInterval.Monthly, BillingTiming.InAdvance, [
                new ContractLine("Support and advisory retainer", 1m, r.Monthly, EstonianPostingGroups.Services, r.Customer.Eu ? EstonianTaxCategories.EuServices : EstonianTaxCategories.Standard),
            ], BillFrom: start));
        }

        yield return Plan("setup/work", "setup", DemoActorRole.Agent, "setup", $"Bring over the {_projects.Count} running projects and {_retainers.Count} retainer contracts as of {Iso(start)}.", work, _ =>
        {
            foreach (var p in _projects)
            {
                p.Created = true;
            }

            foreach (var r in _retainers)
            {
                r.Created = true;
            }
        });
    }

    /// <summary>The six resource roles of 3.2 (#508): code, Estonian name and the world's role they stand for.</summary>
    private static readonly (string Code, string Name, string Role)[] ResourceRoles =
    [
        ("PARTNER", "Partner", "Partner"),
        ("PM", "Projektijuht", "Project manager"),
        ("SENIOR", "Vanemkonsultant", "Senior consultant"),
        ("CONSULTANT", "Konsultant", "Consultant"),
        ("JUNIOR", "Nooremkonsultant", "Junior consultant"),
        ("OFFICE", "Kontor ja finants", "Office and finance"),
    ];

    private Command CreateResourceOf(Person p) =>
        new CreateResource(G, p.Id, p.Name, p.Cost, p.Price, "STANDARD", RoleCode: _roles ? ResourceRoles.Single(r => r.Role == p.Role).Code : null);

    private static CreateProject CreateProjectOf(ProjectInfo p) => new(
        G,
        p.Code,
        p.Name,
        p.Customer.Id,
        p.Method,
        EstonianPostingGroups.Services,
        p.TaxCategory,
        [new ProjectTask("DEV", "Development"), new ProjectTask("ADV", "Advisory"), new ProjectTask("PM", "Project management")],
        BillingPlan: p.Milestones.Count == 0 ? null : [.. p.Milestones.Select(m => new ProjectBillingPlanLine(m.Code, m.Description, m.Amount, m.Date))],
        StartDate: p.StartDate);

    private protected override string CustomerEmailPrefix => "info.";

    private protected override int CustomerTerms(Party customer) => 14;

    private protected override int VendorTerms(Party vendor) => vendor.Kind == "software-us" ? 30 : 14;

    // ---------------------------------------------------------------- the business day

    /// <summary>The plans of one parallel stage of <paramref name="day"/>, decided before any of them runs.</summary>
    public override IEnumerable<PlanDraft> Plans(DateOnly day, DemoStage stage) => stage switch
    {
        DemoStage.People => IsWorkingDay(day) ? PeoplePlans(day) : [],
        DemoStage.Approvals => ApprovalPlans(day),
        DemoStage.Business => !IsWorkingDay(day) ? [] : _run.Small
            ? [.. CrmPlans(day), .. SalesPlans(day), .. PurchasePlans(day)]
            : [.. CrmPlansStandard(day), .. SalesPlans(day), .. PurchasePlansStandard(day)],
        DemoStage.Bank => BankPlans(day),
        _ => [],
    };

    private List<PlanDraft> PeoplePlans(DateOnly day)
    {
        var byLane = new SortedDictionary<string, (List<Command> Commands, List<EntryInfo> Entries)>(StringComparer.Ordinal);
        foreach (var person in _people.Where(p => p.ActiveOn(day)))
        {
            var lane = byLane.TryGetValue(person.Lane, out var l) ? l : byLane[person.Lane] = ([], []);
            foreach (var (entry, command) in _run.Small ? DayOf(person, day) : DayOfStandard(person, day))
            {
                lane.Commands.Add(command);
                lane.Entries.Add(entry);
            }
        }

        var plans = new List<PlanDraft>();
        foreach (var (lane, (commands, entries)) in byLane)
        {
            if (commands.Count == 0)
            {
                continue;
            }

            var hours = entries.Where(e => !e.Expense).Sum(e => e.Hours);
            plans.Add(Plan(
                $"{Iso(day)}/{lane}",
                lane,
                DemoActorRole.Agent,
                "time",
                string.Create(CultureInfo.InvariantCulture, $"Record {hours:0.#} hours from the calendars and timesheets of {Iso(day)}{(entries.Any(e => e.Expense) ? ", with a travel receipt" : string.Empty)}."),
                commands,
                _ =>
                {
                    foreach (var e in entries)
                    {
                        _entries[e.Id] = e;
                        if (e.Billable && !e.Expense && _projectByCode.TryGetValue(e.Project, out var project))
                        {
                            project.Booked += e.Hours;
                            if (project.Budget is { } budget && project.Booked >= budget)
                            {
                                project.Done = true;
                            }
                        }
                    }
                }));
        }

        return plans;
    }

    private static readonly string[] WorkTexts = ["Workshop with the customer", "Configuration", "Requirements analysis", "Testing and fixes", "Data migration", "Status meeting", "Documentation", "Integration work"];

    private IEnumerable<(EntryInfo Entry, Command Command)> DayOf(Person person, DateOnly day)
    {
        var random = _run.Random("projects", $"time/{person.No}/{Iso(day)}");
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

        var projects = person.Projects.Where(code => _projects.Any(p => p.Code == code && p.Created)).ToArray();
        for (var i = 0; i < count; i++)
        {
            var hours = parts[i] / 2m;
            var id = Id(string.Create(CultureInfo.InvariantCulture, $"entry/{person.No}/{Iso(day)}/{i}"));
            var billable = projects.Length > 0 && ((i == 0 && lastWeek) || random.NextInt(100) < person.Share * BillableScale / 100);
            if (billable)
            {
                var code = _run.Small && i == 0 && projects.Contains("P1001") ? "P1001" : projects[random.NextInt(projects.Length)];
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

        if (_run.Small && projects.Contains("P1001") && random.NextInt(100) < 3)
        {
            var id = Id($"expense/{person.No}/{Iso(day)}");
            var amount = Amount(random, 40m, 250m);
            yield return (new EntryInfo(id, "P1001", person, day, 0m, true, true), new RecordProjectExpense(G, id, "P1001", "DEV", day, "Travel to the customer's site", amount, ResourceId: person.Id));
        }
        else if (!_run.Small && projects.Length > 0 && random.NextInt(1000) < 24)
        {
            // About half the headcount a month (3.4), on one of the person's projects.
            var id = Id($"expense/{person.No}/{Iso(day)}");
            var code = projects[random.NextInt(projects.Length)];
            var amount = Amount(random, 40m, 250m);
            yield return (new EntryInfo(id, code, person, day, 0m, true, true), new RecordProjectExpense(G, id, code, "DEV", day, "Travel to the customer's site", amount, ResourceId: person.Id));
        }
    }

    private List<PlanDraft> ApprovalPlans(DateOnly day)
    {
        if (!IsWorkingDay(day))
        {
            return [];
        }

        var monday = day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        var firstOfWeek = Enumerable.Range(0, (day.DayNumber - monday.DayNumber) + 1).Select(i => monday.AddDays(i)).First(IsWorkingDay) == day;
        var firstOfMonth = WorkingDayOfMonth(day, 1) == day;
        DateOnly? cutoff = null;
        if (firstOfWeek)
        {
            cutoff = monday.AddDays(-1);
        }

        if (firstOfMonth && (cutoff is null || MonthStart(day).AddDays(-1) > cutoff))
        {
            cutoff = MonthStart(day).AddDays(-1);
        }

        if (cutoff is not { } upTo)
        {
            return [];
        }

        var open = _entries.Values.Where(e => !e.Approved && !e.Reversed && e.Date <= upTo).ToList();
        if (open.Count == 0)
        {
            return [];
        }

        var commands = open.GroupBy(e => e.Project, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => (Command)new ApproveProjectEntries(G, [.. g.OrderBy(e => e.Date).ThenBy(e => e.Id).Select(e => e.Id)]))
            .ToArray();
        _lastApproval = upTo;
        return
        [
            Plan(
                $"{Iso(day)}/approve",
                "approve",
                DemoActorRole.Owner,
                "approvals",
                string.Create(CultureInfo.InvariantCulture, $"Approve the {open.Count} time and expense entries up to {Iso(upTo)} after checking them against the project plans."),
                commands,
                _ =>
                {
                    foreach (var e in open)
                    {
                        e.Approved = true;
                    }
                }),
        ];
    }

    private DateOnly OppDay(Opportunity o, int offset)
    {
        var d = o.Created;
        for (var i = 0; i < offset; i++)
        {
            d = NextWorkingDay(d.AddDays(1));
        }

        return d;
    }

    private List<PlanDraft> CrmPlans(DateOnly day)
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
            var c = o.Customer;
            var tax = c.Eu ? EstonianTaxCategories.EuServices : EstonianTaxCategories.Standard;
            var occurred = DemoRun.Tallinn(day, 10, 30);
            if (day == o.Created)
            {
                if (o.NewCustomer)
                {
                    agent.AddRange(CustomerCommands(c, person: true));
                }

                agent.Add(new CreateOpportunity(G, o.Id, $"{c.Name}: {(o.Variant == 0 ? "implementation project" : "advisory support")}", c.PersonContact, o.Hours * 95m, day.AddDays(45), "EUR"));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/1"), InteractionKind.Call, "First call about their needs", occurred, c.PersonContact, o.Id));
                reasons.Add($"log the enquiry from {c.Name}");
            }
            else if (day == OppDay(o, 3))
            {
                agent.Add(new MoveOpportunity(G, o.Id, "QUALIFIED"));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/2"), InteractionKind.Meeting, "Discovery meeting", occurred, c.PersonContact, o.Id));
                reasons.Add($"qualify {c.Name} after the discovery meeting");
            }
            else if (day == OppDay(o, 6) && !(o.Outcome == OpportunityOutcome.Open && o.Variant == 0 && o.No % 2 == 0))
            {
                var quote = Id($"quote/{o.No}");
                agent.Add(new MoveOpportunity(G, o.Id, "PROPOSAL"));
                agent.Add(new CreateSalesQuote(G, quote, c.Id, day, day.AddDays(14), [new SalesLine("Consulting services", o.Hours, 95m, EstonianPostingGroups.Services, tax)], ContactId: c.PersonContact, OpportunityId: o.Id));
                agent.Add(new IssueSalesQuote(G, quote));
                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/3"), InteractionKind.Email, "Sent the proposal", occurred, c.PersonContact, o.Id));
                reasons.Add($"send {c.Name} our proposal");
            }
            else if (day == OppDay(o, 10) && o.Outcome is OpportunityOutcome.Won or OpportunityOutcome.Lost)
            {
                var quote = Id($"quote/{o.No}");
                if (o.Outcome == OpportunityOutcome.Won)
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

                agent.Add(new LogInteraction(G, Id($"interaction/{o.No}/4"), InteractionKind.Call, o.Outcome == OpportunityOutcome.Won ? "Order confirmed" : "Customer declined", occurred, c.PersonContact, o.Id));
            }
            else if (o.Outcome == OpportunityOutcome.Expired && day == NextWorkingDay(OppDay(o, 6).AddDays(15)))
            {
                agent.Add(new ExpireSalesQuote(G, Id($"quote/{o.No}"), day));
                agent.Add(new LoseOpportunity(G, o.Id, day, "No answer before the quote expired"));
                reasons.Add($"close the quote to {c.Name} that expired");
            }
        }

        var plans = new List<PlanDraft>();
        if (accountant.Count > 0)
        {
            plans.Add(Plan($"{Iso(day)}/crm/vat", "crm", DemoActorRole.Accountant, "crm", "Check the VAT treatment of the new customer against the business register.", accountant));
        }

        if (agent.Count > 0)
        {
            plans.Add(Plan($"{Iso(day)}/crm", "crm", DemoActorRole.Agent, "crm", "Sales follow-up: " + string.Join("; ", reasons) + ".", agent));
        }

        return plans;
    }

    private List<PlanDraft> SalesPlans(DateOnly day)
    {
        var commands = new List<Command>();
        var reasons = new List<string>();

        var newRetainers = new List<RetainerInfo>();
        foreach (var o in _opportunities.Where(o => o.ProjectPending && OppDay(o, 10) < day).ToArray())
        {
            o.ProjectPending = false;
            if (!_run.Small && o.Kind == 'R')
            {
                var retainer = new RetainerInfo(
                    string.Create(CultureInfo.InvariantCulture, $"R{_retainers.Count + 1:00}"),
                    o.Customer,
                    Math.Round((1_000m + ((o.Hours - 40) * 1_500m / 1_460m)) / 50m, 0) * 50m);
                _retainers.Add(retainer);
                newRetainers.Add(retainer);
                commands.Add(new CreateContract(G, retainer.Code, o.Customer.Id, "Monthly support retainer", MonthStart(day).AddMonths(1), BillingInterval.Monthly, BillingTiming.InAdvance, [
                    new ContractLine("Support and advisory retainer", 1m, retainer.Monthly, EstonianPostingGroups.Services, o.Customer.Eu ? EstonianTaxCategories.EuServices : EstonianTaxCategories.Standard),
                ], BillFrom: MonthStart(day).AddMonths(1)));
                reasons.Add($"start the retainer {retainer.Code} {o.Customer.Name} signed");
                continue;
            }

            var code = string.Create(CultureInfo.InvariantCulture, $"P{1001 + _startProjects + _wonProjects++}");
            ProjectInfo project;
            if (_run.Small)
            {
                project = new ProjectInfo(code, o.Variant == 0 ? "Implementation" : "Advisory", o.Customer, BillingMethod.TimeAndMaterials, day);
            }
            else if (o.Kind == 'F')
            {
                project = new ProjectInfo(code, "Fixed-price delivery", o.Customer, BillingMethod.Milestones, day) { Budget = o.Hours, HourMilestones = true };
                var parts = (int)Math.Clamp(o.Hours / 200, 2, 6);
                var each = Math.Round(o.Hours * 95m / parts / 10m, 0) * 10m;
                for (var k = 0; k < parts; k++)
                {
                    project.Milestones.Add(new Milestone(
                        string.Create(CultureInfo.InvariantCulture, $"M{k + 1}"),
                        string.Create(CultureInfo.InvariantCulture, $"Milestone {k + 1} of {parts}: delivery accepted"),
                        each,
                        day.AddDays(30 * (k + 1))));
                }
            }
            else
            {
                project = new ProjectInfo(code, o.Variant == 0 ? "Implementation" : "Advisory", o.Customer, BillingMethod.TimeAndMaterials, day) { Budget = o.Hours };
            }

            o.ProjectCode = code;
            _projects.Add(project);
            _projectByCode[code] = project;
            commands.Add(CreateProjectOf(project));
            reasons.Add($"open project {code} for the signed order");
        }

        var firstOfMonth = WorkingDayOfMonth(day, 1) == day;
        if (firstOfMonth && MonthStart(day) > MonthStart(_run.Start))
        {
            var upTo = MonthStart(day).AddDays(-1);
            foreach (var p in _projects.Where(p => p.Created && p.Method == BillingMethod.TimeAndMaterials))
            {
                if (_entries.Values.Any(e => e.Project == p.Code && e.Billable && e.Approved && !e.Reversed && e.InvoiceNo is null && e.Date <= upTo))
                {
                    commands.Add(new InvoiceProjectTimeAndExpenses(G, p.Code, upTo, upTo, DocumentDate: upTo));
                }
            }

            reasons.Add($"invoice the approved time of {MonthName(upTo)}");
        }

        if (firstOfMonth && _retainers.Count > 0)
        {
            commands.Add(new RunContractBilling(G, day));
            reasons.Add($"bill the retainers for {MonthName(day)}");
        }

        foreach (var p in _projects.Where(p => p.Created))
        {
            for (var k = 0; k < p.Milestones.Count; k++)
            {
                var m = p.Milestones[k];
                var due = p.HourMilestones
                    ? p.Booked >= p.Budget!.Value * (k + 1) / p.Milestones.Count
                    : m.Date <= day && m.Date >= _run.Start;
                if (m.Done || !due)
                {
                    continue;
                }

                m.Done = true;
                commands.Add(new CompleteProjectMilestone(G, p.Code, m.Code, day));
                commands.Add(new InvoiceProjectBillingPlan(G, p.Code, day, [m.Code]));
                reasons.Add($"invoice milestone {m.Code} of {p.Code} accepted by the customer");
            }
        }

        var plans = new List<PlanDraft>();
        if (_roles && !_nameOverride && commands.OfType<InvoiceProjectTimeAndExpenses>().Select(c => c.ProjectCode).Order(StringComparer.Ordinal).FirstOrDefault() is { } named)
        {
            // 3.x (#508): the first time-and-materials project, in code order, with billed time: its client asks for
            // names, so the owner sets the override before its first invoice.
            _nameOverride = true;
            plans.Add(Plan($"{Iso(day)}/sales/names", "sales", DemoActorRole.Owner, "sales", "Client asks for names", [new SetProjectInvoiceLinePerson(G, named, InvoiceLinePerson.Name)]));
        }

        if (commands.Count > 0)
        {
            var created = _projects.Where(p => !p.Created).ToArray();
            plans.Add(Plan($"{Iso(day)}/sales", "sales", DemoActorRole.Agent, "sales", "Billing run: " + string.Join("; ", reasons.Distinct(StringComparer.Ordinal)) + ".", commands, _ =>
            {
                foreach (var r in newRetainers)
                {
                    r.Created = true;
                }

                foreach (var p in created)
                {
                    p.Created = true;
                    var team = _run.Small
                        ? _people.Where(x => x.No == (p.Code == "P1006" ? 6 : 3) || x.No == (p.Code == "P1006" ? 3 : 5)).ToArray()
                        : StandardTeam(p, day);
                    foreach (var person in team)
                    {
                        person.Projects.Add(p.Code);
                    }
                }
            }));
        }

        if (_disputes.FirstOrDefault(x => x.Value.Day == day) is { Value.Day: var dDay } dispute && dDay == day
            && _disputed.TryGetValue(dispute.Key, out var dNo) && _sales.TryGetValue(dNo, out var d))
        {
            var monthEnd = dispute.Key;
            var weekStart = monthEnd.AddDays(-(((int)monthEnd.DayOfWeek + 6) % 7));
            var time = d.Entries.Select(id => _entries[id]).Where(e => !e.Expense && e.Person is not null).ToArray();
            var lastWeek = time.Where(e => e.Date >= weekStart && e.Date <= monthEnd).ToArray();
            var pool = dispute.Value.Story || lastWeek.Length == 0 ? time : lastWeek;
            var cheapest = pool.Select(e => e.Person!).Distinct().OrderBy(p => p.Price).ThenBy(p => p.No).First();
            var disputed = dispute.Value.Story
                ? time.Where(e => e.Person == cheapest && e.Date >= weekStart && e.Date <= monthEnd).OrderBy(e => e.Date).ThenBy(e => e.Id).ToArray()
                : [pool.Where(e => e.Person == cheapest).OrderBy(e => e.Date).ThenBy(e => e.Id).Last()];

            var rest = d.Entries.Except(disputed.Select(e => e.Id)).ToArray();
            var what = dispute.Value.Story ? "the hours of the last week" : "one entry of the last week";
            var story = new List<Command> { new PostSalesCreditMemo(G, d.No, day, day, $"The customer disputes {what}") };
            story.AddRange(disputed.Select(e => new ReverseProjectEntry(G, e.Id)));
            story.Add(new InvoiceProjectTimeAndExpenses(G, d.Project!, day, day, rest, day));
            plans.Add(Plan($"{Iso(day)}/sales/dispute", "sales", DemoActorRole.Accountant, "sales", $"{d.Customer.Name} disputes invoice {d.No}: credit it, reverse {what} and invoice the rest again.", story, _ =>
            {
                foreach (var e in disputed)
                {
                    e.Reversed = true;
                    e.InvoiceNo = null;
                }
            }));
        }

        // Retainer prices rise 3 % every January (3.3), decided on the last working day of December.
        if (!_run.Small && day.Month == 12 && day == LastWorkingDay(day))
        {
            var from = new DateOnly(day.Year + 1, 1, 1);
            var contracts = _retainers.Where(r => r.Created).ToArray();
            plans.Add(Plan(
                $"{Iso(day)}/sales/index",
                "sales",
                DemoActorRole.Accountant,
                "contracts",
                $"Index the {contracts.Length} retainer prices by 3 % from {Iso(from)}, as the contracts provide.",
                [.. contracts.Select(r => new IndexContractPrices(G, r.Code, 3m, from))]));
        }

        return plans;
    }

    private List<PlanDraft> PurchasePlans(DateOnly day)
    {
        var commands = new List<Command>();
        var names = new List<string>();
        var month = MonthStart(day);
        foreach (var v in _vendors)
        {
            var (wd, min, max, account, tax) = v.Kind switch
            {
                "rent" => (1, 2_600m, 2_600m, "4100", EstonianTaxCategories.Standard),
                "software-eu" => (2, 0m, 0m, "4100", EstonianTaxCategories.ReverseChargePurchase),
                "telecom" => (3, 150m, 240m, "4100", EstonianTaxCategories.Standard),
                "accounting" => (4, 850m, 950m, "4100", EstonianTaxCategories.Standard),
                "cloud-eu" => (6, 300m, 450m, "4100", EstonianTaxCategories.ReverseChargePurchase),
                "power" => (9, 220m, 380m, "4100", EstonianTaxCategories.Standard),
                "software-us" => (11, 500m, 800m, "4100", EstonianTaxCategories.ReverseChargePurchase),
                "water" => (12, 90m, 160m, "4100", EstonianTaxCategories.Standard),
                "office" => (14, 150m, 450m, "4100", EstonianTaxCategories.Standard),
                _ => (16, 0m, 0m, "4000", EstonianTaxCategories.Standard),
            };
            if (WorkingDayOfMonth(month, wd) != day)
            {
                continue;
            }

            var random = _run.Random("purchasing", $"purchase/{v.Index}/{month:yyyy-MM}");
            decimal amount;
            string text;
            switch (v.Kind)
            {
                case "software-eu":
                    amount = _people.Count(p => p.From <= day) * 39m;
                    text = "Project management software, seats";
                    break;
                case "subcontractor":
                    amount = Money(SubcontractFactor * _entries.Values.Where(e => !e.Expense && e.Billable && e.Date >= month && e.Date <= day).Sum(e => e.Hours * e.Person!.Price));
                    text = "Subcontracted development";
                    break;
                default:
                    amount = Amount(random, min, max);
                    text = v.Kind switch
                    {
                        "rent" => "Office rent",
                        "telecom" => "Mobile and internet",
                        "accounting" => "Payroll and audit support",
                        "cloud-eu" => "Cloud hosting",
                        "power" => "Electricity",
                        "software-us" => "Design software licences",
                        "water" => "Water and heating",
                        _ => "Office supplies",
                    };
                    break;
            }

            if (amount <= 0)
            {
                continue;
            }

            commands.Add(new PostPurchaseInvoice(
                G,
                v.Id,
                $"{v.Kind.ToUpperInvariant()[..3]}-{month:yyyyMM}",
                day,
                day,
                [new PurchaseLine($"{text}, {MonthName(month)}", 1m, amount, account, tax)],
                DueDate: day.AddDays(v.Kind == "software-us" ? 30 : 14),
                Currency: v.Kind == "software-us" ? "USD" : null));
            names.Add(v.Name);
        }

        return commands.Count == 0
            ? []
            : [Plan($"{Iso(day)}/purchases", "purchases", DemoActorRole.Agent, "purchases", $"Book the invoices that arrived today from {string.Join(", ", names)}.", commands)];
    }

    /// <summary>
    /// The share of a role's billable share (3.2) that is booked to customer projects: 60 in the small scenario, 75 in the standard one (not calibrated yet); the first
    /// entry of the last calendar week of a month always is, so the month-end invoices have every person's time.
    /// </summary>
    private int BillableScale => _run.Small ? 60 : 65;

    /// <summary>
    /// Standard scale: subcontractors take <see cref="SubcontractShare"/> (50 % rising to 70 % over the run, as the company gets busier) of the month's billable value above
    /// <see cref="SubcontractBase"/> × the team's capacity (price × 168 h × role share × scale, without the season), the
    /// "subcontractors on busy projects" of 3.3.
    /// A busy month buys more, a quiet one less, so with the payroll of 3.2 only July and December lose money (DD41).
    /// </summary>
    private const decimal SubcontractBase = 0.60m;

    /// <summary>Standard scale: the share of billable entries booked on a person's second open project rather than the oldest.</summary>
    private const int SecondProjectShare = 2;

    private decimal SubcontractShare(DateOnly month) =>
        0.50m + (0.20m * (((month.Year - _run.Start.Year) * 12) + month.Month - _run.Start.Month) / Math.Max(1, _run.Options.Months - 1));

    /// <summary>The billable value (hours × the person's current price) of the entries from the month's first day to <paramref name="upTo"/>.</summary>
    private decimal BillableValue(DateOnly month, DateOnly upTo) =>
        _entries.Values.Where(e => !e.Expense && e.Billable && e.Date >= month && e.Date <= upTo).Sum(e => e.Hours * e.Person!.Price);

    /// <summary>
    /// Subcontracted work as a share of the month's billable value so far: the margin lever (3.4). The standard value is
    /// not calibrated yet (DD41 comes with the rest of part 2).
    /// </summary>
    private decimal SubcontractFactor => _run.Small ? 0.40m : 0.10m;
}
