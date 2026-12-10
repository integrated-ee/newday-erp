using System.Globalization;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.DemoData;

/// <summary>
/// Scenario <c>trading-company@1</c> (docs/specs/demo-data.md 4, increment D2), scales <c>small</c> and <c>standard</c>: a
/// wholesaler of office and IT accessories. It plans for <c>company@1</c>, <c>parties@1</c>, <c>people@2</c>,
/// <c>trading@1</c>, <c>bank@1</c>, <c>payroll@1</c> and <c>month-end@1</c> together: setup, the expense invoices of stage 2,
/// the serial stock stage 2b (T1–T12 of 4.5, one plan at a time, each decided after the one before it applied), the bank
/// and the close. Outbound stock is picked from the engine's <see cref="StockModel"/>, never read (decision 27).
/// </summary>
internal partial class TradingCompany : CompanyPlanner
{
    /// <summary>Takes a committed result's follow-ups: receipts to expect, payments to make, payroll numbers.</summary>
    private protected override void Take(ExecutionResult result)
    {
        foreach (var e in result.Events.Select(e => e.Event))
        {
            switch (e)
            {
                case SalesInvoicePosted s:
                    TakeSalesInvoice(s);
                    break;
                case SalesCreditMemoPosted m:
                    TakeCreditMemo(m);
                    break;
                case PurchaseInvoicePosted p:
                    SchedulePurchasePayment(p);
                    break;
                case PurchaseCreditMemoPosted pc:
                    TakePurchaseCreditMemo(pc);
                    break;
                case JournalPosted j when j.Description.StartsWith("Payroll", StringComparison.Ordinal):
                    _payrollNo[MonthStart(j.PostingDate)] = j.No;
                    break;
                default:
                    break;
            }
        }
    }

    /// <summary>A stock-stage plan (lane <c>stock</c>, module <c>trading@1</c>) whose commands each take their own step's events back.</summary>
    /// <remarks>
    /// A step's events are matched to its command by the command id the engine gives it (<see cref="DemoEngine.CommandId"/>),
    /// never by position: a sync reactor's follow-up command adds a step of its own.
    /// </remarks>
    private protected PlanDraft StockPlan(string key, DemoActorRole actor, string activity, string reason, IReadOnlyList<(Command Command, Action<IReadOnlyList<Event>>? Then)> steps, string module = ProjectsCompanyModules.Trading)
    {
        var actions = new Dictionary<Guid, Action<IReadOnlyList<Event>>>();
        for (var i = 0; i < steps.Count; i++)
        {
            if (steps[i].Then is { } then)
            {
                actions[DemoEngine.CommandId(_run, key, i)] = then;
            }
        }

        return Plan(key, StockLane, actor, activity, module, reason, [.. steps.Select(s => s.Command)], result =>
        {
            foreach (var step in result.Steps)
            {
                if (actions.TryGetValue(step.Command.CommandId, out var then))
                {
                    then([.. step.Events.Select(e => e.Event)]);
                }
            }
        });
    }

    // ---------------------------------------------------------------- setup

    /// <summary>The setup plans (4.3), serial, on the day before Start.</summary>
    public override IEnumerable<PlanDraft> Setup()
    {
        var start = _run.Start;
        foreach (var plan in CompanyPlans(CompanySetupOf()))
        {
            yield return plan;
        }

        var assets = Assets.Sum(a => a.Cost) - Assets.Sum(a => a.Depreciated);
        yield return Plan(
            "setup/opening",
            "setup",
            DemoActorRole.Accountant,
            "setup",
            ProjectsCompanyModules.Company,
            $"Post the opening balances as of {Iso(start)} from the previous system, and set up monthly depreciation of {AssetsText}.",
            [
                new PostJournal(G, start, "Opening balances", [
                    new JournalLineInput(BankGl, OpeningBank, "Bank"),
                    .. Assets.Select(a => new JournalLineInput("1700", a.Cost, $"{a.Name} at cost")),
                    .. Assets.Select(a => new JournalLineInput("1790", -a.Depreciated, $"{a.Name}, accumulated depreciation")),
                    new JournalLineInput("2800", -ShareCapital, "Share capital"),
                    new JournalLineInput("2900", -(OpeningBank + assets - ShareCapital), "Retained earnings"),
                ]),
                new CreateRecurringJournal(G, "DEPR", "Depreciation", [.. DeprLines()]),
            ]);

        yield return Plan(
            "setup/roles",
            "setup",
            DemoActorRole.Owner,
            "setup",
            _peopleModule,
            "Set up the roles our people work in.",
            [.. Roles.Where(r => _people.Any(p => p.Role == r.Code)).Select(r => new CreateResourceRole(G, r.Code, r.Name))]);

        yield return Plan(
            "setup/people",
            "setup",
            DemoActorRole.Owner,
            "setup",
            _peopleModule,
            $"Add the {_people.Count(p => p.From <= start)} people who work here as resources with their cost.",
            [.. _people.Where(p => p.From <= start).Select(CreateResourceOf)]);

        var customers = new List<Command>();
        foreach (var c in _customers.Where(c => c.FromMonth is null))
        {
            customers.AddRange(CustomerCommands(c, person: false));
            c.Created = true;
        }

        yield return Plan("setup/customers", "setup", DemoActorRole.Agent, "setup", ProjectsCompanyModules.Parties, $"Register our {customers.Count / 3} customers with their contacts from the old system.", customers);

        foreach (var plan in VendorSetupPlans([], _ =>
        {
            foreach (var v in _vendors.Where(v => v.FromMonth is null))
            {
                v.Accepted = true;
            }
        }))
        {
            yield return plan;
        }

        yield return LocationsPlan();

        var items = _items.Select(i => (Command)new CreateItem(G, i.No, i.Description, i.Unit, i.Group, i.Tracking, i.Method)).ToArray();
        for (var k = 0; k * DemoEngine.MaxSteps < items.Length; k++)
        {
            var chunk = items.Skip(k * DemoEngine.MaxSteps).Take(DemoEngine.MaxSteps).ToArray();
            yield return Plan(
                string.Create(CultureInfo.InvariantCulture, $"setup/items/{k + 1}"),
                "setup",
                DemoActorRole.Owner,
                "setup",
                ProjectsCompanyModules.Trading,
                $"Bring over the {chunk.Length} items of the assortment from the old system, with their unit, costing method and tracking.",
                chunk);
        }

        foreach (var plan in MasterDataPlans())
        {
            yield return plan;
        }

        foreach (var plan in OpeningStockPlans())
        {
            yield return plan;
        }
    }

    /// <summary>The company setup of 4.3: the scope, address and the reasons of the packs and bank plans.</summary>
    private protected virtual CompanySetup CompanySetupOf() => new(
        "trading",
        "tn 4",
        "11415",
        "Apply the Estonian and EU packs, with the goods group and its stock and order setup; pause the ECB rate import, the demo bank sets its own USD rates.",
        "Add the current account, the payment and calendar setup, and the US dollar with today's rate.",
        []);

    /// <summary>The locations of 4.3: <c>MAIN</c> with its bins and the pick-up shop.</summary>
    private protected virtual PlanDraft LocationsPlan() => Plan(
        "setup/locations",
        "setup",
        DemoActorRole.Owner,
        "setup",
        ProjectsCompanyModules.Trading,
        "Set up the warehouse with its shelves, pallet places and returns bin, and the pick-up shop.",
        [new CreateLocation(G, Main, "Põhiladu", true, MainBins), new CreateLocation(G, Shop, "Kauplus")]);

    /// <summary>Setup plans between the items and the opening stock; none in <c>trading-company@1</c>.</summary>
    private protected virtual IEnumerable<PlanDraft> MasterDataPlans() => [];

    /// <summary>The locations whose opening stock is posted, in order (4.3).</summary>
    private protected virtual IReadOnlyList<string> OpeningLocations => [Main, Shop];

    /// <summary>
    /// The opening stock (4.3, decision 28): one <c>stock.post-receipt</c> dated Start per location and per 100 lines, at the
    /// item's cost at Start against 2900, never <c>opening: true</c>. <c>CON</c> stock comes in two lots (DTE4).
    /// </summary>
    private protected IEnumerable<PlanDraft> OpeningStockPlans()
    {
        var start = _run.Start;
        foreach (var location in OpeningLocations)
        {
            var lines = new List<StockReceiptLine>();
            foreach (var item in _items.Where(i => i.Opening))
            {
                var quantity = location == item.Location ? item.OpeningMain : location == Shop ? item.OpeningShop : 0m;
                if (quantity <= 0)
                {
                    continue;
                }

                var bin = location == Main ? item.HomeBin : null;
                if (item.Expiry)
                {
                    var half = quantity / 2;
                    foreach (var received in new[] { start.AddDays(-180), start.AddDays(-90) })
                    {
                        var lot = LotCode(received, lines.Count + 1);
                        lines.Add(new StockReceiptLine(item.No, half, item.OpeningCost, bin, lot, received.AddDays(item.ShelfLife), OffsetAccount: OpeningOffset));
                    }
                }
                else if (item.Tracking == ItemTracking.Lot)
                {
                    lines.Add(new StockReceiptLine(item.No, quantity, item.OpeningCost, bin, LotCode(start, lines.Count + 1), OffsetAccount: OpeningOffset));
                }
                else if (item.Tracking == ItemTracking.Serial)
                {
                    lines.Add(new StockReceiptLine(item.No, quantity, item.OpeningCost, bin, Serials: item.TakeSerials((int)quantity), OffsetAccount: OpeningOffset));
                }
                else
                {
                    lines.Add(new StockReceiptLine(item.No, quantity, item.OpeningCost, bin, OffsetAccount: OpeningOffset));
                }
            }

            for (var k = 0; k * 100 < lines.Count; k++)
            {
                var chunk = lines.Skip(k * 100).Take(100).ToArray();
                yield return Plan(
                    string.Create(CultureInfo.InvariantCulture, $"setup/stock/{location}/{k + 1}"),
                    "setup",
                    DemoActorRole.Owner,
                    "setup",
                    ProjectsCompanyModules.Trading,
                    $"Take over the counted stock at {location} as of {Iso(start)} at the old system's costs, against retained earnings.",
                    [new PostStockReceipt(G, start, location, chunk)]);
            }
        }
    }

    /// <summary>The lot code of 4.7: <c>L{yyMMdd}{nn}</c>, the lot's receipt date and the receipt line.</summary>
    private protected static string LotCode(DateOnly received, int line) =>
        string.Create(CultureInfo.InvariantCulture, $"L{received:yyMMdd}{line % 100:D2}");

    private protected Command CreateResourceOf(Person p) =>
        new CreateResource(G, p.Id, p.Name, p.Cost, p.Cost, "STANDARD", RoleCode: p.Role);

    private protected override string CustomerEmailPrefix => "orders.";

    private protected override int CustomerTerms(Party customer) => customer.Country == "EE" ? 14 : 30;

    private protected override int VendorTerms(Party vendor) => vendor.Country == "EE" ? 14 : 30;

    // ---------------------------------------------------------------- the business day

    /// <summary>The plans of one stage of <paramref name="day"/>; the stock stage's are enumerated one at a time.</summary>
    public override IEnumerable<PlanDraft> Plans(DateOnly day, DemoStage stage) => stage switch
    {
        DemoStage.Business => IsWorkingDay(day) ? [.. PartyPlans(day), .. PurchasePlans(day)] : [],
        DemoStage.Stock => IsWorkingDay(day) ? StockStage(day) : [],
        DemoStage.Bank => BankPlans(day),
        _ => [],
    };

    /// <summary>
    /// New customers (4.8): registered with their contact by the agent on the first working day of their month, their VAT
    /// treatment accepted by the accountant the next working day; orders take them from the day after. New goods vendors
    /// (standard) as 3.4: registered, called back, confirmed.
    /// </summary>
    private protected List<PlanDraft> PartyPlans(DateOnly day)
    {
        var plans = new List<PlanDraft>();
        foreach (var c in _customers.Where(c => c.FromMonth is { } m && WorkingDayOfMonth(m, 1) == day))
        {
            plans.Add(Plan($"{Iso(day)}/parties/customer/{c.Index}", "parties", DemoActorRole.Agent, "parties", ProjectsCompanyModules.Parties, $"Register the new customer {c.Name} who sent their first order enquiry, with their contact.", [.. CustomerCommands(c, person: false)], _ => c.Created = true));
        }

        foreach (var c in _customers.Where(c => c.FromMonth is { } m && NextWorkingDay(WorkingDayOfMonth(m, 1).AddDays(1)) == day))
        {
            plans.Add(Plan($"{Iso(day)}/parties/customer-vat/{c.Index}", "parties", DemoActorRole.Accountant, "parties", ProjectsCompanyModules.Parties, $"Check the VAT treatment of the new customer {c.Name} against the business register.", [new AcceptCustomerVatTreatment(G, c.Id, c.Version)], _ => c.Accepted = true));
        }

        foreach (var v in _vendors.Where(v => v.FromMonth is { } m && MonthStart(day) == m))
        {
            plans.AddRange(NewVendorPlans(day, v));
        }

        return plans;
    }

    /// <summary>
    /// The monthly invoice of an expense vendor (4.5): its working day of the month, the amount band, the tax category and
    /// the line text. A subclass may change a kind's terms (D3's plant, erratum DME31).
    /// </summary>
    private protected virtual (int Day, decimal Min, decimal Max, string Tax, string Text) ExpenseTerms(string kind) => kind switch
        {
            "rent" => (1, 3_800m, 3_800m, EstonianTaxCategories.Standard, "Warehouse and office rent"),
            "telecom" => (3, 160m, 260m, EstonianTaxCategories.Standard, "Mobile and internet"),
            "accounting" => (4, 950m, 1_150m, EstonianTaxCategories.Standard, "Payroll and audit support"),
            "insurance" => (5, 280m, 320m, EstonianTaxCategories.Standard, "Stock and liability insurance"),
            "software-eu" => (2, 0m, 0m, EstonianTaxCategories.ReverseChargePurchase, "Warehouse software, seats"),
            "software-se" => (6, 180m, 260m, EstonianTaxCategories.ReverseChargePurchase, "Web shop platform"),
            "software-ee" => (7, 120m, 180m, EstonianTaxCategories.Standard, "Accounting add-ons"),
            "power" => (9, 380m, 620m, EstonianTaxCategories.Standard, "Electricity"),
            "software-us" => (11, 400m, 650m, EstonianTaxCategories.ReverseChargePurchase, "Shipping label software"),
            "freight" => (12, 700m, 1_500m, EstonianTaxCategories.Standard, "Courier and freight"),
            "legal" => (13, 400m, 900m, EstonianTaxCategories.Standard, "Legal advice"),
            _ => (15, 90m, 150m, EstonianTaxCategories.Standard, "Waste collection"),
        };

    /// <summary>The expense invoices of 4.5 (stage 2, lane <c>purchases</c>): no stock.</summary>
    private protected List<PlanDraft> PurchasePlans(DateOnly day)
    {
        var commands = new List<Command>();
        var names = new List<string>();
        var month = MonthStart(day);
        foreach (var v in _vendors.Where(v => v.Kind is not (GoodsKind or ComponentsKind)))
        {
            var (wd, min, max, tax, text) = ExpenseTerms(v.Kind);
            if (WorkingDayOfMonth(month, wd) != day || (v.FromMonth is not null && !v.Accepted))
            {
                continue;
            }

            var random = _run.Random("trading", $"expense/{v.Index}/{month:yyyy-MM}");
            var amount = v.Kind == "software-eu" ? _people.Count(p => p.ActiveOn(day)) * 39m : Amount(random, min, max);
            var usd = v.Country == "US";
            commands.Add(new PostPurchaseInvoice(
                G,
                v.Id,
                $"{v.Kind.ToUpperInvariant()[..3]}-{month:yyyyMM}",
                day,
                day,
                [new PurchaseLine($"{text}, {MonthName(month)}", 1m, amount, "4100", tax)],
                DueDate: day.AddDays(v.Country == "EE" ? 14 : 30),
                Currency: usd ? "USD" : null));
            names.Add(v.Name);
        }

        return commands.Count == 0
            ? []
            : [Plan($"{Iso(day)}/purchases", "purchases", DemoActorRole.Agent, "purchases", ProjectsCompanyModules.Parties, $"Book the invoices that arrived today from {string.Join(", ", names)}.", commands)];
    }
}
