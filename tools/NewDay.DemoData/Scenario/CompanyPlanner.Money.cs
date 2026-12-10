using System.Globalization;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.TaxReturns;

namespace NewDay.DemoData;

/// <summary>The demo bank (<c>bank@1</c>), the payroll (<c>payroll@1</c>) and the month end (<c>month-end@1</c>) of 3.3 and 3.6.</summary>
internal abstract partial class CompanyPlanner
{
    private protected void AddBankItem(DateOnly date, decimal amount, string counterparty, string? iban, string? reference, string text, Func<Guid, DateOnly, Command?> clear) =>
        _bankItems.Add(new BankItem(++_bankItemNo, date, amount, counterparty, iban, reference, text, clear));

    private protected static Func<Guid, DateOnly, Command?> ToAccounts(params BankEntryPostingLine[] lines) => (id, _) => new PostBankEntryToAccount(G, id, lines);

    // ---------------------------------------------------------------- bank@1

    /// <summary>What a company card buys besides taxis and coffee (3.3): <c>Office supplies</c>, <c>Packaging material</c>.</summary>
    private protected abstract string CardPurchase { get; }

    /// <summary>The day of the unidentified receipt (3.6): the 8th working day of Start's second month.</summary>
    private protected DateOnly UnidentifiedDay => WorkingDayOfMonth(_run.Start.AddMonths(1), 8);

    /// <summary>The demo bank's statement of <paramref name="day"/> and the commands that clear its lines.</summary>
    private protected List<Command> Statement(DateOnly day)
    {
        var random = _run.Random("banking", $"bank/{Iso(day)}");
        var items = _bankItems.Where(i => i.Date == day).OrderBy(i => i.No).ToList();
        if (random.NextInt(100) < 25 || RecentDays.Contains(day) || items.Count == 0)
        {
            var amount = Amount(random, 18m, 140m);
            var shop = random.NextInt(3) switch { 0 => CardPurchase, 1 => "Taxi", _ => "Coffee and snacks" };
            items.Add(new BankItem(++_bankItemNo, day, -amount, $"Card payment: {shop}", null, null, shop, ToAccounts(new BankEntryPostingLine("4100", null, shop, EstonianTaxCategories.Standard))));
        }

        if (day == UnidentifiedDay)
        {
            var amount = Amount(random, 180m, 420m);
            items.Add(new BankItem(++_bankItemNo, day, amount, "Unknown payer", _fake.Iban(), null, "Payment", (_, _) => null));
        }

        var statementId = $"{BankCode}-{day:yyyyMMdd}";
        var lines = items.Select((item, i) => new BankStatementLine(
            day,
            item.Amount,
            day,
            string.Create(CultureInfo.InvariantCulture, $"{statementId}-{i + 1}"),
            null,
            item.Counterparty,
            item.Iban,
            item.Reference,
            item.Text)).ToArray();
        var opening = _bankBalance;
        var closing = opening + items.Sum(i => i.Amount);
        _bankBalance = closing;
        _imported.Add(day);
        var commands = new List<Command> { new ImportBankStatement(G, BankCode, CompanyIban, statementId, day, day, "EUR", opening, closing, lines) };
        for (var i = 0; i < items.Count; i++)
        {
            var id = BankEntries.Id(_run.Tenant, _run.Company, BankCode, statementId, i + 1);
            if (RecentDays.Contains(day))
            {
                _recent.Add(id);
            }
            else if (items[i].Clear(id, day) is { } clear)
            {
                commands.Add(clear);
            }
            else
            {
                _unidentified.Add(id);
            }
        }

        return commands;
    }

    // ---------------------------------------------------------------- month-end@1

    /// <summary>
    /// The close stage's month end (3.3, 3.6), after the scenario's own people plans: the payroll on the last working day,
    /// depreciation, the month-end rate and the revaluation on the month's last day, the returns and the period close on
    /// the filing day (the 20th, or the next working day), and the reopened month's corrections on its day.
    /// </summary>
    private protected IEnumerable<PlanDraft> MonthEndPlans(DateOnly day)
    {
        if (IsWorkingDay(day) && day == LastWorkingDay(day))
        {
            yield return PayrollPlan(day, MonthStart(day), MonthStart(day) == ReopenedMonth, "payroll");
        }

        if (day == MonthEnd(day))
        {
            yield return Plan($"{Iso(day)}/close/depr", "close", DemoActorRole.Accountant, "depreciation", ProjectsCompanyModules.MonthEnd, $"Post the depreciation of {MonthName(day)} from the DEPR template.", [new PostRecurringJournal(G, "DEPR", day)]);
            yield return Plan(
                $"{Iso(day)}/close/rate",
                "close",
                DemoActorRole.Owner,
                "rates",
                ProjectsCompanyModules.Bank,
                string.Create(CultureInfo.InvariantCulture, $"Set the month-end US dollar rate for {MonthName(day)}: {_usdRates[day]:0.0000} EUR."),
                [new SetExchangeRate(G, "USD", day, _usdRates[day])]);
        }

        var monthEnd = day == MonthEnd(day) ? day : MonthStart(day).AddDays(-1);
        if (monthEnd >= _run.Start && RevaluationDay(monthEnd) == day && Revalue(monthEnd))
        {
            yield return Plan($"{Iso(day)}/close/revaluation", "close", DemoActorRole.Agent, "revaluation", ProjectsCompanyModules.MonthEnd, $"Revalue the open US dollar items at the rate of {Iso(monthEnd)}.", [new PostRevaluation(G, monthEnd)]);
        }

        var month = MonthStart(day).AddMonths(-1);
        if (month >= MonthStart(_run.Start) && day == NextWorkingDay(new DateOnly(day.Year, day.Month, 20)))
        {
            foreach (var plan in FilingPlans(day, month))
            {
                yield return plan;
            }
        }

        if (day == ReopenDay && ReopenedMonth >= MonthStart(_run.Start) && NextWorkingDay(new DateOnly(ReopenedMonth.AddMonths(1).Year, ReopenedMonth.AddMonths(1).Month, 20)) < day)
        {
            foreach (var plan in ReopenPlans(day))
            {
                yield return plan;
            }
        }
    }

    /// <summary>
    /// The day the revaluation dated <paramref name="monthEnd"/> is sent: the month end itself, unless the scenario waits
    /// for the bank (the trading company sends it on the next working day, after that day's import has brought in the
    /// payments dated up to the month end, DTE31).
    /// </summary>
    private protected virtual DateOnly RevaluationDay(DateOnly monthEnd) => monthEnd;

    /// <summary>Whether the month end revalues the open USD items (always, unless the scenario says when).</summary>
    private protected virtual bool Revalue(DateOnly day) => true;

    /// <summary>Plans before the returns on the filing day (the projects company's WIP).</summary>
    private protected virtual IEnumerable<PlanDraft> BeforeFiling(DateOnly day, DateOnly month) => [];

    /// <summary>Whether <paramref name="month"/> had sales to EU customers, so a VD is filed.</summary>
    private protected abstract bool HasEuSales(DateOnly month);

    /// <summary>What the close of a month says was done, e.g. <c>returns filed, stock costed, the bank reconciled</c>.</summary>
    private protected abstract string ClosedWhen { get; }

    private IEnumerable<PlanDraft> FilingPlans(DateOnly day, DateOnly month)
    {
        foreach (var plan in BeforeFiling(day, month))
        {
            yield return plan;
        }

        var returns = new List<Command> { new FileTaxReturn(G, "KMD", month, "manual") };
        if (HasEuSales(month))
        {
            returns.Add(new FileTaxReturn(G, "VD", month, "manual"));
        }

        yield return Plan($"{Iso(day)}/close/vat", "close", DemoActorRole.Owner, "vat", ProjectsCompanyModules.MonthEnd, $"File the VAT return{(returns.Count > 1 ? " and the EU sales list" : string.Empty)} for {MonthName(month)} and pay the VAT today.", returns, result =>
        {
            foreach (var t in result.Events.Select(e => e.Event).OfType<TaxReturnSettled>().Where(t => t.Payable > 0))
            {
                AddBankItem(day, -t.Payable, "Maksu- ja Tolliamet", null, null, $"{t.ReturnCode} {t.PeriodStart:yyyy-MM}", ToAccounts(new BankEntryPostingLine(EstonianAccounts.TaxAuthority, null, $"VAT {t.PeriodStart:yyyy-MM}")));
            }
        });
        yield return Plan($"{Iso(day)}/close/period", "close", DemoActorRole.Owner, "close", ProjectsCompanyModules.MonthEnd, $"Close {MonthName(month)}: {ClosedWhen}.", [new ClosePeriod(G, month)]);
    }

    /// <summary>What the late invoice of the reopened month is for (<c>subcontractor</c>, <c>freight</c>).</summary>
    private protected abstract string LateInvoiceKind { get; }

    /// <summary>The late invoice of the reopened month <paramref name="month"/>, dated in it.</summary>
    private protected abstract PlanDraft LateInvoicePlan(DateOnly day, DateOnly month);

    /// <summary>Plans after the payroll fix of the reopened month (the projects company's WIP again).</summary>
    private protected virtual IEnumerable<PlanDraft> AfterPayrollFix(DateOnly day, DateOnly month) => [];

    /// <summary>The reopened month (3.6): reopen, the late invoice, the payroll fix, the KMD amendment, close again.</summary>
    private IEnumerable<PlanDraft> ReopenPlans(DateOnly day)
    {
        var r = ReopenedMonth;
        yield return Plan($"{Iso(day)}/close/reopen", "close", DemoActorRole.Owner, "reopen", ProjectsCompanyModules.MonthEnd, $"Late {LateInvoiceKind} invoice and a payroll error found for {MonthName(r)}; reopen it to correct them.", [new ReopenPeriod(G, r)]);
        yield return LateInvoicePlan(day, r);

        var payday = LastWorkingDay(r);
        var no = _payrollNo[r];
        var correct = Payroll(r, payday, correct: true);
        var wrong = Payroll(r, payday, correct: false);
        var extra = correct.Social - wrong.Social;
        yield return Plan(
            $"{Iso(day)}/close/payroll-fix",
            "close",
            DemoActorRole.Accountant,
            "payroll",
            ProjectsCompanyModules.Payroll,
            $"Reverse payroll {no}: the social tax on one bonus was wrong. Post the corrected payroll for {MonthName(r)}.",
            [new ReverseJournal(G, no, payday), new PostJournal(G, payday, $"Payroll {MonthName(r)} (corrected)", correct.Lines)],
            _ =>
            {
                var taxDay = NextWorkingDay(new DateOnly(day.AddMonths(1).Year, day.AddMonths(1).Month, 10));
                AddBankItem(taxDay, -extra, "Maksu- ja Tolliamet", null, null, $"Social tax correction {r:yyyy-MM}", ToAccounts(new BankEntryPostingLine("2420", null, $"Social tax correction {r:yyyy-MM}")));
            });

        foreach (var plan in AfterPayrollFix(day, r))
        {
            yield return plan;
        }

        yield return Plan($"{Iso(day)}/close/amend", "close", DemoActorRole.Owner, "vat", ProjectsCompanyModules.MonthEnd, $"Amend the VAT return for {MonthName(r)} with the late {LateInvoiceKind} invoice.", [new AmendTaxReturn(G, "KMD", r, "manual")]);
        yield return Plan($"{Iso(day)}/close/reclose", "close", DemoActorRole.Owner, "close", ProjectsCompanyModules.MonthEnd, $"Close {MonthName(r)} again after the corrections.", [new ClosePeriod(G, r)]);
    }

    // ---------------------------------------------------------------- payroll@1

    /// <summary>The people on the payroll on <paramref name="payday"/>: their number (from 1) and gross salary.</summary>
    private protected abstract IEnumerable<(int No, decimal Gross)> Payees(DateOnly payday);

    private protected sealed record PayrollResult(IReadOnlyList<JournalLineInput> Lines, decimal Social, decimal Income, decimal Pension, decimal Unemployment, decimal Net);

    /// <summary>
    /// One aggregated payroll (3.3): gross, social tax 33 %, unemployment insurance 0.8 % (employer) and 1.6 % (employee),
    /// funded pension 2 %, income tax 22 % after the EUR 700 basic exemption. In <see cref="ReopenedMonth"/> the third
    /// person gets a bonus of EUR 1,000 whose social tax the first payroll leaves out.
    /// </summary>
    private protected PayrollResult Payroll(DateOnly month, DateOnly payday, bool correct)
    {
        decimal gross = 0, social = 0, employerUi = 0, employeeUi = 0, pension = 0, income = 0;
        foreach (var (no, salary) in Payees(payday))
        {
            var bonus = month == ReopenedMonth && no == 3 ? 1_000m : 0m;
            var g = salary + bonus;
            var pen = Money(g * 0.02m);
            var ui = Money(g * 0.016m);
            var tax = Money(Math.Max(0m, g - pen - ui - 700m) * 0.22m);
            gross += g;
            pension += pen;
            employeeUi += ui;
            income += tax;
            social += Money((correct ? g : g - bonus) * 0.33m);
            employerUi += Money(g * 0.008m);
        }

        var net = gross - pension - employeeUi - income;
        JournalLineInput[] lines =
        [
            new("4200", gross, "Gross salaries"),
            new("4210", social + employerUi, "Social tax and unemployment insurance"),
            new("2420", -social, "Social tax"),
            new("2450", -(employerUi + employeeUi), "Unemployment insurance"),
            new("2440", -pension, "Funded pension"),
            new("2430", -income, "Income tax withheld"),
            new("2200", -net, "Net pay"),
        ];
        return new PayrollResult(lines, social, income, pension, employerUi + employeeUi, net);
    }

    private PlanDraft PayrollPlan(DateOnly day, DateOnly month, bool withError, string key)
    {
        var payroll = Payroll(month, day, correct: !withError);
        var people = Payees(day).Count();
        return Plan(
            $"{Iso(day)}/close/{key}",
            "close",
            DemoActorRole.Accountant,
            "payroll",
            ProjectsCompanyModules.Payroll,
            $"Book the payroll of {MonthName(month)} for {people} people from the payroll report and pay the net salaries today.",
            [new PostJournal(G, day, $"Payroll {MonthName(month)}", payroll.Lines)],
            _ =>
            {
                AddBankItem(day, -payroll.Net, "Salaries", null, null, $"Salaries {month:yyyy-MM}", ToAccounts(new BankEntryPostingLine("2200", null, $"Net pay {month:yyyy-MM}")));
                var fee = Amount(_run.Random("banking", $"fee/{month:yyyy-MM}"), 9m, 16m);
                AddBankItem(day, -fee, "Demo Pank", null, null, "Monthly fee", ToAccounts(new BankEntryPostingLine("4500", null, "Bank fees")));
                var taxDay = NextWorkingDay(new DateOnly(month.AddMonths(1).Year, month.AddMonths(1).Month, 10));
                AddBankItem(taxDay, -payroll.Social, "Maksu- ja Tolliamet", null, null, $"Social tax {month:yyyy-MM}", ToAccounts(new BankEntryPostingLine("2420", null, $"Social tax {month:yyyy-MM}")));
                AddBankItem(taxDay, -payroll.Income, "Maksu- ja Tolliamet", null, null, $"Income tax {month:yyyy-MM}", ToAccounts(new BankEntryPostingLine("2430", null, $"Income tax {month:yyyy-MM}")));
                AddBankItem(taxDay, -(payroll.Pension + payroll.Unemployment), "Maksu- ja Tolliamet", null, null, $"Pension and unemployment insurance {month:yyyy-MM}", ToAccounts(
                    new BankEntryPostingLine("2440", -payroll.Pension, $"Funded pension {month:yyyy-MM}"),
                    new BankEntryPostingLine("2450", -payroll.Unemployment, $"Unemployment insurance {month:yyyy-MM}")));
            });
    }

    /// <summary>A bank line the demo bank will put on the statement of <see cref="Date"/>, and how it is cleared.</summary>
    private protected sealed record BankItem(int No, DateOnly Date, decimal Amount, string Counterparty, string? Iban, string? Reference, string Text, Func<Guid, DateOnly, Command?> Clear)
    {
        /// <summary>The sales invoice a customer's receipt pays.</summary>
        public string? Invoice { get; init; }

        /// <summary>Makes the same receipt for another amount (a credit memo lowered it).</summary>
        public Func<decimal, BankItem>? Receipt { get; init; }
    }
}
