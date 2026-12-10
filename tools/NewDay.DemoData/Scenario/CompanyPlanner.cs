using System.Globalization;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Crm;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;
using NewDay.Modules.Ledger;

namespace NewDay.DemoData;

/// <summary>
/// The building blocks every scenario of the Estonian demo company shares (docs/specs/demo-data.md 3.1–3.6, 4.3–4.5): the
/// calendar, the company setup of <c>company@1</c>, the customers and vendors of <c>parties@1</c>, the demo bank of
/// <c>bank@1</c>, the payroll of <c>payroll@1</c> and the month end of <c>month-end@1</c>. <see cref="ProjectsCompany"/>
/// and <see cref="TradingCompany"/> derive from it; where their texts or details differ the block takes them as
/// arguments or asks the scenario (the virtual members), so each scenario's plans stay exactly what they were.
/// </summary>
internal abstract partial class CompanyPlanner : IDemoPlanner
{
    private protected const string BankCode = "MAIN";
    private protected const string BankGl = EstonianAccounts.Bank;

    private protected static readonly Guid G = Guid.Empty;

    private protected readonly DemoRun _run;
    private protected readonly FakeData _fake;
    private protected readonly List<Party> _customers = [];
    private protected readonly List<Party> _vendors = [];
    private protected readonly SortedDictionary<DateOnly, decimal> _usdRates = [];
    private protected readonly Dictionary<DateOnly, string> _payrollNo = [];
    private protected readonly List<BankItem> _bankItems = [];
    private protected readonly List<Guid> _recent = [];
    private protected readonly List<Guid> _unidentified = [];
    private protected readonly HashSet<DateOnly> _imported = [];
    private protected decimal _bankBalance;
    private protected int _bankItemNo;

    private readonly HashSet<DateOnly> _holidays = [];
    private readonly Dictionary<string, Action<ExecutionResult>> _onApply = new(StringComparer.Ordinal);

    /// <summary>The calendar, the company's own codes and the story days, drawn from <paramref name="fake"/> in this order.</summary>
    private protected CompanyPlanner(DemoRun run, DemoRandom fake, decimal openingBank)
    {
        _run = run;
        _fake = new FakeData(fake);
        _bankBalance = openingBank;
        for (var year = run.Start.Year - 1; year <= run.Today.Year + 1; year++)
        {
            foreach (var holiday in EstonianHolidays.For(year))
            {
                _holidays.Add(holiday.Date);
            }
        }

        CompanyRegistryCode = _fake.RegistryCode();
        CompanyVat = _fake.EstonianVat();
        CompanyIban = _fake.Iban();
        RecentDays = WorkingDaysBefore(run.Today).TakeLast(2).ToHashSet();
        var reopenMonth = new DateOnly(run.Today.Year, run.Today.Month, 1).AddMonths(-2);
        ReopenDay = NextWorkingDay(new DateOnly(reopenMonth.Year, reopenMonth.Month, 25));
        var r = new DateOnly(run.Today.Year, run.Today.Month, 1).AddMonths(-4);
        ReopenedMonth = r < run.Start ? run.Start : r;
    }

    /// <summary>The bank lines of the last two statement days, left for the accountant.</summary>
    public IReadOnlyList<Guid> RecentBankEntries => [.. _recent.Order()];

    /// <summary>Receipts from an unknown payer, left open.</summary>
    public IReadOnlyList<Guid> UnidentifiedBankEntries => [.. _unidentified.Order()];

    private protected string CompanyRegistryCode { get; }

    private protected string CompanyVat { get; }

    private protected string CompanyIban { get; }

    private protected HashSet<DateOnly> RecentDays { get; }

    private protected DateOnly ReopenDay { get; }

    private protected DateOnly ReopenedMonth { get; }

    private protected string CompanyName => _run.Options.CompanyName;

    /// <inheritdoc />
    public abstract IEnumerable<PlanDraft> Setup();

    /// <inheritdoc />
    public abstract IEnumerable<PlanDraft> Plans(DateOnly day, DemoStage stage);

    /// <inheritdoc />
    public abstract IEnumerable<PlanDraft> Close(DateOnly day);

    /// <summary>Takes a plan's result into the world: record versions, then the scenario's follow-ups, then the plan's own.</summary>
    public void Apply(PlanDraft draft, ExecutionResult result)
    {
        foreach (var record in result.Records)
        {
            switch (record.State)
            {
                case CustomerState c when _customers.Find(x => x.Id == c.CustomerId) is { } customer:
                    customer.Version = c.Version;
                    break;
                case VendorState v when _vendors.Find(x => x.Id == v.VendorId) is { } vendor:
                    vendor.Version = v.Version;
                    break;
                default:
                    break;
            }
        }

        Take(result);
        if (_onApply.Remove(draft.Key, out var action))
        {
            action(result);
        }
    }

    /// <summary>The scenario's follow-ups of a committed result (invoices to pay, receipts to expect, payroll numbers).</summary>
    private protected abstract void Take(ExecutionResult result);

    /// <summary>The module a plan belongs to; a scenario that derives it from the key and activity overrides this.</summary>
    private protected virtual string ModuleOf(string key, string activity, string module) => module;

    /// <summary>A plan; <paramref name="then"/> runs when its result is applied. The reason is cut at 300 characters.</summary>
    private protected PlanDraft Plan(string key, string lane, DemoActorRole actor, string activity, string module, string reason, IReadOnlyList<Command> commands, Action<ExecutionResult>? then = null)
    {
        if (then is not null)
        {
            _onApply[key] = then;
        }

        return new PlanDraft(key, lane, actor, activity, reason.Length > 300 ? reason[..300] : reason, commands) { Module = ModuleOf(key, activity, module) };
    }

    // ---------------------------------------------------------------- the calendar

    public bool IsWorkingDay(DateOnly day) => day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday) && !_holidays.Contains(day);

    /// <summary>The first working day on or after <paramref name="day"/>.</summary>
    private protected DateOnly NextWorkingDay(DateOnly day)
    {
        while (!IsWorkingDay(day))
        {
            day = day.AddDays(1);
        }

        return day;
    }

    /// <summary>The last working day before <paramref name="day"/>.</summary>
    private protected DateOnly PreviousWorkingDay(DateOnly day)
    {
        day = day.AddDays(-1);
        while (!IsWorkingDay(day))
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    /// <summary>The <paramref name="n"/>th working day after <paramref name="day"/> (0 = the day itself).</summary>
    private protected DateOnly AddWorkingDays(DateOnly day, int n)
    {
        for (var i = 0; i < n; i++)
        {
            day = NextWorkingDay(day.AddDays(1));
        }

        return day;
    }

    /// <summary>The working days from Start up to the day before <paramref name="day"/>.</summary>
    private protected IEnumerable<DateOnly> WorkingDaysBefore(DateOnly day)
    {
        for (var d = _run.Start; d < day; d = d.AddDays(1))
        {
            if (IsWorkingDay(d))
            {
                yield return d;
            }
        }
    }

    /// <summary>The <paramref name="n"/>th working day (1-based) of <paramref name="month"/>'s month.</summary>
    private protected DateOnly WorkingDayOfMonth(DateOnly month, int n)
    {
        var d = new DateOnly(month.Year, month.Month, 1);
        var count = 0;
        while (true)
        {
            if (IsWorkingDay(d) && ++count == n)
            {
                return d;
            }

            d = d.AddDays(1);
        }
    }

    private protected DateOnly LastWorkingDay(DateOnly month)
    {
        var d = MonthEnd(month);
        while (!IsWorkingDay(d))
        {
            d = d.AddDays(-1);
        }

        return d;
    }

    private protected int WorkingDaysIn(DateOnly month)
    {
        var count = 0;
        for (var d = MonthStart(month); d <= MonthEnd(month); d = d.AddDays(1))
        {
            count += IsWorkingDay(d) ? 1 : 0;
        }

        return count;
    }

    private protected static DateOnly MonthStart(DateOnly d) => new(d.Year, d.Month, 1);

    private protected static DateOnly MonthEnd(DateOnly d) => new DateOnly(d.Year, d.Month, 1).AddMonths(1).AddDays(-1);

    private protected static string Iso(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private protected static string MonthName(DateOnly d) => d.ToString("MMMM yyyy", CultureInfo.InvariantCulture);

    private protected static decimal Money(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    private protected static decimal Amount(DemoRandom random, decimal min, decimal max) => Money(min + ((max - min) * random.NextInt(10_001) / 10_000m));

    private protected static string PersonName(DemoRandom random) =>
        DemoNameLists.FirstNameList[(int)random.NextInt(DemoNameLists.FirstNameList.Count)] + " " + DemoNameLists.SurnameList[(int)random.NextInt(DemoNameLists.SurnameList.Count)];

    /// <summary>The demo bank's USD rates (3.1): 0.92 the day before Start, moved by up to ±1 % every Monday and month end.</summary>
    private protected void BuildRates()
    {
        var random = _run.Random("finance", "usd");
        var rate = 0.92m;
        _usdRates[_run.Start.AddDays(-1)] = rate;
        for (var d = _run.Start; d <= _run.Today; d = d.AddDays(1))
        {
            if (d.DayOfWeek == DayOfWeek.Monday || d.AddDays(1).Day == 1)
            {
                var step = (random.NextInt(2_001) - 1_000) / 100_000m;
                rate = Math.Round(rate * (1 + step), 6);
                _usdRates[d] = rate;
            }
        }
    }

    private protected decimal UsdRate(DateOnly day) => _usdRates.Where(r => r.Key <= day).Select(r => r.Value).LastOrDefault(0.92m);

    // ---------------------------------------------------------------- company@1: setup

    /// <summary>What differs in the company setup of 3.1 and 4.3 between scenarios.</summary>
    /// <param name="Scope">The random stream module of the company's street (<c>crm</c>, <c>trading</c>).</param>
    /// <param name="HouseNo">The house number on the street, e.g. <c>tn 12</c>.</param>
    /// <param name="PostalCode">The postal code.</param>
    /// <param name="PacksReason">The reason of the packs plan.</param>
    /// <param name="BankReason">The reason of the bank plan.</param>
    /// <param name="ExtraSetup">Commands after the payment setup in the bank plan (the project posting setup).</param>
    private protected sealed record CompanySetup(string Scope, string HouseNo, string PostalCode, string PacksReason, string BankReason, IReadOnlyList<Command> ExtraSetup);

    /// <summary>The company, access, packs, periods and bank plans of the setup (3.1), in that order.</summary>
    private protected IEnumerable<PlanDraft> CompanyPlans(CompanySetup setup)
    {
        var start = _run.Start;
        var fiscalYear = new DateOnly(start.Year, 1, 1);
        yield return Plan(
            "setup/company",
            "setup",
            DemoActorRole.Owner,
            "setup?manifest",
            ProjectsCompanyModules.Company,
            $"Register {CompanyName} in New Day ERP before the first business day, {Iso(start)}.",
            [new CreateCompany(G, _run.Company.Value, CompanyName, CompanyRegistryCode, "EUR", EstonianLocalizationModule.PackCode, fiscalYear, TimeZone: "Europe/Tallinn")]);

        // Right after company.create (3.1, 1.4), in one plan: the first VAT return period, Start's month, so the months of
        // the first fiscal year before Start owe no return and close without VAT warnings (vat-returns-history decision
        // 15); and the accountant's role in every company.
        var firstPeriod = MonthStart(start) < new DateOnly(2024, 1, 1) ? new DateOnly(2024, 1, 1) : MonthStart(start);
        yield return Plan(
            "setup/access",
            "setup",
            DemoActorRole.Owner,
            "setup",
            ProjectsCompanyModules.Company,
            $"File VAT returns and EU sales lists in New Day from {MonthName(firstPeriod)}, as the previous system filed the months before; give our accountant the Accountant role in every company, the new one included.",
            [new SetTaxFirstPeriod(G, "KMD", firstPeriod), new SetTaxFirstPeriod(G, "VD", firstPeriod), new AssignRole(G, DevTenant.AccountantPersonId, "Accountant")]);

        yield return Plan(
            "setup/packs",
            "setup",
            DemoActorRole.Owner,
            "setup",
            ProjectsCompanyModules.Company,
            setup.PacksReason,
            [new ApplyCountryPack(G, EstonianLocalizationModule.PackCode), new ApplyCountryPack(G, EuLocalizationModule.PackCode), new PauseSchedule(G, EuLocalizationModule.EcbScheduleCode)]);

        var periods = new List<Command>();
        for (var y = start.Year + 1; y <= _run.Today.Year; y++)
        {
            periods.Add(new OpenFiscalYear(G, new DateOnly(y, 1, 1)));
        }

        for (var m = fiscalYear; m < MonthStart(start); m = m.AddMonths(1))
        {
            periods.Add(new ClosePeriod(G, m));
        }

        yield return Plan("setup/periods", "setup", DemoActorRole.Owner, "setup", ProjectsCompanyModules.Company, $"Close the months before {MonthName(start)} that have no bookings here.", periods);

        var street = DemoNameLists.Streets[(int)_run.Random(setup.Scope, "address").NextInt(DemoNameLists.Streets.Count)];
        var details = new SetCompanyDetails(
            G,
            CompanyName,
            CompanyRegistryCode,
            CompanyVat,
            new PostalAddress($"{street} {setup.HouseNo}", PostalCode: setup.PostalCode, City: "Tallinn"),
            _fake.Email("info." + FakeData.Slug(CompanyName)),
            _fake.Phone(),
            BankAccounts: [CompanyIban]);
        yield return Plan(
            "setup/bank",
            "setup",
            DemoActorRole.Owner,
            "setup",
            ProjectsCompanyModules.Bank,
            setup.BankReason,
            [
                new CreateBankAccount(G, BankCode, "Arvelduskonto", CompanyIban, BankGl, "EUR"),
                details,
                new SetPaymentSetup(G, "EE-731", EstonianAccounts.RealizedExchangeGains, EstonianAccounts.RealizedExchangeLosses, 5.00m, "3100", "4100"),
                .. setup.ExtraSetup,
                new CreateCalendar(G, "STANDARD", "Standard week", [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday], 8m, EstonianHolidays.SetCode),
                new CreateCurrency(G, "USD", "US dollar", 2),
                new SetExchangeRate(G, "USD", start.AddDays(-1), _usdRates[start.AddDays(-1)]),
            ]);
    }

    // ---------------------------------------------------------------- parties@1

    /// <summary>
    /// The vendors, checks and confirmation plans of the setup (3.1): the agent registers the vendors at Start and asks
    /// for their bank accounts; the accountant accepts the VAT treatments (<paramref name="firstChecks"/> first, then the
    /// customers', then the vendors') and calls every vendor back; the owner confirms the bank accounts.
    /// </summary>
    private protected IEnumerable<PlanDraft> VendorSetupPlans(IReadOnlyList<Command> firstChecks, Action<ExecutionResult>? confirmed)
    {
        var vendors = new List<Command>();
        foreach (var v in _vendors.Where(v => v.FromMonth is null))
        {
            vendors.Add(CreateVendorOf(v));
            vendors.Add(new RequestVendorBankAccountChange(G, v.Id, [new VendorBankAccount(v.Iban)]));
        }

        yield return Plan("setup/vendors", "setup", DemoActorRole.Agent, "setup", ProjectsCompanyModules.Parties, $"Register our {vendors.Count / 2} vendors and ask for their bank accounts from their last invoices.", vendors);

        var check = new List<Command>(firstChecks);
        foreach (var c in _customers.Where(c => c.FromMonth is null))
        {
            check.Add(new AcceptCustomerVatTreatment(G, c.Id, c.Version));
            c.Accepted = true;
        }

        var calledAt = DemoRun.Tallinn(_run.Start.AddDays(-1), 7, 30);
        foreach (var v in _vendors.Where(v => v.FromMonth is null))
        {
            check.Add(new SetVendorCallbackPhone(G, v.Id, v.CallbackPhone));
            check.Add(new RecordVendorBankAccountCallback(G, v.Id, v.Version, v.CallbackPhone, calledAt, CallbackOutcome.Confirmed, v.Contact));
            check.Add(new AcceptVendorVatTreatment(G, v.Id, v.Version));
        }

        yield return Plan("setup/checks", "setup", DemoActorRole.Accountant, "setup", ProjectsCompanyModules.Parties, "Check the VAT treatments and call every vendor back on the number in our records about their bank account.", check);

        yield return Plan(
            "setup/confirm",
            "setup",
            DemoActorRole.Owner,
            "setup",
            ProjectsCompanyModules.Parties,
            "Confirm the vendors' bank accounts the accountant called back about.",
            [.. _vendors.Where(v => v.FromMonth is null).Select(v => new ConfirmVendorBankAccountChange(G, v.Id, v.Version))],
            confirmed);
    }

    /// <summary>The e-mail prefix of a customer's address (<c>info.</c>, <c>orders.</c>).</summary>
    private protected abstract string CustomerEmailPrefix { get; }

    /// <summary>A customer's payment terms in days.</summary>
    private protected abstract int CustomerTerms(Party customer);

    /// <summary>A vendor's payment terms in days.</summary>
    private protected abstract int VendorTerms(Party vendor);

    /// <summary>A customer, its company contact, (with <paramref name="person"/>) its finance contact, and the link.</summary>
    private protected IEnumerable<Command> CustomerCommands(Party c, bool person)
    {
        var street = DemoNameLists.Streets[c.Index % DemoNameLists.Streets.Count];
        var (group, treatment, city, vat, registry, language) = c.Country switch
        {
            "FI" => (EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu, "Helsinki", _fake.FinnishVat(), null, "en"),
            "SE" => (EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu, "Stockholm", _fake.SwedishVat(), null, "en"),
            "LV" => (EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu, "Riga", _fake.LatvianVat(), (string?)null, "en"),
            _ => (EstonianPostingGroups.Domestic, PartyVatTreatment.Domestic, "Tallinn", _fake.EstonianVat(), _fake.RegistryCode(), "et"),
        };
        var phone = _fake.Phone();
        var email = _fake.Email(CustomerEmailPrefix + FakeData.Slug(c.Name));
        var address = string.Create(CultureInfo.InvariantCulture, $"{street} {10 + c.Index}");
        yield return new CreateCustomer(G, c.Id, c.Name, group, CustomerTerms(c), registry, vat, address, treatment, email, phone, c.Contact, "10" + (100 + c.Index).ToString(CultureInfo.InvariantCulture), city, c.Country, language);
        yield return new CreateContact(G, c.CompanyContact, ContactKind.Company, c.Name, Email: email, Phone: phone, Address: address);
        if (person)
        {
            yield return new CreateContact(G, c.PersonContact, ContactKind.Person, c.Contact, c.CompanyContact, "Head of finance", _fake.Email(c.Contact), _fake.Phone());
        }

        yield return new LinkContactParty(G, c.CompanyContact, CrmPartyKinds.Customer, c.Id);
    }

    private protected CreateVendor CreateVendorOf(Party v)
    {
        var (group, treatment, city, vat, registry) = v.Country switch
        {
            "FI" => (EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu, "Espoo", _fake.FinnishVat(), (string?)null),
            "SE" => (EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu, "Göteborg", _fake.SwedishVat(), null),
            "LV" => (EstonianPostingGroups.EuropeanUnion, PartyVatTreatment.Eu, "Riga", _fake.LatvianVat(), null),
            "US" => (EstonianPostingGroups.Foreign, PartyVatTreatment.NonEu, "Seattle", (string?)null, null),
            _ => (EstonianPostingGroups.Domestic, PartyVatTreatment.Domestic, "Tartu", _fake.EstonianVat(), _fake.RegistryCode()),
        };
        var street = DemoNameLists.Streets[(v.Index + 7) % DemoNameLists.Streets.Count];
        return new CreateVendor(
            G,
            v.Id,
            v.Name,
            group,
            VendorTerms(v),
            registry,
            vat,
            string.Create(CultureInfo.InvariantCulture, $"{street} {3 + v.Index}"),
            null,
            treatment,
            _fake.Email("billing." + FakeData.Slug(v.Name)),
            _fake.Phone(),
            v.Contact,
            "20" + (100 + v.Index).ToString(CultureInfo.InvariantCulture),
            city,
            v.Country,
            v.Country == "EE" ? "et" : "en");
    }

    /// <summary>
    /// A new vendor during the run (3.4): registered by the agent on the 7th working day of its month, called back about
    /// its bank account by the accountant the next working day, confirmed by the owner the working day after.
    /// </summary>
    private protected IEnumerable<PlanDraft> NewVendorPlans(DateOnly day, Party v)
    {
        var registered = WorkingDayOfMonth(MonthStart(day), 7);
        var checkedOn = NextWorkingDay(registered.AddDays(1));
        var confirmed = NextWorkingDay(checkedOn.AddDays(1));
        if (day == registered)
        {
            yield return Plan($"{Iso(day)}/purchases/vendor/{v.Index}", "purchases", DemoActorRole.Agent, "purchases", ProjectsCompanyModules.Parties, $"Register the new vendor {v.Name} and ask for its bank account from its offer.", [CreateVendorOf(v), new RequestVendorBankAccountChange(G, v.Id, [new VendorBankAccount(v.Iban)])]);
        }
        else if (day == checkedOn)
        {
            var calledAt = DemoRun.Tallinn(day, 9, 15);
            yield return Plan($"{Iso(day)}/purchases/vendor-check/{v.Index}", "purchases", DemoActorRole.Accountant, "purchases", ProjectsCompanyModules.Parties, $"Check the VAT treatment of {v.Name} and call them back about their bank account on the number in our records.", [
                new SetVendorCallbackPhone(G, v.Id, v.CallbackPhone),
                new RecordVendorBankAccountCallback(G, v.Id, v.Version, v.CallbackPhone, calledAt, CallbackOutcome.Confirmed, v.Contact),
                new AcceptVendorVatTreatment(G, v.Id, v.Version),
            ]);
        }
        else if (day == confirmed)
        {
            yield return Plan($"{Iso(day)}/purchases/vendor-confirm/{v.Index}", "purchases", DemoActorRole.Owner, "purchases", ProjectsCompanyModules.Parties, $"Confirm the bank account of {v.Name} the accountant called back about.", [new ConfirmVendorBankAccountChange(G, v.Id, v.Version)], _ => v.Accepted = true);
        }
    }

    /// <summary>A customer or vendor of the world.</summary>
    private protected sealed class Party(int index, Guid id, string name, string country)
    {
        public int Index { get; } = index;

        public Guid Id { get; } = id;

        public string Name { get; } = name;

        public string Country { get; } = country;

        public string Iban { get; init; } = string.Empty;

        public int Payer { get; set; }

        /// <summary>A customer's ordering weight (4.8).</summary>
        public int Weight { get; init; } = 1;

        public string Kind { get; init; } = string.Empty;

        public string Contact { get; init; } = string.Empty;

        public Guid CompanyContact { get; init; }

        public Guid PersonContact { get; init; }

        public string CallbackPhone { get; init; } = string.Empty;

        public DateOnly? FromMonth { get; set; }

        /// <summary>A goods vendor's lead time in working days (4.7).</summary>
        public int LeadTime { get; init; }

        public long Version { get; set; } = 1;

        public bool Created { get; set; }

        public bool Accepted { get; set; }

        public bool Eu => Country is "FI" or "SE" or "LV";
    }
}
