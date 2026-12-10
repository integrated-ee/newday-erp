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

/// <summary>The bank, the payroll and the month end of <c>trading-company@1</c> (4.5, 4.10: as 3.3 and 3.6 without WIP).</summary>
internal partial class TradingCompany
{
    private protected readonly HashSet<DateOnly> _euSalesMonths = [];
    /// <summary>The US dollar invoices and credit memos: posted, paid (never, for a credit memo), total and booked EUR amount.</summary>
    private protected readonly List<(DateOnly Posted, DateOnly Paid, decimal Total, decimal TotalAccounting)> _openUsd = [];
    private protected bool _poorPaid;

    // ---------------------------------------------------------------- results

    private protected void TakeSalesInvoice(SalesInvoicePosted s)
    {
        if (_customers.Find(c => c.Id == s.CustomerId) is not { } customer)
        {
            return;
        }

        if (customer.Eu)
        {
            _euSalesMonths.Add(MonthStart(s.VatDate));
        }

        ScheduleReceipt(s.No, customer, s.PostingDate, s.DueDate, s.Total, s.Reference);
    }

    /// <summary>
    /// A credit memo applies itself to its invoice (payments spec): the customer pays that much less, so a receipt not on a
    /// statement yet is lowered by it (and dropped when nothing is left).
    /// </summary>
    private protected void TakeCreditMemo(SalesCreditMemoPosted m)
    {
        var left = m.Total;
        foreach (var item in _bankItems.Where(i => i.Invoice == m.InvoiceNo && !_imported.Contains(i.Date) && i.Amount > 0).OrderByDescending(i => i.No).ToArray())
        {
            if (left <= 0)
            {
                break;
            }

            var cut = Math.Min(left, item.Amount);
            left -= cut;
            _bankItems.Remove(item);
            if (item.Amount - cut > 0 && item.Receipt is { } receipt)
            {
                _bankItems.Add(receipt(item.Amount - cut) with { No = item.No });
            }
        }
    }

    /// <summary>When the customer pays, by its payer profile (3.5): punctual, slow, or poor (one part payment, then nothing).</summary>
    private protected void ScheduleReceipt(string no, Party customer, DateOnly posting, DateOnly due, decimal total, string? reference)
    {
        var random = _run.Random("payments", $"receipt/{no}");
        var amount = total;
        DateOnly pay;
        switch (customer.Payer)
        {
            case 0:
                pay = due.AddDays((int)random.NextInt(-3, 6));
                break;
            case 1:
                pay = due.AddDays((int)random.NextInt(10, 46));
                break;
            default:
                if (_poorPaid)
                {
                    return;
                }

                _poorPaid = true;
                amount = Money(total * 0.5m);
                pay = due.AddDays(20);
                break;
        }

        if (pay < posting.AddDays(2))
        {
            pay = posting.AddDays(2);
        }

        pay = NextWorkingDay(pay);
        BankItem Receipt(decimal value) => new(++_bankItemNo, pay, value, customer.Name, customer.Iban, reference, $"Arve {no}", (id, date) =>
            new RecordReceivedPayment(G, customer.Id, date, BankGl, value, null, reference, [new PaymentApplication(no, value)], id))
        {
            Invoice = no,
            Receipt = Receipt,
        };
        _bankItems.Add(Receipt(amount));
    }

    /// <summary>A vendor's credit memo in US dollars (T3) stays open: the demo bank never receives its refund.</summary>
    private protected void TakePurchaseCreditMemo(PurchaseCreditMemoPosted m)
    {
        if (m.Currency == "USD")
        {
            _openUsd.Add((m.PostingDate, DateOnly.MaxValue, m.Total, m.TotalAccounting));
        }
    }

    /// <summary>Every purchase invoice is paid on its due date (3.4); USD ones at the rate of the day, so the exchange difference is realized.</summary>
    private protected void SchedulePurchasePayment(PurchaseInvoicePosted p)
    {
        if (_vendors.Find(v => v.Id == p.VendorId) is not { } vendor)
        {
            return;
        }

        var date = NextWorkingDay(p.DueDate);
        if (p.Currency == "USD")
        {
            _openUsd.Add((p.PostingDate, date, p.Total, p.TotalAccounting));
            var eur = Money(p.Total * UsdRate(date));
            AddBankItem(date, -eur, vendor.Name, vendor.Iban, p.VendorInvoiceNo, $"Invoice {p.VendorInvoiceNo}", (id, d) =>
                new RecordMadePayment(G, vendor.Id, d, BankGl, p.Total, "USD", p.VendorInvoiceNo, [new PaymentApplication(p.No, p.Total)], id, eur));
            return;
        }

        AddBankItem(date, -p.Total, vendor.Name, vendor.Iban, p.VendorInvoiceNo, $"Invoice {p.VendorInvoiceNo}", (id, d) =>
            new RecordMadePayment(G, vendor.Id, d, BankGl, p.Total, null, p.VendorInvoiceNo, [new PaymentApplication(p.No, p.Total)], id));
    }

    // ---------------------------------------------------------------- the bank stage

    private protected List<PlanDraft> BankPlans(DateOnly day)
    {
        var plans = new List<PlanDraft>();
        if (day.DayOfWeek == DayOfWeek.Monday && day != MonthEnd(day) && _usdRates.TryGetValue(day, out var rate))
        {
            plans.Add(Plan(
                $"{Iso(day)}/bank/rate",
                "bank",
                DemoActorRole.Owner,
                "rates",
                ProjectsCompanyModules.Bank,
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

            for (var k = 0; k * DemoEngine.MaxSteps < commands.Count; k++)
            {
                plans.Add(Plan(
                    k == 0 ? $"{Iso(day)}/bank" : string.Create(CultureInfo.InvariantCulture, $"{Iso(day)}/bank/{k + 1}"),
                    "bank",
                    DemoActorRole.Agent,
                    "bank",
                    ProjectsCompanyModules.Bank,
                    $"Import the bank statement of {string.Join(", ", days.Select(Iso))} and clear the receipts, payments and fees on it.",
                    [.. commands.Skip(k * DemoEngine.MaxSteps).Take(DemoEngine.MaxSteps)]));
            }
        }

        return plans;
    }

    // ---------------------------------------------------------------- the close stage

    /// <summary>The close stage of <paramref name="day"/> (4.5: as 3.3 without project WIP), serial. Nothing in it moves stock.</summary>
    public override IEnumerable<PlanDraft> Close(DateOnly day)
    {
        foreach (var hire in _people.Where(p => p.From > _run.Start && p.From.AddDays(-1) == day))
        {
            yield return Plan($"{Iso(day)}/close/hire/{hire.No}", "close", DemoActorRole.Owner, "people", _peopleModule, $"Add {hire.Name}, who starts on {Iso(hire.From)} in the role {hire.Role}.", [CreateResourceOf(hire)]);
        }

        foreach (var leaver in _people.Where(p => p.To is { } to && to.AddDays(1) == day))
        {
            yield return Plan($"{Iso(day)}/close/leave/{leaver.No}", "close", DemoActorRole.Owner, "people", _peopleModule, $"{leaver.Name} left the company after {Iso(leaver.To!.Value)}; block the resource.", [new UpdateResource(G, leaver.Id, Blocked: true)]);
        }

        foreach (var plan in MonthEndPlans(day))
        {
            yield return plan;
        }
    }

    /// <summary>
    /// Only while a US dollar item is open whose amount at the month end's rate differs from its booked EUR amount: the
    /// kernel refuses a revaluation with nothing to revalue (revaluation.nothing-to-revalue), and goods from the US vendors
    /// come and go (DTE23). This is the kernel's own rule: a revaluation reverses itself the next day, so each month end
    /// compares with the document's booked amount (<c>TotalAccounting</c>), not with the last revaluation. A vendor's credit
    /// memo for a return is never paid out, so it stays open and is revalued every month end. It is decided on
    /// <see cref="RevaluationDay"/>, when every payment dated up to the month end is in, as the period close compares.
    /// </summary>
    private protected override DateOnly RevaluationDay(DateOnly monthEnd) => NextWorkingDay(monthEnd.AddDays(1));

    private protected override bool Revalue(DateOnly day) =>
        _openUsd.Any(o => o.Posted <= day && o.Paid > day && Money(o.Total * _usdRates[day]) != o.TotalAccounting);

    private protected override string CardPurchase => "Packaging material";

    private protected override bool HasEuSales(DateOnly month) => _euSalesMonths.Contains(month);

    private protected override string ClosedWhen => "returns filed, stock costed, the bank reconciled";

    private protected override string LateInvoiceKind => "freight";

    /// <summary>The late freight invoice of the reopened month (4.10, DTE27): an expense in lane <c>purchases</c>, no stock.</summary>
    private protected override PlanDraft LateInvoicePlan(DateOnly day, DateOnly month)
    {
        var freight = _vendors.First(v => v.Kind == "freight");
        var random = _run.Random("trading", $"late/{month:yyyy-MM}");
        var end = MonthEnd(month);
        return Plan(
            $"{Iso(day)}/close/late-invoice",
            "purchases",
            DemoActorRole.Agent,
            "reopen",
            ProjectsCompanyModules.MonthEnd,
            $"Book the freight invoice for {MonthName(month)} that arrived late, dated in {MonthName(month)}.",
            [new PostPurchaseInvoice(G, freight.Id, $"LATE-{month:yyyyMM}", end, end, [new PurchaseLine($"Extra freight for the shop deliveries, {MonthName(month)}", 1m, Amount(random, 600m, 1_100m), "4100", EstonianTaxCategories.Standard)], DueDate: day.AddDays(14))]);
    }

    private protected override IEnumerable<(int No, decimal Gross)> Payees(DateOnly payday) =>
        _people.Where(p => p.ActiveOn(payday)).Select(p => (p.No, p.Gross));

    /// <summary>The monthly depreciation of the opening assets (4.3, 4b.3): cost over the useful life, per group.</summary>
    private protected IEnumerable<JournalLineInput> DeprLines()
    {
        foreach (var (name, cost, _, months) in Assets)
        {
            var monthly = Money(cost / months);
            var text = string.Create(CultureInfo.InvariantCulture, $"{name}, {months} months");
            yield return new JournalLineInput("4300", monthly, text);
            yield return new JournalLineInput("1790", -monthly, text);
        }
    }
}
