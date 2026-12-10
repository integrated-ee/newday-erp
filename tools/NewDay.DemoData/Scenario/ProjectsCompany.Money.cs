using System.Globalization;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Banking;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Payments;
using NewDay.Modules.Projects;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Modules.TaxReturns;

namespace NewDay.DemoData;

/// <summary>The bank, the payroll and the month end of <c>projects-company@1</c> (3.3, 3.6, 3.7).</summary>
internal sealed partial class ProjectsCompany
{
    /// <summary>Of a poor payer's invoices (standard scale), the percent paid late in full, and the percent paid in two halves.</summary>
    private const int PoorLate = 50;
    private const int PoorHalves = 30;

    private readonly List<(DateOnly Date, string No)> _writeOffs = [];
    private bool _poorPaid;

    // ---------------------------------------------------------------- results

    private void TakeSalesInvoices(ExecutionResult result)
    {
        var events = result.Events.Select(e => e.Event).ToArray();
        var projectInvoices = events.OfType<ProjectInvoiced>().ToDictionary(p => p.InvoiceNo, StringComparer.Ordinal);
        foreach (var monthEnd in _disputes.Keys.Where(m => !_disputed.ContainsKey(m)))
        {
            var candidates = projectInvoices.Values
                .Where(p => p.PostingDate == monthEnd && p.PlanLineCodes.Count == 0 && p.EntryIds.Count > 0)
                .OrderByDescending(p => p.Net)
                .ThenBy(p => p.InvoiceNo, StringComparer.Ordinal)
                .ToArray();
            if (candidates.Length > 0)
            {
                _disputed[monthEnd] = candidates[0].InvoiceNo;
            }
        }

        foreach (var s in events.OfType<SalesInvoicePosted>())
        {
            if (_customers.Find(c => c.Id == s.CustomerId) is not { } customer)
            {
                continue;
            }

            projectInvoices.TryGetValue(s.No, out var p);
            var doc = new SalesDoc(s.No, customer, s.PostingDate, s.DueDate, s.Total, s.Reference)
            {
                Project = p?.ProjectCode,
                Entries = p?.EntryIds ?? [],
                Net = s.Net,
            };
            _sales[s.No] = doc;
            foreach (var id in doc.Entries)
            {
                if (_entries.TryGetValue(id, out var entry))
                {
                    entry.InvoiceNo = s.No;
                }
            }

            if (!_disputed.ContainsValue(s.No))
            {
                ScheduleReceipt(doc);
            }
        }
    }

    /// <summary>When the customer pays, by its payer profile (3.5): punctual, slow, or poor (one part payment, then nothing).</summary>
    private void ScheduleReceipt(SalesDoc doc)
    {
        var random = _run.Random("payments", $"receipt/{doc.No}");
        var amount = doc.Total;
        DateOnly pay;
        switch (doc.Customer.Payer)
        {
            case 0:
                pay = doc.Due.AddDays((int)random.NextInt(-3, 6));
                break;
            case 1:
                pay = doc.Due.AddDays((int)random.NextInt(10, 46));
                break;
            default:
                if (!_run.Small)
                {
                    SchedulePoorReceipt(doc, random);
                    return;
                }

                if (_poorPaid)
                {
                    return;
                }

                _poorPaid = true;
                amount = Money(doc.Total * 0.5m);
                pay = doc.Due.AddDays(20);
                break;
        }

        // A foreign customer's bank keeps a small fee now and then (standard scale); the remainder is written off a month later (3.3).
        if (!_run.Small && doc.Customer.Eu && random.NextInt(100) < 30)
        {
            var fee = Amount(random, 1m, 4.99m);
            amount -= fee;
            _writeOffs.Add((NextWorkingDay(NextWorkingDay(pay).AddDays(30)), doc.No));
        }

        if (pay < doc.Posting.AddDays(2))
        {
            pay = doc.Posting.AddDays(2);
        }

        pay = NextWorkingDay(pay);
        var customer = doc.Customer;
        AddBankItem(pay, amount, customer.Name, customer.Iban, doc.Reference, $"Arve {doc.No}", (id, date) =>
            new RecordReceivedPayment(G, customer.Id, date, BankGl, amount, null, doc.Reference, [new PaymentApplication(doc.No, amount)], id));
    }

    /// <summary>Every purchase invoice is paid on its due date (3.4); USD ones at the rate of the day, so the exchange difference is realized.</summary>
    private void SchedulePurchasePayment(PurchaseInvoicePosted p)
    {
        if (_vendors.Find(v => v.Id == p.VendorId) is not { } vendor)
        {
            return;
        }

        var date = NextWorkingDay(p.DueDate);
        if (p.Currency == "USD")
        {
            var eur = Money(p.Total * UsdRate(date));
            AddBankItem(date, -eur, vendor.Name, vendor.Iban, p.VendorInvoiceNo, $"Invoice {p.VendorInvoiceNo}", (id, d) =>
                new RecordMadePayment(G, vendor.Id, d, BankGl, p.Total, "USD", p.VendorInvoiceNo, [new PaymentApplication(p.No, p.Total)], id, eur));
            return;
        }

        AddBankItem(date, -p.Total, vendor.Name, vendor.Iban, p.VendorInvoiceNo, $"Invoice {p.VendorInvoiceNo}", (id, d) =>
            new RecordMadePayment(G, vendor.Id, d, BankGl, p.Total, null, p.VendorInvoiceNo, [new PaymentApplication(p.No, p.Total)], id));
    }

    /// <summary>
    /// A poor payer (3.5), standard scale: most invoices are paid two to four months late, some in two halves, and those of
    /// the last half year in part not at all yet; none is written off.
    /// </summary>
    private void SchedulePoorReceipt(SalesDoc doc, DemoRandom random)
    {
        var customer = doc.Customer;
        void Pay(DateOnly date, decimal amount) =>
            AddBankItem(NextWorkingDay(date), amount, customer.Name, customer.Iban, doc.Reference, $"Arve {doc.No}", (id, d) =>
                new RecordReceivedPayment(G, customer.Id, d, BankGl, amount, null, doc.Reference, [new PaymentApplication(doc.No, amount)], id));
        var r = random.NextInt(100);
        if (r < PoorLate)
        {
            Pay(doc.Due.AddDays((int)random.NextInt(40, 101)), doc.Total);
        }
        else if (r < PoorLate + PoorHalves)
        {
            var half = Money(doc.Total * 0.5m);
            Pay(doc.Due.AddDays(30), half);
            Pay(doc.Due.AddDays(90), doc.Total - half);
        }
        else if (doc.Posting < _run.Today.AddDays(-180))
        {
            Pay(doc.Due.AddDays(130), doc.Total);
        }
    }

    // ---------------------------------------------------------------- the bank stage

    private List<PlanDraft> BankPlans(DateOnly day)
    {
        var plans = new List<PlanDraft>();
        if (day.DayOfWeek == DayOfWeek.Monday && day != MonthEnd(day) && _usdRates.TryGetValue(day, out var rate))
        {
            plans.Add(Plan(
                $"{Iso(day)}/bank/rate",
                "bank",
                DemoActorRole.Owner,
                "rates",
                string.Create(CultureInfo.InvariantCulture, $"Set this week's US dollar rate from the bank's quote: {rate:0.0000} EUR."),
                [new SetExchangeRate(G, "USD", day, rate)]));
        }

        if (IsWorkingDay(day) || day == _run.Today)
        {
            var commands = new List<Command>();
            var days = new List<DateOnly>();
            foreach (var w in WorkingDaysBefore(day).Where(w => !_imported.Contains(w)))
            {
                commands.AddRange(Statement(w));
                days.Add(w);
            }

            foreach (var (_, no) in _writeOffs.Where(w => w.Date == day).OrderBy(w => w.No, StringComparer.Ordinal))
            {
                commands.Add(new WriteOffOpenItem(G, no, day, "The customer's bank kept a charge on a foreign payment; the remainder is within the tolerance."));
            }

            if (commands.Count > 0)
            {
                plans.Add(Plan(
                    $"{Iso(day)}/bank",
                    "bank",
                    DemoActorRole.Agent,
                    "bank",
                    $"Import the bank statement of {string.Join(", ", days.Select(Iso))} and clear the receipts, payments and fees on it.",
                    commands));
            }
        }

        // The credit memo applied itself to the disputed invoice when it was posted (payments spec Y2, Y3), so no
        // settlement.apply-credit-memo is sent: the kernel refuses it with settlement.item-closed.
        return plans;
    }

    private protected override string CardPurchase => "Office supplies";

    // ---------------------------------------------------------------- the close stage

    /// <summary>The close stage of <paramref name="day"/> (3.3, 3.6), serial: each plan is decided after the one before it applied.</summary>
    public override IEnumerable<PlanDraft> Close(DateOnly day)
    {
        foreach (var hire in _people.Where(p => p.From > _run.Start && p.From.AddDays(-1) == day))
        {
            yield return Plan($"{Iso(day)}/close/hire/{hire.No}", "close", DemoActorRole.Owner, "people", $"Add {hire.Name}, who starts on {Iso(hire.From)} as {hire.Role.ToLowerInvariant()}.", [CreateResourceOf(hire)]);
        }

        if (!_run.Small)
        {
            foreach (var hire in _people.Where(p => p.From > _run.Start && p.From == day))
            {
                yield return Plan($"{Iso(day)}/close/depr-update/{hire.No}", "close", DemoActorRole.Accountant, "depreciation", $"Add the laptop bought for the new {hire.Role.ToLowerInvariant()} to the monthly depreciation, 36 months.", [new UpdateRecurringJournal(G, "DEPR", Lines: DeprLines(day))]);
            }

            foreach (var leaver in _people.Where(p => p.To is { } to && to.AddDays(1) == day))
            {
                yield return Plan($"{Iso(day)}/close/leave/{leaver.No}", "close", DemoActorRole.Owner, "people", $"{leaver.Name} left the company after {Iso(leaver.To!.Value)}; block the resource so no more time is booked on it.", [new UpdateResource(G, leaver.Id, Blocked: true)]);
            }

            if (day.Month == 12 && day.Day == 31 && day < _run.Today)
            {
                var from = day.AddDays(1);
                var raised = _people.Where(p => p.Share > 0 && p.ActiveOn(day) && (p.To is null || p.To > day)).ToArray();
                var prices = raised.ToDictionary(p => p.No, p => Math.Round(p.Price * 1.04m, 0, MidpointRounding.AwayFromZero));
                yield return Plan(
                    $"{Iso(day)}/close/prices",
                    "close",
                    DemoActorRole.Owner,
                    "people",
                    $"Raise the hourly prices of the {raised.Length} consultants by 4 % from {Iso(from)}, as announced to the customers.",
                    [.. raised.Select(p => new SetResourcePrice(G, p.Id, from, p.Cost, prices[p.No]))],
                    _ =>
                    {
                        foreach (var p in raised)
                        {
                            p.Price = prices[p.No];
                        }
                    });
            }
        }

        foreach (var plan in MonthEndPlans(day))
        {
            yield return plan;
        }
    }

    private PlanDraft WipPlan(DateOnly day, DateOnly month, string key)
    {
        var projects = _entries.Values
            .Where(e => !e.Expense && e.Project != Internal && MonthStart(e.Date) == month)
            .Select(e => e.Project)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        return Plan(
            $"{Iso(day)}/close/{key}",
            "close",
            DemoActorRole.Agent,
            "wip",
            $"Post work in progress as of {Iso(MonthEnd(month))} for the {projects.Length} projects with time in {MonthName(month)}.",
            [.. projects.Select(p => new PostProjectWip(G, p, MonthEnd(month)))]);
    }

    private protected override IEnumerable<PlanDraft> BeforeFiling(DateOnly day, DateOnly month) => [WipPlan(day, month, "wip")];

    private protected override bool HasEuSales(DateOnly month) => _sales.Values.Any(s => s.Customer.Eu && MonthStart(s.Posting) == month);

    private protected override string ClosedWhen => "returns filed, work in progress posted, the bank reconciled";

    private protected override string LateInvoiceKind => "subcontractor";

    private protected override PlanDraft LateInvoicePlan(DateOnly day, DateOnly month)
    {
        var end = MonthEnd(month);
        var sub = _vendors.First(v => v.Kind == "subcontractor");
        var random = _run.Random("purchasing", $"late/{month:yyyy-MM}");
        return Plan(
            $"{Iso(day)}/close/late-invoice",
            "close",
            DemoActorRole.Agent,
            "reopen",
            $"Book the subcontractor invoice for {MonthName(month)} that arrived late, dated in {MonthName(month)}.",
            [new PostPurchaseInvoice(G, sub.Id, $"LATE-{month:yyyyMM}", end, end, [new PurchaseLine($"Subcontracted testing, {MonthName(month)}", 1m, Amount(random, 1_200m, 2_000m), "4000", EstonianTaxCategories.Standard)], DueDate: day.AddDays(14))]);
    }

    private protected override IEnumerable<PlanDraft> AfterPayrollFix(DateOnly day, DateOnly month) => [WipPlan(day, month, "rewip")];

    private protected override IEnumerable<(int No, decimal Gross)> Payees(DateOnly payday) =>
        _people.Where(p => p.ActiveOn(payday)).Select(p => (p.No, p.Gross));
}
